"use strict";
const data = JSON.parse(document.getElementById("payload").textContent);
const report = data.report, flow = report.progression;
const root = document.getElementById("view");
const fmt = value => value.toLocaleString("ko-KR", {maximumFractionDigits: 5});
const nameOf = key => data.labels?.[key] ?? key;
const packCount = Object.keys(report.sources).length;
const packValues = Object.values(report.packs ?? {});
let activeKey;
if (flow) {
    const builtin = {iron_ore:"철광석",copper_ore:"구리 광석",coal:"석탄",stone:"돌",iron:"철",copper:"구리",
        iron_stick:"철 막대",copper_stick:"구리 막대",drone:"드론"};
    const buildings = {belt:"벨트",miner:"채굴기",crafter:"제작기",storage:"창고",power_pole:"전신주",
        splitter:"분배기",merger:"합류기",coal_generator:"석탄 발전기",drone_station:"드론 정거장",
        research_building:"연구 시설", main_facility:"주 시설"};
    for (const [k,v] of Object.entries(builtin)) data.labels["base:item/"+k]=v;
    for (const [k,v] of Object.entries(buildings)) data.labels["base:building/"+k]=v;
    const named=new Set(report.recipes.filter(row=>row.displayName).map(row=>row.id));
    for (const [k,r] of Object.entries(flow.links)) {
        if (k.includes(":recipe/") && !named.has(k)) {
            data.labels[k]=Object.keys(r.products).map(nameOf).join(" + ")+" 제작";
        }
    }
    const finalStudy = data.studies[flow.researchOrder.at(-1)];
    activeKey = Object.keys(flow.blocked).find(k=>!k.startsWith("base:")) ??
        finalStudy?.unlocks.find(k=>k.includes(":building/")) ?? finalStudy?.unlocks[0] ?? Object.keys(flow.links)[0];
}
const statuses = {same:"팩 조합 일치 추정", different:"팩 조합 변경", uncertain:"판정 보류", invalid:"프로필 오류"};
const kinds = {items:"품목", fluids:"유체", buildings:"건물", biomes:"바이옴", recipes:"레시피", researches:"연구",goals:"목표"};
const levels = {error:"오류",warning:"경고",info:"참고"};
const sum = row => Object.values(row ?? {}).reduce((a,b)=>a+b, 0);

// Untrusted labels, keys and diagnostic text are always text nodes.
function el(tag, style, ...children) {
    const item = document.createElement(tag);
    if (style) item.className = style;
    for (const child of children.flat()) {
        if (child != null) item.append(child);
    }
    return item;
}
const div = (style,...parts) => el("div",style,...parts);
const paragraph = text => el("p","",text);
const title = text => el("h2","",text);
const small = text => el("small","",text);
const code = text => el("code","mono",text);
const panel = (...parts) => div("panel",...parts);
const note = (...parts) => div("note",...parts);
const heading = (name, desc) => div("section",title(name),paragraph(desc));

function thumb(image, size) {
    const item = el("img");
    item.width = item.height = size;
    item.alt = "";
    item.src = data.icons[image];
    return item;
}
function badge(key, amount) {
    const image = data.attachments?.[key];
    const linked = key.includes(":recipe/") && !key.startsWith("base:");
    const item = el(linked || flow.links[key]?"button":"span","chip",image ? thumb(image,28) : null,nameOf(key),amount == null ? null : " × "+fmt(amount));
    item.title = key;
    if (linked) item.addEventListener("click",()=>{
        nav.querySelector("[data-view=recipes]").click();
        const input = root.querySelector("input[type=search]");
        input.value = key;
        input.dispatchEvent(new Event("input"));
        input.focus();
    });
    else if (flow.links[key]) item.addEventListener("click",()=>{
        activeKey=key;
        nav.querySelector("[data-view=network]").click();
        nav.scrollIntoView({block:"start"});
    });
    return item;
}
const tokens = keys => keys.map(k=>badge(k));
const amounts = rows => rows.map(r=>badge(r.item ?? r.fluid, r.amount));
function table(headers,rows,style) {
    return div("scroller", el("table",style,el("thead","",el("tr","",headers.map(h=>el("th","",h)))),
        el("tbody","",rows.map(row=>el("tr","",row.map(value=>typeof value === "number" ?
            el("td",value === 0 ? "zero num":"num",fmt(value)) : el("td","",value)))))));
}
function dropdown(entries) {
    const menu = el("select");
    for (const [value,label] of entries) {
        const option = el("option","",label);
        option.value = value;
        menu.append(option);
    }
    return menu;
}

function intro() {
    document.getElementById("version").textContent="LOCAL / "+report.modkitVersion;
    const counts = report.counts;
    const state = counts.error ? "error" : counts.warning ? "warning" : "ok";
    const detail = {error:"입력 수정 필요",warning:"검토할 경고 있음",ok:"정적 검사 통과"};
    const name = packValues.length === 1 ? packValues[0].title :
        report.packs && !packCount ? "기본 게임" : "모드 조합 검사";
    document.title = name + " / Planet Miner ModKit";
    const caption = report.definitions ? div("caption",Object.entries(report.definitions).map(([k,v])=>el("span","",kinds[k]+" "+v))) :
        paragraph("오류를 수정하고 다시 검사하면 연구와 생산 경로를 확인할 수 있습니다.");
    const metrics = [["판독한 팩",packCount],["외부 정의",report.definitions ? sum(report.definitions) : "—"],
                     ["오류 / 경고",counts.error+" / "+counts.warning],["연구 재료 슬롯",flow ? sum(report.researchSlots)+" / 120":"—"]];
    document.getElementById("intro").append(
        div("hero",div("",el("h1","",name),caption),el("span","badge "+state,detail[state])),
        div("stats",metrics.map(([key,value])=>div("stat",small(key),el("b","",value)))));
}

function meter(key,value,limit,label) {
    const m = el("meter");
    m.max = limit;
    m.high = limit * 0.85;
    m.optimum = 0;
    m.value = value;
    m.setAttribute("aria-label",key);
    return div("budget",key,code(label ?? fmt(value)+" / "+fmt(limit)),m);
}
function summary() {
    for (const issue of report.issues) {
        const where = issue.file + (issue.line ? " ("+issue.line+", "+issue.column+")" : "");
        root.append(el("article","issue "+issue.severity,
            div("row",el("strong","",levels[issue.severity]+" / "+issue.code),code(issue.path)),
            el("h3","",issue.message),small(issue.hint),note(code(where),code(issue.key))));
    }
    if (sum(report.counts) > report.issues.length) root.append(paragraph("진단 일부만 표시했습니다. 앞쪽 문제부터 확인하세요."));
    if (!flow) return;
    const packs = packValues.map((p,i)=>div("pack",
        div("row",el("strong","",p.title),code("v"+p.version)),
        small(Object.keys(report.packs)[i]),code(p.digest)));
    const images = report.images;
    const slots = sum(report.researchSlots);
    root.append(div("split",
        panel(title("점유량"),meter("외부 정의",sum(report.definitions),512),meter("연구 슬롯",slots,120),
              meter("PNG 파일 크기",images.bytes,33554432,(images.bytes/1048576).toFixed(2)+" / 32 MiB"),
              meter("PNG 픽셀",images.pixels,16777216),note(images.files+"개 파일 / 팩 내 동일 경로는 한 번만 계산합니다.")),
        panel(title("설치 조합"),...packs,paragraph("예상 저장 형식 "+report.saveSchema+" / 실제 슬롯은 열지 않았습니다."))));
    if (report.comparison) {
        const delta = report.comparison;
        root.append(panel(title(statuses[delta.status]),...delta.changes.map(change=>div("pack",
            code(change.pack+" / "+change.path),el("strong","",change.message))),...delta.warnings.map(paragraph)));
    }
    const slotsByItem = Object.entries(report.researchSlots).map(([k,n])=>[nameOf(k),code(k),n]);
    root.append(panel(title("진행 경로"),div("keyline",el("strong","ok","반복 조달 "+flow.reachable.length),
        el("strong",flow.blocked && Object.keys(flow.blocked).length ? "warning":"","미도달 "+Object.keys(flow.blocked).length),
        el("strong","","지급 의존 "+flow.starterOnly.length)),
        paragraph("기본 콘텐츠를 포함한 수치입니다. 건물은 건설 가능성으로 셉니다."),
        Object.keys(flow.placementBlocked).length ? note("자연 자원 부재로 배치 불가 / ",tokens(Object.keys(flow.placementBlocked))) : null,
        Object.keys(flow.blocked).length ? el("details","",el("summary","","미도달 항목과 원인"),...Object.entries(flow.blocked).map(([key,missing])=>
            note(badge(key),code(key),div("",...tokens(missing))))) : null,
        flow.unavailable.length ? note("직접 채취 제외 / ",tokens(flow.unavailable)) : null,
        flow.cycles.map(keys=>note(keys.join(" → "))),
        el("details","",el("summary","","연구 재료의 2주기 보관량"),table(["이름","영구 키","슬롯"],slotsByItem)),
        el("details","",el("summary","","분석 가정과 미검증 범위"),flow.limits.map(paragraph))));
}

function searchList(entries, placeholder, selectItems, render, className) {
    const query = el("input");
    query.type = "search";
    query.placeholder = placeholder;
    query.setAttribute("aria-label",placeholder);
    const select = dropdown([["","전체"], ...selectItems]);
    select.setAttribute("aria-label","분류");
    const count = small("");
    const list = div(className ?? "");
    const controls = div("bar",query,select,count);
    const refresh = ()=>{
        const words = query.value.trim().toLowerCase().split(/\s+/);
        const filtered = entries.filter(x=>(!select.value || x.kind === select.value) &&
            words.every(word=>x.terms.toLowerCase().includes(word)));
        count.textContent = filtered.length+" / "+entries.length;
        list.replaceChildren(...filtered.map(x=>render(x.item)));
        if (!filtered.length) list.append(paragraph("일치하는 항목이 없습니다."));
    };
    query.addEventListener("input",refresh);
    select.addEventListener("change",refresh);
    root.append(controls,list);
    refresh();
    return [controls,list];
}

function recipes() {
    root.append(heading("공정 검색","산출물, 투입물, 제작처, 연구 이름 또는 영구 키로 검색합니다. 표시량은 한 묶음 기준입니다."));
    const entries = report.recipes.map(r=>{
        const ins = [...(r.ingredients ?? []),...(r.fluidIngredients ?? [])];
        const outs = [...(r.output ? [r.output] : []),...(r.fluidOutputs ?? [])];
        const keys = [r.id,r.building,r.gate,...[...ins,...outs,...(r.catalysts ?? []),...(r.byproducts ?? [])].map(p=>p.item ?? p.fluid)];
        return {item:{r,ins,outs},kind:r.building, terms:keys.concat(keys.map(nameOf)).join(" ")};
    });
    const categories = Array.from(new Set(entries.map(x=>x.kind))).map(key=>[key,nameOf(key)]);
    searchList(entries,"예) 감지기, 결합 젤, base:item/iron",categories,({r,ins,outs})=>{
        const fluid = report.fluids[r.id];
        const status = flow.blocked[r.id] ? "미도달" : flow.starterOnly.includes(r.id) ? "지급 의존" : "";
        const condition = c=>c.type==="powerAtLeast" ? "전력 ≥ "+fmt(c.ratio*100)+"%" :
            (c.type.startsWith("output") ? "산출 ":"입력 ")+nameOf(c.item ?? c.fluid)+(c.type.endsWith("Below")?" < ":" ≥ ")+fmt(c.amount);
        return div("card",div("row",el("h3","",nameOf(r.id)),el("strong",status ? "warning":"ok",status || nameOf(r.gate))),
            code(r.id),
            div("route",div("",small("투입"),amounts(ins)),
               div("machine",badge(r.building),small("기본 "+fmt(r.craftTime)+"초 / 작업 전력 "+fmt(r.work)),
                   small("정격 "+fmt(r.workSeconds)+"초 / 작업 에너지 약 "+fmt(r.work*r.workSeconds))),
               div("",small("산출"),amounts(outs))),
            r.catalysts?.length ? note("촉매 / 소모 없음 ",amounts(r.catalysts)) : null,
            r.byproducts?.length ? note("부산물 ",amounts(r.byproducts)) : null,
            r.waitForOutputs ? note("착수 전에 모든 산출 공간을 확인합니다.") : null,
            r.buildingConditions.length ? note("건물 조건 / "+r.buildingConditions.map(condition).join("  /  ")) : null,
            r.when?.length ? note("공정 조건 / "+r.when.map(condition).join("  /  ")) : null,
            fluid ? note("입력 전송 "+fmt(fluid.inputSeconds)+"초 / 가공 "+fmt(fluid.craftSeconds)+"초 / 출력 전송 "+
               fmt(fluid.outputSeconds)+"초",...Object.entries({"입력 한도":fluid.inputCapacity,"출력 한도":fluid.outputCapacity})
                   .filter(([,caps])=>Object.keys(caps).length).map(([label,caps])=>div("",label+" / ",
                   ...Object.entries(caps).map(([k,v])=>badge(k,v)))),
               report.fluidPorts[r.building] ? small("전용 포트가 있습니다. 설계 탭에서 방향과 유체를 확인하세요.") :
               fluid.inputSeconds && fluid.outputSeconds ? small("빈 망은 출력도 받을 수 있습니다. 입력망의 잔량과 공급 방향을 점검하세요.") : null) : null);
    });
}

function network() {
    root.append(heading("공급망 따라가기","한 항목을 중심으로 양쪽의 직접 연결을 표시합니다. 카드를 누르면 그 항목으로 이동합니다."));
    const entries=Object.keys(flow.links);
    const query=el("input");
    query.type="search";
    query.placeholder="항목 이름 또는 영구 키";
    query.setAttribute("aria-label","경로 검색");
    const select=dropdown([]);
    select.setAttribute("aria-label","중심 항목");
    const back=el("button","","이전");
    const history=[];
    const box=div("");
    const info=small("");
    root.append(div("bar network-bar",query,select,back),box,info);
    function edge(key, amount) {
        const image=data.attachments[key];
        const status=flow.blocked[key]?"미도달":flow.starterOnly.includes(key)?"지급 의존":"";
        const item=el("button","edge",image?thumb(image,30):null,div("",nameOf(key),
            amount==null?null:el("strong",""," × "+fmt(amount)),status?small(" / "+status):null,code(key)));
        item.addEventListener("click",()=>jump(key));
        return item;
    }
    const group=(label,rows)=>rows.length?div("collection",small(label),...rows):null;
    function show() {
        const key=activeKey, row=flow.links[key];
        const uses=[], gates=[], other=[], fuel=[], catalysts=[];
        for (const [id,consumer] of Object.entries(flow.links)) {
            if (key in consumer.materials) uses.push(edge(id,consumer.materials[key]));
            if (key in consumer.catalysts) catalysts.push(edge(id,consumer.catalysts[key]));
            if (consumer.required.includes(key)) gates.push(edge(id));
            if (consumer.fuelOptions.includes(key)) fuel.push(edge(id));
            if (consumer.alternatives.includes(key) && !(id in row.products)) other.push(edge(id));
        }
        const status=flow.blocked[key]?"미도달":flow.starterOnly.includes(key)?"지급 의존":"반복 조달 경로 있음";
        const prerequisites=[
            group("필수 설비와 선행 연구 / 목표",row.required.map(k=>edge(k))),
            group("필요 재료",Object.entries(row.materials).map(([k,n])=>edge(k,n))),
            group("유지할 촉매",Object.entries(row.catalysts).map(([k,n])=>edge(k,n))),
            group("이 중 한 경로",row.alternatives.map(k=>edge(k))),
            group("가동용 연료 중 하나",row.fuelOptions.map(k=>edge(k)))].filter(Boolean);
        const next=[
            group("한 묶음 산출",Object.entries(row.products).map(([k,n])=>edge(k,n))),
            group("촉매로 사용하는 공정",catalysts),
            group("소비처와 요구량",uses),group("해금 또는 설비 사용",gates),
            group("공급하거나 지원하는 항목",other),group("연료 사용",fuel)].filter(Boolean);
        const center=div("focus",data.attachments[key]?thumb(data.attachments[key],78):null,
            title(nameOf(key)),code(key),el("b",flow.blocked[key]||flow.starterOnly.includes(key)?"warning":"ok",status),
            row.stockConflict?paragraph("초기 재고 조건 충돌"):null,
            key in flow.placementBlocked?paragraph("자연 자원이 없어 배치 불가"):null,
            row.startupPower?paragraph("명목 착수 하한 "+fmt(row.startupPower)):null,
            key in flow.direct?paragraph(flow.direct[key]?"직접 채취 후보":"직접 채취 제외"):null,
            flow.researchCycles[key]?paragraph("연구 "+fmt(flow.researchCycles[key])+"주기"):null);
        box.replaceChildren(div("connections",
            panel(title("필요한 것"),...prerequisites,prerequisites.length?null:paragraph("표시할 직접 경로가 없습니다.")),
            center,panel(title("연결되는 곳"),...next,next.length?null:paragraph("추가 소비 선언이 없습니다."))));
        info.textContent="수량은 가공 한 묶음, 건물 한 동, 연구 전 주기 기준입니다. 목표는 초기 건물 한 동을 제외한 건설 재료와 납품량의 합계입니다. 촉매와 설비 연료는 분리해 표시합니다.";
        back.disabled=!history.length;
    }
    function refresh(){
        const words=query.value.toLowerCase().trim().split(/\s+/);
        const keys=entries.filter(k=>words.every(w=>(nameOf(k)+" "+k).toLowerCase().includes(w)));
        select.replaceChildren(...keys.map(k=>new Option(nameOf(k)+" / "+k,k)));
        if (!keys.length) {
            box.replaceChildren(paragraph("일치하는 항목이 없습니다."));
            info.textContent="";
            return;
        }
        if (!keys.includes(activeKey)) activeKey=keys[0];
        select.value=activeKey;
        show();
    }
    function jump(key,remember=true) {
        if (remember && key!==activeKey) history.push(activeKey);
        activeKey=key;
        query.value="";
        refresh();
        nav.scrollIntoView({block:"start"});
    }
    query.addEventListener("input", refresh);
    select.addEventListener("change",()=>jump(select.value));
    back.addEventListener("click",()=>jump(history.pop(),false));
    refresh();
}

function research() {
    root.append(heading("연구 순서","기본 연구를 함께 표시합니다. 순번은 조달이 가능한 순서의 한 예이며, 재료는 전체 주기분입니다."));
    const rows = [...flow.researchOrder,...Object.keys(data.studies).filter(k=>!flow.researchOrder.includes(k))];
    for (const [i,key] of rows.entries()) {
        const row = data.studies[key], cycles = flow.researchCycles[key];
        const prefix = i < flow.researchOrder.length ? String(i+1).padStart(2,"0") :
            flow.starterOnly.includes(key) ? "지급 의존":"미도달";
        root.append(div("card",div("row",el("h3","",el("span",i < flow.researchOrder.length?"ok":"warning",prefix+" / "),nameOf(key)),
            code(key)),paragraph("선행 / "+(row.prerequisites.map(nameOf).join(", ") || "없음")),
            div("keyline",small(fmt(row.cycleDuration)+"초 × "+fmt(cycles)+"회"),
                amounts(row.ingredients.map(x=>({item:x.item, amount:x.amount*cycles})))),
            note("해금 / ", tokens(row.unlocks))));
    }
}

function design() {
    const goals = Object.entries(report.goals);
    if (goals.length) {
        root.append(heading("목표와 납품","표시 순서는 선언 순서입니다. 건설과 납품 재료의 경로를 정적으로 확인하며 실제 전력 상태와 납품 진행률은 게임에서 확인합니다."));
        for (const [key,goal] of goals) {
            const status = flow.blocked[key] ? "미도달" : flow.starterOnly.includes(key) ? "지급 의존" : "조달 경로 있음";
            root.append(div("card",div("row",el("h3","",nameOf(key)),small(status)),code(key),
                paragraph(goal.description),goal.prerequisites?.length ? note("선행 / ",tokens(goal.prerequisites)) : null,
                ...(goal.buildings ?? []).map(r=>note(r.powered ? "전력 조건이 있는 건물 " : "건물 ",badge(r.building,r.count))),
                goal.deliveries?.length ? note("누적 납품 ",amounts(goal.deliveries)) : null));
        }
    }
    const ports = Object.entries(report.fluidPorts);
    if (ports.length) {
        const sides = ["North","East","South","West"], names = ["북","동","남","서"];
        const select = dropdown(["기본","오른쪽 90°","180°","왼쪽 90°"].map((s,i)=>[String(i),s]));
        select.setAttribute("aria-label","건물 회전");
        const preview=div("");
        function rotate() {
            const turn = Number(select.value);
            const rows = ports.flatMap(([building,row])=>{
                const [w,h] = row.footprint;
                const size = (turn % 2 ? [h,w] : [w,h]).join("×");
                return row.ports.map(p=>{
                    const [x,y] = p.cell;
                    const cell = [[x,y],[y,w-1-x],[w-1-x,h-1-y],[h-1-y,x]][turn];
                    const side = (sides.indexOf(p.side)+turn)%4;
                    return [badge(building),size,code("["+cell.join(", ")+"]"),names[side]+"쪽",
                        p.direction==="Input"?"입력":"출력",badge(p.fluid)];
                });
            });
            preview.replaceChildren(table(["설비","크기","칸","면","역할","유체"],rows));
        }
        select.addEventListener("change",rotate);
        root.append(heading("유체 포트","회전 후 왼쪽 아래 칸을 [0, 0]으로 표시합니다. 실제 연결 상태와 배관의 남은 유체는 건물 정보에서 확인하세요."),
            panel(div("bar",small("건물 방향"),select),preview));
        rotate();
    }
    const translations = Object.entries(report.translations);
    if (translations.length) {
        root.append(heading("언어별 문구","선언한 번역을 표시합니다. 언어별로 생략한 필드는 원문을 사용합니다."));
        for (const [pack,languages] of translations) {
            const rows = Object.entries(languages).flatMap(([lang,entries])=>Object.entries(entries).map(([key,fields])=>[
                lang,div("",key==="@pack" ? report.packs[pack].title : nameOf(key),code(key)),
                fields.displayName ?? "원문",fields.description ?? "원문"]));
            root.append(panel(title(pack),table(["언어","대상","이름","설명"],rows)));
        }
    }
}

function resources() {
    root.append(heading("직접 채취와 대체 공정","조달 가능한 채굴기, 취수기와 대체 레시피를 표시합니다. 셀의 수가 매장량이나 건설 가능 칸 수를 보장하지 않습니다."));
    root.append(panel(table(["자원","채취 후보","조달 경로"],Object.entries(flow.direct).map(([k,v])=>
        [div("",badge(k),el("div","",code(k))),v ? "있음":"없음",tokens(flow.routes[k] ?? [])]))));
    if (!report.survey) {
        root.append(paragraph("이 조합에 연결한 Unity 지형 표본이 없습니다. 위 표는 설정값에 따른 정적 분석입니다."));
        return;
    }
    const all = report.survey;
    const radii = [...new Set(all.map(s=>s.radius))].sort((a,b)=>a-b);
    const select = dropdown(radii.map(r=>[String(r),(2*r+1)+" × "+(2*r+1)+" 청크"]));
    select.setAttribute("aria-label","표본 범위");
    const target = div("panel");
    root.append(div("bar",title("시드별 자원 셀 수"),select),target);
    const refresh = ()=>{
        const list = all.filter(x=>x.radius === Number(select.value));
        const keys = Object.keys(list[0].counts);
        const missing = list.filter(x=>x.missing.length).length;
        const placement = list.filter(x=>x.placementBlocked.length);
        const limited = list.filter(x=>x.limited.length);
        const totals = keys.map(key=>list.filter(x=>x.counts[key]>0).length);
        target.replaceChildren(el("h3","",list.length+"개 시드 / 자원 누락 "+missing+"곳 / 배치 제약 "+placement.length+"곳 / 그 밖의 진행 제약 "+limited.length+"곳"),
            paragraph("표본에서 0칸인 자원의 직접 채취만 제외한 뒤 경로를 다시 계산했습니다."),
            table(["시드",...keys.map(k=>nameOf(k))],[["출현",...totals],...list.map(s=>[String(s.seed),...keys.map(k=>s.counts[k])])],"heat"),
            ...placement.map(x=>note("시드 "+x.seed+" / 자연 자원 부재로 배치 불가 ",tokens(x.placementBlocked))),
            ...limited.map(x=>note("시드 "+x.seed+" / 그 밖의 미도달 또는 지급 의존 ",tokens(x.limited))));
    };
    select.addEventListener("change", refresh);
    refresh();
}

function tilePreview(card) {
    const connected=card.size[0]===1024, columns=connected?8:4, width=connected?120:160;
    const tiles=dropdown(Array.from({length:connected?47:16},(_,i)=>[String(i),"타일 "+i]));
    tiles.setAttribute("aria-label",nameOf(card.key)+" 타일 번호");
    const canvases=[16,32,96].map(n=>{
        const surface=el("canvas");
        surface.width=surface.height=n;
        return surface;
    });
    const image=el("img");
    function draw() {
        if (!image.naturalWidth) return;
        const i=Number(tiles.value), x=i%columns*(width+8)+4, y=Math.floor(i/columns)*(width+8)+4;
        for (const surface of canvases) {
            const ctx=surface.getContext("2d");
            ctx.clearRect(0,0,surface.width,surface.height);
            ctx.drawImage(image,x,y,width,width,0,0,surface.width,surface.height);
        }
    }
    image.addEventListener("load",draw);
    image.src=data.icons[card.image];
    tiles.addEventListener("change",draw);
    return div("",div("sprites",canvases),div("row",small(card.atlas==="deposit" ? "광맥 아틀라스":"유체원 아틀라스"),tiles));
}

function pictures() {
    root.append(heading("텍스처 비교","왼쪽부터 16픽셀, 32픽셀, 최대 96픽셀입니다. 건물은 아래 격자에서 점유 비율을 비교할 수 있습니다. 실제 게임의 정렬과 배율은 별도입니다."));
    const entries = data.cards.map(x=>({item:x,kind:x.group,terms:[x.key,nameOf(x.key),x.name].join(" ")}));
    const groups = [...new Set(entries.map(x=>x.kind))].map(k=>[k,kinds[k]]);
    const [bar,list] = searchList(entries,"이름, 키 또는 PNG 파일명",groups,card=>{
        let footprint=null;
        if (card.footprint) {
            const [w,h]=card.footprint, scale=Math.min(24,Math.floor(176/Math.max(w,h)));
            const icon=thumb(card.image,scale*w);
            icon.height=scale*h;
            footprint=div("footprint",icon);
            footprint.style.setProperty("--step",scale+"px");
            footprint.title="한 칸 "+scale+"픽셀";
        }
        const box = el("article","card",card.atlas ? tilePreview(card) : div("sprites",...[16,32,96].map(n=>thumb(card.image,n))),
            el("h3","",nameOf(card.key)),small(kinds[card.group]+" / "+card.size.join("×")+" px"+
                (card.footprint ? " / "+card.footprint.join("×")+"칸":"")),footprint,code(card.name),code(card.key));
        return box;
    },"gallery");
    const toggle = el("button","","밝은 배경");
    toggle.addEventListener("click",()=>{toggle.textContent = list.classList.toggle("light") ? "어두운 배경":"밝은 배경";});
    bar.append(toggle);
}

const powerUnitScale = 2**149;
const powerFloat = new Float32Array(1);
const powerBits = new Uint32Array(powerFloat.buffer);
// The smallest positive float32 also represents the exact rated products in the supported range.
const powerUnits = value => BigInt(value * powerUnitScale);
const powerSum = values => values.reduce((total, value) => total + value, 0n);

function ratedPowerTotal(energies) {
    // Keep a residual for rated products. The game’s PowerBudgetAmount also tracks fuel and charging residuals.
    let total = 0, remainder = 0;
    for (const energy of energies) {
        const subtotal = total + energy;
        const lost = total >= energy ? (total - subtotal) + energy : (energy - subtotal) + total;
        const adjustment = remainder + lost;
        total = subtotal + adjustment;
        remainder = adjustment - (total - subtotal);
    }
    return powerUnits(total) + powerUnits(remainder);
}

function powerShare(numerator, denominator) {
    if (numerator === 0n) return 0;
    // Round the exact quotient to binary64 before the public float32 conversion.
    let shift = 52 + denominator.toString(2).length - numerator.toString(2).length;
    let scaled = numerator << BigInt(shift);
    if (scaled < denominator << 52n) {
        scaled <<= 1n;
        shift++;
    }
    const lower = scaled / denominator;
    const twiceRemainder = 2n * (scaled % denominator);
    const roundUp = twiceRemainder > denominator || (twiceRemainder === denominator && lower % 2n === 1n);
    return Number(roundUp ? lower + 1n : lower) * 2**-shift;
}

function startPowerRatio(available, requested) {
    if (available >= requested) return 1;
    powerFloat[0] = powerShare(available, requested);
    const scaledAvailable = available * BigInt(powerUnitScale);
    if (powerUnits(powerFloat[0]) * requested > scaledAvailable) powerBits[0]--;
    const lowerUnits = powerUnits(powerFloat[0]);
    const lowerIsOdd = powerBits[0] % 2 === 1;
    powerBits[0]++;
    const midpoint = (lowerUnits + powerUnits(powerFloat[0])) * requested;
    const doubled = 2n * scaledAvailable;
    if (doubled < midpoint || (doubled === midpoint && !lowerIsOdd)) powerBits[0]--;
    return Math.min(powerFloat[0], 1 - 2**-24);
}

function floorPowerEnergy(energy, shareNumerator, shareDenominator) {
    const numerator = energy * shareNumerator;
    powerFloat[0] = Number(numerator / shareDenominator) / powerUnitScale;
    if (powerUnits(powerFloat[0]) * shareDenominator > numerator) powerBits[0]--;
    return powerFloat[0];
}

function powerProbe(passive, fuel, loads, threshold, intervals) {
    const limit = Math.fround(threshold);
    const rows = intervals.map(seconds => {
        const elapsed = Math.fround(Math.min(seconds, 0.1));
        const rates = [...passive, ...fuel].map(value => Math.fround(value) * elapsed);
        const needs = loads.map(value => Math.fround(value) * elapsed);
        const production = rates.map(value => powerUnits(Math.fround(value)));
        const demands = needs.map(value => powerUnits(Math.fround(value)));
        const base = production.slice(0, passive.length);
        const fueled = production.slice(passive.length);
        const requested = powerSum(demands);
        const baseTotal = powerSum(base), fuelTotal = powerSum(fueled);
        const baseUse = requested < baseTotal ? requested : baseTotal;
        const remaining = requested - baseUse;
        const fuelUse = remaining < fuelTotal ? remaining : fuelTotal;
        const generation = [
            ...base.map(energy => floorPowerEnergy(energy, baseUse, baseTotal)),
            ...fueled.map(energy => floorPowerEnergy(energy, fuelUse, fuelTotal)),
        ];
        const assigned = powerSum(generation.map(powerUnits));
        const allocations = demands.map(energy => floorPowerEnergy(energy, assigned, requested));
        const ratio = Math.fround(powerShare(assigned, requested));
        const startRatio = startPowerRatio(ratedPowerTotal(rates), ratedPowerTotal(needs));
        return {seconds, ratio, startRatio, threshold: limit, generation, allocations,
            eligible: ratio > 0 && allocations.every(energy => energy > 0) && startRatio >= limit};
    });
    const nominal = Math.min(1, sum([...passive, ...fuel]) / sum(loads));
    const sensitive = rows.some(row => row.eligible !== rows[0].eligible);
    return {nominal, rows, sensitive};
}

function powerNumber(text) {
    return /^[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:e[+-]?\d+)?$/i.test(text.trim()) ? Number(text) : NaN;
}

function powerList(text, optional = false) {
    return optional && !text.trim() ? [] : text.split(/[,，]/).map(powerNumber);
}

function power() {
    root.append(heading("전력 경계 계산","발전기와 소비자가 한 전력망에 연결되고 연료가 충분한 경우를 계산합니다. 무연료 발전을 먼저 배정하며, 발전량과 소비량은 장치별로 내립니다."));
    function input(value, label) {
        const field = el("input");
        field.value = value;
        field.autocomplete = "off";
        field.setAttribute("aria-label",label);
        return field;
    }
    const supply = input("40","공급"), fuel = input("","연료 발전"), demand = input("36, 14","수요"), ratio = input("80","하한");
    fuel.placeholder = "선택 입력";
    ratio.inputMode = "decimal";
    const output = div("");
    function compute() {
        const passive = powerList(supply.value), fueled = powerList(fuel.value, true), loads = powerList(demand.value);
        const limit = powerNumber(ratio.value) / 100;
        if (![...passive, ...fueled, ...loads].every(value => value >= 0.001 && value <= 1e6) || !(limit >= 0.001 && limit <= 1)) {
            output.replaceChildren(paragraph("무연료 발전 정격과 작업 수요를 쉼표로 구분해 입력하세요. 장치별 범위는 0.001~1000000, 하한은 0.1~100%입니다. 연료 발전 정격은 비워 둘 수 있습니다."));
            return;
        }
        const result = powerProbe(passive, fueled, loads, limit, [0.1, 0.0625, 0.05, 1/60]);
        const rows = result.rows.map(row => [fmt(row.seconds)+"초", row.ratio.toFixed(10), row.startRatio.toFixed(10),
            row.threshold.toFixed(10), row.eligible ? "하한 충족" : "대기"]);
        const energyRows = result.rows.map(row => [fmt(row.seconds)+"초", row.generation.slice(0, passive.length).join(", "),
            row.generation.slice(passive.length).join(", ") || "—", row.allocations.join(", ")]);
        const details = el("details","power-energies",el("summary","","발전기와 소비자별 틱 에너지"),
            paragraph("각 목록은 입력한 장치 순서입니다."),
            table(["틱 간격","무연료 발전량","연료 발전량","소비자 배정량"],energyRows,"energy-values"));
        details.open = output.querySelector("details")?.open ?? false;
        output.replaceChildren(heading("명목 공급률 "+fmt(100*result.nominal)+"%",
            "진행은 실제 배정 에너지로 제한하며 새 묶음과 수집에는 착수 비율을 사용합니다."),
            table(["틱 간격","실제 공급률","착수 비율","비교 하한","전력 조건"],rows,"power-ratios"),
            details, result.sensitive ? note(el("b","warning","틱 간격에 따라 판정이 바뀝니다. 공급 여유를 두세요.")) : null);
    }
    for (const field of [supply,fuel,demand,ratio]) field.addEventListener("input",compute);
    root.append(panel(div("power-grid",el("label","","무연료 발전 정격",supply),el("label","","연료 발전 정격",fuel),
        el("label","","작업 수요",demand),el("label","","최소 공급률 (%)",ratio)),
        paragraph("발전 정격과 수요는 장치별로 쉼표로 구분하세요."),output));
    compute();
    const consumers = Object.fromEntries(report.recipes.flatMap(r=>{
        const ratio=Math.max(0,...r.condition.filter(c=>c.type==="powerAtLeast").map(c=>c.ratio));
        return ratio ? [[r.id,[r.work,ratio]]] : [];
    }));
    if (Object.keys(consumers).length) {
        root.append(heading("조건부 공정","공정을 선택하면 첫 번째 소비자의 수요와 건물 / 공정 중 더 높은 하한이 적용됩니다. 나머지 수요는 별도로 지정하세요."));
        for (const [id,[load,threshold]] of Object.entries(consumers)) {
            const b = el("button","",nameOf(id)+" / "+load+" / "+fmt(100*threshold)+"%");
            b.addEventListener("click",()=>{
                demand.value=[load,...demand.value.split(/[,，]/).slice(1)].join(",");
                ratio.value=String(100*threshold);
                compute();
            });
            root.append(b);
        }
    }
}

intro();
const tabs = [["summary","진단과 호환",summary]];
if (flow) tabs.push(["network","공급망",network],["recipes","공정 검색",recipes],["research","연구 순서",research],
    ["resources","자원과 시드",resources],["pictures","텍스처",pictures],["power","전력 계산",power]);
if (flow && [report.goals,report.fluidPorts,report.translations].some(r=>Object.keys(r).length))
    tabs.push(["design","설계",design]);
const nav = document.querySelector("nav");
for (const [key,label,show] of tabs) {
    const button = el("button","",label);
    button.dataset.view = key;
    button.addEventListener("click",()=>{
        for (const tab of nav.children) tab.setAttribute("aria-pressed",String(button===tab));
        root.replaceChildren();
        show();
    });
    nav.append(button);
}
nav.firstElementChild.click();
