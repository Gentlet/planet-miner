"""Self-contained reports with no executable content supplied by packs."""
import base64
import hashlib
import json
from pathlib import Path

from .diagnostics import KINDS

HERE = Path(__file__).resolve().parent


def _catalog(result):
    c = result.catalog
    icons = {}
    attachments = {}
    cards = []
    for owner, pack in result.issues.packs.items():
        for name, image in pack.images.items():
            key = owner + "/" + name
            icons[key] = "data:image/png;base64," + base64.b64encode(image).decode("ascii")
        for group in KINDS:
            for row in pack.data.get(group, []):
                names = [(row["texture"], None)] if "texture" in row else []
                names.extend((v["texture"], None) for v in row.get("floorVariants", []))
                for atlas in ("deposit", "source"):
                    if "texture" in row.get(atlas, {}):
                        names.append((row[atlas]["texture"], atlas))
                footprint = None
                if group == "buildings":
                    footprint = row.get("footprint", c.base_buildings[row["template"]]["footprint"])
                for name, atlas in names:
                    key = owner + "/" + name
                    if not atlas:
                        attachments.setdefault(row["id"], key)
                    cards.append(dict(key=row["id"], image=key, group=group, name=name,
                                      size=pack.dimensions[name], footprint=footprint, atlas=atlas))
    labels = {v:v.split("/")[-1] for v in sorted(c.base)}
    studies = {}
    for row in c.tables["ResearchConfig"]["researches"]:
        key = c.legacy[row["researchId"]]
        labels[key] = row["displayName"]
        studies[key] = dict(prerequisites=[c.legacy[k] for k in row["prerequisiteIds"]],
                            ingredients=[dict(item=c.legacy[r["itemId"]], amount=r["amount"]) for r in row["ingredients"]],
                            unlocks=[c.legacy[v] for r in row["rewards"] for k,v in r.items() if k in ("buildingId", "recipeId")],
                            cycleDuration=row["cycleDuration"])
    for row in c.tables["FluidConfig"]["fluids"]:
        labels[c.legacy[row["fluidId"]]] = row["displayName"]
    for k, row in c.base_buildings.items():
        labels[k] = row["displayName"]
    for d in c.defs.values():
        labels[d.key] = d.row.get("displayName", d.key.split("/")[-1])
        if d.group == "researches":
            studies[d.key] = d.row
    return dict(labels=labels, studies=studies, cards=cards, icons=icons, attachments=attachments)


def render(result):
    payload = {"report":result.report}
    if "progression" in result.report:
        payload.update(_catalog(result))
    data = json.dumps(payload, ensure_ascii=False, separators=(",", ":"), allow_nan=False)
    data = data.replace("&", r"\u0026").replace("<", r"\u003c").replace(">", r"\u003e")
    html = (HERE / "view.html").read_text(encoding="utf-8")
    css = (HERE / "view.css").read_text(encoding="utf-8")
    script = (HERE / "view.js").read_text(encoding="utf-8")
    digest = base64.b64encode(hashlib.sha256(script.encode()).digest()).decode("ascii")
    return html.replace("@@HASH@@", digest).replace("@@CSS@@", css).replace("@@JS@@", script).replace("@@DATA@@", data)
