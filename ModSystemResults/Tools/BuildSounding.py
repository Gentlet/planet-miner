"""Build the Sounding 1.1 manifest from the frozen 1.0 data, preserving all original content keys."""
import json
from pathlib import Path

root = Path(__file__).resolve().parents[1]
old = root.parent / "Sounding/Mod/sounding"
out = root / "Release/sounding"
manifest = json.loads((old / "manifest.json").read_text(encoding="utf-8"))


def key(kind, suffix):
    return "sounding:" + kind + "/" + suffix


def item(name, n):
    return {"item": name if ":" in name else key("item", name), "amount": n}


def fluid(name, n):
    return {"fluid": key("fluid", name), "amount": n}


def port(name, x, y, side, output=False):
    return {"cell": [x, y], "side": side, "direction": "Output" if output else "Input", "fluid": key("fluid", name)}


def index(table):
    return {row["id"].split("/")[-1]: row for row in manifest[table]}


manifest["version"] = "1.1.0"
manifest["title"] = "심층 측선 / 위상 환류"
manifest["description"] = ("세 관측소의 기준 신호를 맞춰 지층이 보내는 반향을 읽으세요. 노두 조사부터 시작해 "
                           "목표 탭에서 시료를 납품하세요. 새로운 병행 식각과 이중 유체 공정으로 배관을 줄일 수 있습니다.")
for name, row in index("items").items():
    if "deposit" in row:
        row["deposit"]["texture"] = name + "_seam.png"
index("fluids")["brine"]["source"]["texture"] = "brine_seam.png"

ports = {
    "intake": [port("brine", 0, 0, "North", True)],
    "still": [port("brine", 0, 1, "West", True), port("lacquer", 1, 0, "South", True), port("gel", 1, 1, "East", True)],
    "polarizer": [port("mist", 0, 1, "West", True), port("gel", 1, 0, "East", True)],
    "drawbench": [port("lacquer", 0, 0, "West")],
    "winder": [port("lacquer", 0, 0, "West")],
    "growth": [port("mist", 1, 1, "East"), port("brine", 0, 0, "West")],
    "etcher": [port("brine", 0, 0, "West"), port("mist", 1, 1, "East")],
    "assembly": [port("gel", 0, 1, "West"), port("lacquer", 2, 1, "East")],
    "calibrator": [port("gel", 0, 1, "West"), port("mist", 2, 1, "East")],
}
for name, entries in ports.items():
    index("buildings")[name]["fluidPorts"] = entries

manifest["recipes"].extend([
    {
        "id": key("recipe", "coetch"), "building": key("building", "etcher"), "craftTime": 6,
        "ingredients": [item("grit", 5), item("base:item/copper", 1)],
        "catalysts": [item("seed", 1)],
        "fluidIngredients": [fluid("brine", 8), fluid("mist", 2)],
        "output": item("wafer", 4), "byproducts": [item("board", 1)],
        "when": [{"type": "powerAtLeast", "ratio": 0.75}, {"type": "storedAtLeast", **fluid("brine", 8)},
                 {"type": "outputBelow", **item("board", 3)}],
        "waitForOutputs": True
    },
    {
        "id": key("recipe", "duplex"), "building": key("building", "polarizer"), "craftTime": 5,
        "ingredients": [item("grit", 3), item("resin", 1), item("base:item/coal", 1)],
        "catalysts": [item("fork", 1)], "fluidOutputs": [fluid("mist", 8), fluid("gel", 8)],
        "when": [{"type": "outputBelow", **fluid("gel", 16)}, {"type": "outputBelow", **fluid("mist", 16)}],
        "waitForOutputs": True
    },
])
research = index("researches")
research["springfield"]["description"] = ("공명수 취수기는 북쪽으로 내보냅니다. 샘이 멀면 추출탑 서쪽에서 받으세요. "
                                            "식각대는 서쪽 공명수, 동쪽 분극 기체를 씁니다. 방향은 회전 전 기준입니다.")
research["phase"]["description"] = "성장조 서쪽에 공명수, 동쪽에 분극 기체를 연결하세요. 공명 웨이퍼 일부는 첫 위상 결정용으로 남겨 두세요."
research["array"]["description"] = ("관측소마다 탐침 6개, 수신기 6개, 자이로 3개가 필요합니다. 세 곳 완공 후 별도 기준기를 납품하세요. "
                                      "세 곳을 한 전력망으로 연결하는 것은 선택 도전입니다.")
manifest["researches"].append({
    "id": key("research", "reflux"), "displayName": "위상 환류",
    "description": ("위상 결정을 남겨 두는 병행 식각과 소리굽쇠를 고정한 이중 분극을 엽니다. 두 산출물을 모두 빼야 "
                    "계속 가동합니다. 수요가 한쪽에 몰리면 단일 공정을 함께 쓰세요."),
    "prerequisites": [key("research", "phase"), key("research", "heat")],
    "ingredients": [item("seed", 1), item("coil", 1)], "cycleDuration": 6, "progressPerCycle": 1,
    "requiredProgress": 3, "unlocks": [key("recipe", "coetch"), key("recipe", "duplex")]
})


def building(name, n, powered=False):
    row = {"building": key("building", name), "count": n}
    if powered:
        row["powered"] = True
    return row


def goal(name, title, hint, parent, buildings, deliveries):
    return {"id": key("goal", name), "displayName": title, "description": hint,
            "prerequisites": [key("goal", parent)] if parent else [], "buildings": buildings, "deliveries": deliveries}


manifest["goals"] = [
    goal("section", "01 / 단층 표본", "파쇄기 1대를 완공하세요. 압전 모래 4개와 층판 4개를 주 시설에 넣어 표본으로 납품하세요.",
         None, [building("mill", 1)], [item("grit", 4), item("slate", 4)]),
    goal("echo", "02 / 반향 분리", "식각대와 분극 반응기를 완공하고 시료를 보내세요. 병행 식각에서는 웨이퍼와 기판을 모두 빼내야 정체를 막을 수 있습니다.",
         "section", [building("etcher", 1), building("polarizer", 1)], [item("wafer", 8), item("board", 2)]),
    goal("baseline", "03 / 교정 창", "위상 교정대가 실제 작업 전력을 받는 동안 기준 시료를 납품하세요. 자이로를 두 개 쌓아 두면 다음 교정은 대기합니다.",
         "echo", [building("calibrator", 1, True), building("assembly", 2)], [item("scope", 1), item("sensor", 1)]),
    goal("triangle", "04 / 삼각 측선 개통", "관측소 세 곳을 완공하고 주 시설에 예비 탐침, 수신기, 자이로를 하나씩 납품하세요. 한 망에 연결하면 발전량 180을 공유합니다.",
         "baseline", [building("beacon", 3)], [item("probe", 1), item("receiver", 1), item("gyro", 1)]),
]

names = {
    "items": "Clear quartz|Banded shale|Fossil amber|Piezo grit|Shale plate|Refined resin|Fired insulator|Resonant wafer|Optical fibre|Damping weave|Readout board|Pickup coil|Tuning fork|Damping spring|Diaphragm|Pressure frame|Phase crystal|Thermal rod|Focusing lens|Pulse cell|Wave recorder|Triaxial sensor|Focusing dish|Borehole probe|Reference gyro|Surface receiver",
    "buildings": "Twin-roll mill|Lamination kiln|Fibre drawbench|Brine intake|Dry extractor|Polarizer|Survey buffer|Outcrop collector|Wet etcher|Coil winder|Pressure press|Isolation hall|Crystal vat|Phase calibrator|Thermal turbine|Deep observatory",
    "fluids": "Resonant brine|Polar gas|Dielectric lacquer|Coupling gel",
    "biomes": "Blue fault|Amber shelf",
    "researches": "Outcrop survey|Layer sintering|Brine drilling|Insulated windings|Material recovery|Heat storage|Crystal polarization|Vibration isolation|Wave readout|Downhole instruments|Surface reception|Phase lock|Triangulation|Phase reflux",
    "goals": "01 / Fault samples|02 / Separate the echoes|03 / Calibration window|04 / Open the triangle"
}

processes = """돌 속 청명석 선별|Screen quartz from stone
탄층 이판암 선별|Sort shale with coal
탄질 호박 추출|Recover amber from coal
청명석 파쇄|Crush quartz
이판암 박리|Split shale
호박 수지 정제|Refine amber
애자 소결|Fire insulators
프레임 압착|Form pressure frames
층판 금형으로 철 막대 성형|Stamp iron rods
건식 공명수 용출|Leach brine from plates
단일 웨이퍼 식각|Etch wafers
절연 바니시 증류|Distil lacquer
도광 섬유 인발|Draw optical fibre
검출 코일 권선|Wind pickup coils
진동막 타발|Stamp diaphragms
축열 탄봉 소성|Fire thermal rods
단일 기체 분극|Separate polar gas
위상 결정 성장|Grow phase crystals
렌즈 습식 연마|Polish lenses
단일 기판 식각|Etch readout boards
소리굽쇠 성형|Form tuning forks
방진 직포 제직|Weave damping cloth
스프링 피복|Coat damping springs
단일 젤 추출|Extract coupling gel
펄스 전지 봉입|Seal pulse cells
파형 기록계 조립|Assemble recorders
삼축 감지기 정렬|Align triaxial sensors
심부 탐침 내압 조립|Seal borehole probes
집속 반사판 성형|Shape focusing dishes
지상 수신기 조립|Assemble receivers
현장 드론 한 쌍 조립|Assemble a drone pair
기준 자이로 교정|Calibrate a gyro
위상 결정 병행 식각|Co-etch wafers and boards
소리굽쇠 이중 분극|Split gas and gel""".splitlines()
names["recipes"] = "|".join(line.split("|")[1] for line in processes)
for row, line in zip(manifest["recipes"], processes, strict=True):
    row["displayName"] = line.split("|")[0]

notes = {
    "researches": [
        "Mill quartz, shale and amber. Use stone and coal at a standard crafter when deposits are far away.",
        "Fire insulators and press structural stock. Assign separate presses to frames and rods.",
        "Draw brine north from a spring or west from the extractor. On an unrotated etcher, brine enters on the west and gas on the east.",
        "Distil lacquer for the drawbench and winder. Stamp diaphragms at the pressure press.",
        "Collect iron, copper, the three new minerals and first-stage products within six cells. Belt items and drone jobs are excluded.",
        "Bind coal with resin. Stock thermal rods at the dedicated turbine before increasing demand.",
        "Pipe brine to the west and polar gas to the east of the vat. Reserve wafers for your first phase crystal.",
        "Isolate vibration with woven fibre and coated springs. Run a separate gel line to the isolation hall.",
        "Seal cells at the etcher and assemble recorders at the hall. Combine a lens and tuning fork in each triaxial sensor.",
        "Feed gel and frames to a dedicated hall. Split sensor production between probes and calibration.",
        "Combine dishes and recorders. A spare hall can also assemble drones in pairs.",
        "Keep gel and gas separate. A new calibration requires 80% supply. Remove gyros before two accumulate in the output.",
        "Each observatory needs six probes, six receivers and three gyros. Deliver a spare set after building three sites. Linking the grid is optional.",
        "Co-etch with a retained phase crystal. Split gas and gel with a fixed tuning fork. Drain both outputs and use single-product lines to trim imbalances."
    ],
    "goals": [
        "Finish a mill. Put four piezo grit and four shale plates in the main facility and submit them as samples.",
        "Build an etcher and a polarizer. Deliver eight wafers and two boards. Keep both outputs clear during co-etching.",
        "Submit a recorder and a sensor while a calibrator draws working power. Two gyros left inside prevent another cycle.",
        "Finish three observatories and deliver one spare probe, receiver and gyro. A shared grid can pool 180 generation."
    ]
}
english = {"@pack": {"displayName": "Sounding / Phase Reflux",
                     "description": "Tune three observatories to the returning echoes. Start with Outcrop survey. Deliver samples through the goals panel and balance two coupled production lines."}}
for table, group in names.items():
    for i, (row, name) in enumerate(zip(manifest[table], group.split("|"), strict=True)):
        translated = {"displayName": name}
        if "description" in row:
            translated["description"] = notes[table][i]
        english[row["id"]] = translated
manifest["translations"] = {"en": english}
out.mkdir(parents=True, exist_ok=True)
for file in old.glob("*.png"):
    if not (out / file.name).is_file():
        (out / file.name).write_bytes(file.read_bytes())
    assert (out / file.name).read_bytes() == file.read_bytes(), file
(out / "manifest.json").write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + "\n", encoding="utf-8", newline="\n")
print("Sounding", manifest["version"], len(english) - 1, "rows,", len(english), "translations", len(list(out.glob("*.png"))), "images")
