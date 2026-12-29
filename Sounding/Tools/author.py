"""Build the external format-1 pack from the survey workshop tables."""
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
MOD = ROOT / "Mod/sounding"
catalog = json.loads((ROOT.parent / "Assets/Resources/Config/ContentCatalog.json").read_text(encoding="utf-8-sig"))
base = {e["key"] for e in catalog["entries"]}


def key(kind, name):
    suffix = f":{kind}/{name}"
    return ("base" if "base" + suffix in base else "sounding") + suffix


def parts(kind, spec):
    return [{kind: key(kind, k), "amount": v} for k, v in spec.items()]


def patch(weight, fill=.86):
    return dict(weight=weight, minPatchRadius=2, maxPatchRadius=4, cellFillChance=fill)


pack = dict(format=1, id="sounding", version="1.0.0", title="심층 측선 / Sounding",
            description="지층이 되돌려 보낸 신호를 읽으세요. 세 광맥과 공명수로 탐침과 수신기를 양산하고 세 관측소를 연결하세요. 첫 연구는 노두 조사입니다. 광맥이 멀면 제작기에서 돌과 석탄을 가공하세요.",
            items=[], fluids=[], biomes=[], buildings=[], recipes=[], researches=[])
ores = {"quartz": .23, "shale": .22, "amber": .19}
names = """quartz 청명석
shale 줄무늬 이판암
amber 지중 호박
grit 압전 모래
slate 층판
resin 정제 수지
insulator 소결 애자
wafer 공명 웨이퍼
fiber 도광 섬유
mat 방진 직포
board 판독 기판
coil 검출 코일
fork 기준 소리굽쇠
spring 감쇠 스프링
membrane 진동막
frame 내압 프레임
seed 위상 결정
fuel 축열 탄봉
lens 집광 렌즈
cell 펄스 전지
scope 파형 기록계
sensor 삼축 감지기
dish 집속 반사판
probe 심부 탐침
gyro 기준 자이로
receiver 지상 수신기"""
for n, line in enumerate(names.splitlines()):
    name, title = line.split(" ", 1)
    item = dict(id=key("item", name), displayName=title, template=key("item", "stone" if n < 6 else "iron"),
                texture=name+".png", maxStack=50 if n < 18 else 20)
    if name in ores:
        item["deposit"] = dict(**patch(ores[name]), minAmount=110, maxAmount=240)
    pack["items"].append(item)

for name, title in zip(("brine", "mist", "lacquer", "gel"), ("공명수", "분극 기체", "절연 바니시", "결합 젤")):
    fluid = dict(id=key("fluid", name), displayName=title, phase="Gas" if name == "mist" else "Liquid",
                 maxStack=100, texture=name+".png")
    if name == "brine":
        fluid["source"] = dict(template=key("fluid", "water"), **patch(.19, .82))
    pack["fluids"].append(fluid)

for idx, (name, title, weights) in enumerate([
        ("fault", "청색 단층대", [.66, .52, .12, .42]), ("shelf", "호박 퇴적대", [.16, .27, .68, .31])]):
    rules = [dict(resource=key("fluid" if k=="brine" else "item", k), weight=w)
             for k, w in zip([*ores, "brine"], weights)]
    floors = [dict(texture=f"{name}_{i}.png", weight=w) for i, w in enumerate((5, 3, 2))]
    pack["biomes"].append(dict(id=key("biome", name), displayName=title, selectionWeight=.54,
                               floorVariants=floors, resources=rules))

studies = {}


def research(name, title, previous, inputs, cycles, seconds, text):
    studies[name] = dict(id=key("research", name), displayName=title, description=text,
                         prerequisites=[key("research", p) for p in previous.split()],
                         ingredients=parts("item", inputs), cycleDuration=seconds, progressPerCycle=1,
                         requiredProgress=cycles, unlocks=[])


research("survey", "노두 조사", "", dict(iron=1, copper=1), 3, 3,
         "청명석과 이판암을 파쇄하고 호박을 정제합니다. 노두가 멀면 기본 제작기에서 돌과 석탄으로 소량을 확보하세요.")
research("strata", "층상 소결", "survey material_processing", dict(slate=2, grit=1), 5, 4,
         "층판을 구워 애자를 만들고 구조재를 성형합니다. 프레스마다 철 막대 또는 내압 프레임을 지정하세요.")
research("springfield", "공명수 시추", "survey", dict(grit=2, copper=1), 5, 4,
         "유체원 이름을 확인하고 공명수 취수기를 배치하세요. 샘이 멀면 건식 추출탑에서 층판 3개와 압전 모래 1개를 용출합니다. 웨이퍼용 식각대에는 공명수만 연결하세요.")
research("wind", "절연 권선", "strata springfield", dict(insulator=1, resin=1), 6, 4,
         "추출탑마다 배관을 분리해 바니시를 만드세요. 인발대에서 섬유를 뽑고 권선기에서 코일을 감고 내압 프레스에서 진동막을 만듭니다.")
research("salvage", "자재 회수", "strata logistics_distribution", dict(frame=1, resin=1), 3, 5,
         "철과 구리, 세 신광석과 1차 가공품을 반경 6칸에서 회수합니다. 벨트 위 물품과 드론 작업 대상은 제외됩니다.")
research("heat", "축열 발전", "wind coal_power", dict(coil=1, slate=2), 5, 5,
         "석탄을 수지로 감싸 축열 탄봉을 만들고 전용 터빈에 공급합니다. 탄봉을 비축한 뒤 부하를 늘리세요.")
research("phase", "결정 분극", "wind", dict(wafer=1, fiber=2), 6, 5,
         "분극 기체는 성장조와 식각대로 보냅니다. 성장조마다 유체 한 종류만 연결해 결정과 렌즈를 나누어 생산하세요.")
research("damping", "진동 절연", "wind salvage", dict(membrane=1, fiber=1), 5, 5,
         "방진 직포와 감쇠 스프링으로 진동을 차단합니다. 추출탑의 결합 젤 공급선을 조립실까지 분리하세요.")
research("readout", "파형 판독", "phase heat damping", dict(board=1, seed=1), 5, 6,
         "펄스 전지와 기록계를 각각 식각대와 조립실에서 만드세요. 광학 계통은 렌즈와 기준 소리굽쇠를 삼축 감지기로 묶습니다.")
research("downhole", "시추공 계측", "readout damping", dict(spring=1, cell=1), 4, 6,
         "심부 탐침을 양산합니다. 전용 조립실에 결합 젤과 내압 프레임을 공급하고 감지기 물량을 교정용으로 나누세요.")
research("uplink", "지표 수신", "readout damping drone_logistics", dict(scope=1, mat=1), 4, 6,
         "집속 반사판과 기록계로 지상 수신기를 생산하세요. 조립실의 별도 공정으로 드론을 묶음 제작할 수도 있습니다.")
research("lock", "위상 동기", "uplink downhole", dict(probe=1, receiver=1), 2, 10,
         "위상 교정대 양쪽에 결합 젤과 분극 기체를 따로 공급하세요. 전력 공급률 80% 이상에서 보정을 시작합니다. 자이로 출력 칸에 2개가 쌓이면 다음 작업이 멈추므로 창고로 빼세요.")
research("array", "삼각 측선", "lock", dict(gyro=1, receiver=1, probe=1), 3, 12,
         "관측소 한 곳마다 탐침 6개, 수신기 6개, 자이로 3개를 준비하세요. 세 곳을 한 전력망으로 잇는 것이 탐사대의 자율 목표입니다.")
pack["researches"] = list(studies.values())


def building(name, title, unlock, cost, power=0, size=2, template="crafter", features=None, behavior=None):
    row = dict(id=key("building", name), displayName=title, template=key("building", template),
               texture=name+".png", footprint=[size, size], requiredResearch=studies[unlock]["id"],
               materials=parts("item", cost),
               features=features or dict(crafting=dict(speed=1, fluidInputPerSecond=6, fluidOutputPerSecond=6),
                                         workPower=dict(maximumConsumption=power)))
    if behavior:
        row["behavior"] = behavior
    pack["buildings"].append(row)
    studies[unlock]["unlocks"].append(row["id"])


building("mill", "쌍롤 파쇄기", "survey", dict(iron=3, copper=1), 10)
building("kiln", "층판 소결로", "strata", dict(slate=4, iron=3), 16)
building("drawbench", "광섬유 인발대", "wind", dict(insulator=2, iron_stick=2, copper=4), 14)
building("intake", "공명수 취수기", "springfield", dict(slate=3, iron=2), size=1, template="water_intake",
         features=dict(waterIntake=dict(fluid=key("fluid","brine"), cycleSeconds=1, amountPerCycle=5,
                                        outputCapacity=15, maximumTransferPerSecond=10)))
building("still", "건식 추출탑", "springfield", dict(slate=4, iron=3, copper=2), 16)
building("polarizer", "분극 반응기", "phase", dict(coil=2, insulator=3, frame=1), 24)
building("tank", "측선 완충조", "springfield", dict(slate=4, iron=3), template="fluid_tank",
         features=dict(fluidStorage=dict(kind="Tank", capacity=180)))
building("collector", "노두 회수기", "salvage", dict(frame=2, copper_stick=3, resin=3), template="storage",
         features=dict(itemStorage=dict(slots=8, filterEditable=True), workPower=dict(maximumConsumption=6)),
         behavior=dict(when=[dict(type="powerAtLeast", ratio=.5)], actions=[
             dict(type="scanGround", radius=6, order="nearest"),
             dict(type="filterItems", mode="include", items=[key("item", n) for n in
                  "quartz shale amber grit slate resin iron copper".split()]), dict(type="collect", limit=3)]))
building("etcher", "습식 식각대", "springfield", dict(grit=3, copper=4, iron=2), 18)
building("winder", "정밀 권선기", "wind", dict(insulator=3, copper_stick=3, frame=1), 16)
building("press", "내압 프레스", "strata", dict(slate=3, iron_stick=2, copper=1), 14)
building("assembly", "방진 조립실", "damping", dict(frame=2, coil=2, insulator=2), 22, 3)
building("growth", "결정 성장조", "phase", dict(wafer=3, frame=1, fiber=4), 24)
building("calibrator", "위상 교정대", "lock", dict(scope=2, mat=2, frame=2), 36, 3,
         behavior=dict(when=[dict(type="storedAtLeast", item=key("item","sensor"), amount=1),
                             dict(type="outputBelow", item=key("item","gyro"), amount=2),
                             dict(type="powerAtLeast", ratio=.8)], actions=[dict(type="produce")]))
building("dynamo", "축열 터빈", "heat", dict(frame=3, coil=3, membrane=2), size=3, template="coal_generator",
         features=dict(powerGeneration=dict(maximumGeneration=180, fuelStorage=dict(
             slots=2, beltOutput=False, fuels=[dict(item=key("item","fuel"), energyPerItem=2400)]))))
building("beacon", "심층 관측소", "array", dict(probe=6, receiver=6, gyro=3), size=3, template="research_building",
         features=dict(powerGrid=dict(supplyRange=9, connectionRange=14), powerGeneration=dict(maximumGeneration=60)))


def recipe(study, machine, seconds, inputs, product, amount=1, *, liquid=None, fluid=False, name=None):
    row = dict(id=key("recipe", name or product), building=key("building", machine), craftTime=seconds)
    if inputs:
        row["ingredients"] = parts("item", inputs)
    if liquid:
        row["fluidIngredients"] = parts("fluid", liquid)
    if fluid:
        row["fluidOutputs"] = parts("fluid", {product: amount})
    else:
        row["output"] = dict(item=key("item", product), amount=amount)
    pack["recipes"].append(row)
    studies[study]["unlocks"].append(row["id"])


recipe("survey","crafter",6,dict(stone=6), "quartz", name="sift_quartz")
recipe("survey","crafter",5,dict(stone=5, coal=1), "shale",2, name="sift_shale")
recipe("survey","crafter",7,dict(coal=4, stone=2), "amber", name="sift_amber")
recipe("survey","mill",2,dict(quartz=2),"grit",4)
recipe("survey","mill",2,dict(shale=2),"slate",4)
recipe("survey","mill",3,dict(amber=2),"resin",3)
recipe("strata","kiln",3,dict(slate=2,grit=1),"insulator",3)
recipe("strata","press",3,dict(slate=2,iron=2),"frame",2)
recipe("strata","press",3,dict(iron=4,slate=1),"iron_stick",3,name="die_rod")
recipe("springfield","still",4,dict(slate=3,grit=1),"brine",6,fluid=True)
recipe("springfield","etcher",3,dict(grit=2),"wafer",2,liquid=dict(brine=6))
recipe("wind","still",3,dict(resin=2),"lacquer",9,fluid=True)
recipe("wind","drawbench",3,dict(grit=2,copper=1),"fiber",4,liquid=dict(lacquer=3))
recipe("wind","winder",3,dict(copper_stick=1,insulator=1),"coil",2,liquid=dict(lacquer=3))
recipe("wind","press",2,dict(copper=2,slate=1),"membrane",2)
recipe("heat","kiln",4,dict(coal=3,resin=2,slate=1),"fuel",2)
recipe("phase","polarizer",4,dict(grit=2,coal=1),"mist",12,fluid=True)
recipe("phase","growth",5,dict(wafer=2,resin=1),"seed",2,liquid=dict(mist=6))
recipe("phase","growth",4,dict(wafer=1,grit=1),"lens",2,liquid=dict(brine=4))
recipe("phase","etcher",3,dict(wafer=1,copper=2),"board",2,liquid=dict(mist=3))
recipe("phase","press",3,dict(iron_stick=1,insulator=1),"fork",2)
recipe("damping","winder",3,dict(fiber=3,resin=1),"mat",2)
recipe("damping","winder",3,dict(iron_stick=1,slate=1),"spring",2,liquid=dict(lacquer=2))
recipe("damping","still",4,dict(grit=2,resin=1),"gel",12,fluid=True)
recipe("readout","etcher",4,dict(seed=1,coil=1,copper=2),"cell",2,liquid=dict(brine=4))
recipe("readout","assembly",5,dict(board=2,fiber=2,cell=1),"scope")
recipe("readout","assembly",6,dict(lens=1,fork=1,coil=2,seed=1),"sensor",liquid=dict(gel=2))
recipe("downhole","assembly",8,dict(frame=2,sensor=1,spring=2,mat=1),"probe",liquid=dict(gel=6))
recipe("uplink","press",4,dict(membrane=2,frame=1,fiber=2),"dish")
recipe("uplink","assembly",8,dict(dish=1,scope=1,coil=1,mat=1),"receiver",liquid=dict(lacquer=4))
recipe("uplink","assembly",6,dict(frame=2,coil=2,board=1),"drone",2,name="field_drones")
recipe("lock","calibrator",12,dict(sensor=1,cell=1,frame=1),"gyro",liquid=dict(gel=4,mist=2))
(MOD/"manifest.json").write_text(json.dumps(pack, ensure_ascii=False, indent=2)+"\n", encoding="utf-8")
