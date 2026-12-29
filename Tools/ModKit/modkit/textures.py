"""PNG containers, compressed rows and budgets. Unity remains the authority on texture import."""
import re
import struct
import zlib

MAX_FILE = 4 * 1024**2
MAX_BYTES = 32 * 1024**2
MAX_PIXELS = 16 * 1024**2
PIXEL_TYPES = {0: (1, (1, 2, 4, 8, 16)), 2: (3, (8, 16)), 3: (1, (1, 2, 4, 8)),
               4: (2, (8, 16)), 6: (4, (8, 16))}
ADAM7 = ((0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4),
         (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2))
FILE_NAME = re.compile(r"[A-Za-z0-9_-]{1,96}\.png")


def textures(pack):
    for table in ("items", "buildings", "fluids"):
        for i, row in enumerate(pack.get(table, ())):
            if "texture" in row:
                yield (table, i, "texture"), row["texture"]
            for field in ("deposit", "source"):
                if "texture" in row.get(field, {}):
                    yield (table, i, field, "texture"), row[field]["texture"]
    for i, row in enumerate(pack.get("biomes", ())):
        for j, tile in enumerate(row["floorVariants"]):
            yield ("biomes", i, "floorVariants", j, "texture"), tile["texture"]


def _rows(width, height, bits, interlace):
    for x, y, dx, dy in ADAM7 if interlace else ((0, 0, 1, 1),):
        if width <= x or height <= y:
            continue
        row = 1 + (((width - x + dx - 1) // dx) * bits + 7) // 8
        for _ in range(y, height, dy):
            yield row


def png_size(data):
    if not 45 <= len(data) <= MAX_FILE or data[:8] != b"\x89PNG\r\n\x1a\n":
        raise ValueError("PNG 서명 또는 4 MiB 크기 한도를 확인하세요.")
    if data[8:16] != b"\x00\x00\x00\rIHDR":
        raise ValueError("PNG 첫 IHDR이 올바르지 않습니다.")
    width, height, depth, kind, method, filter_type, interlace = struct.unpack_from(">IIBBBBB", data, 16)
    if not (1 <= width <= 2048 and 1 <= height <= 2048):
        raise ValueError(f"{width}×{height}픽셀은 축별 1~2048 범위를 벗어납니다.")
    if kind not in PIXEL_TYPES or depth not in PIXEL_TYPES[kind][1] or method or filter_type or interlace > 1:
        raise ValueError("지원하지 않는 픽셀 또는 압축 형식입니다.")
    parts = []
    pos = 8
    palette = closed = False
    while pos + 12 <= len(data):
        size, name = struct.unpack_from(">I4s", data, pos)
        end = pos + 8 + size
        if end + 4 > len(data) or zlib.crc32(data[pos+4:end]) != int.from_bytes(data[end:end+4], "big"):
            raise ValueError("PNG 청크의 길이 또는 CRC가 맞지 않습니다.")
        if name == b"IEND":
            if size or end + 4 != len(data):
                raise ValueError("PNG 종료 청크를 확인하세요.")
            break
        if name == b"IDAT":
            if closed:
                raise ValueError("IDAT 청크가 연속하지 않습니다.")
            parts.append(data[pos+8:end])
        elif parts:
            closed = True
        if name == b"PLTE":
            if palette or parts or kind in (0, 4) or size % 3 or not 3 <= size <= 768 or (kind == 3 and size > 3 << depth):
                raise ValueError("PNG 팔레트가 올바르지 않습니다.")
            palette = True
        elif name == b"IHDR" and pos != 8:
            raise ValueError("IHDR이 중복됩니다.")
        elif name not in (b"IHDR", b"IDAT") and not name[0] & 32:
            raise ValueError("알 수 없는 필수 PNG 청크입니다.")
        pos = end + 4
    else:
        raise ValueError("PNG 종료 청크가 없습니다.")
    if not parts or (kind == 3 and not palette):
        raise ValueError("이미지 데이터 또는 팔레트가 없습니다.")
    rows = list(_rows(width, height, depth * PIXEL_TYPES[kind][0], interlace))
    expected = sum(rows)
    decoder = zlib.decompressobj()
    try:
        pixels = decoder.decompress(b"".join(parts), expected + 1)
    except zlib.error as exc:
        raise ValueError("이미지 압축 데이터가 손상됐습니다.") from exc
    if not decoder.eof or decoder.unused_data or len(pixels) != expected:
        raise ValueError("해상도와 압축 해제한 픽셀 길이가 다릅니다.")
    pos = 0
    for row in rows:
        if pixels[pos] > 4:
            raise ValueError("PNG 행 필터가 올바르지 않습니다.")
        pos += row
    return width, height


class TextureBudget:
    def __init__(self):
        self.size = self.pixels = self.files = 0

    def load(self, pack, read, issues):
        seen = set()
        for path, name in textures(pack.data):
            if name in seen:
                if name in pack.dimensions:
                    _check_layout(path, pack, name, issues)
                continue
            seen.add(name)
            if not FILE_NAME.fullmatch(name):
                issues.add(pack, "error", "PNG_NAME", path, "유효하지 않은 파일명입니다.", "같은 폴더의 PNG 이름만 적으세요.")
                continue
            try:
                data = read(name, MAX_FILE)
                if self.size + len(data) > MAX_BYTES:
                    raise ValueError("활성 팩의 PNG가 32 MiB를 넘습니다.")
                w, h = png_size(data)
                if self.pixels + w * h > MAX_PIXELS:
                    raise ValueError("활성 팩의 PNG가 16,777,216픽셀을 넘습니다.")
            except (ValueError, OSError) as error:
                issues.add(pack, "error", "PNG_INVALID", path, f"{name} / {error}",
                           "파일명 대소문자, 연결 경로, 실제 이미지와 활성 팩의 전체 용량을 확인하세요.")
                continue
            pack.images[name] = data
            pack.dimensions[name] = (w, h)
            _check_layout(path, pack, name, issues)
            self.size += len(data)
            self.pixels += w * h
            self.files += 1


def _check_layout(path, pack, name, issues):
    # 아이콘과 타일 시트가 같은 파일을 가리켜도 연결 레이아웃을 별도로 검사한다.
    if path[-2] in ("deposit", "source") and pack.dimensions[name] not in ((672, 672), (1024, 1024)):
        w, h = pack.dimensions[name]
        issues.add(pack, "error", "ATLAS_LAYOUT", path, f"{name} / 연결 이미지 크기 {w}×{h}",
                   "672×672의 4×4 또는 1024×1024의 8×8 연결 타일 시트를 지정하세요.")
