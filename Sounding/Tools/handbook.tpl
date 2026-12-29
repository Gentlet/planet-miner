<!doctype html>
<html lang="ko"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>심층 측선 / 현장 도감</title>
<style>
:root{color-scheme:dark;--ink:#e9f1f0;--cyan:#72f0dc;--mute:#a8bcc8;--amber:#ffbb70;--wire:#334b54}
*{box-sizing:border-box}body{margin:0;background:#0c151e;color:var(--ink);font:15px/1.65 "Malgun Gothic",sans-serif;word-break:keep-all}
main,header,nav{max-width:1160px;margin:auto;padding:0 34px} header{padding-top:38px;padding-bottom:26px;display:flex;align-items:center;justify-content:space-between;gap:32px}
h1,h2,h3,p{margin:0}h1{font-size:clamp(42px,5vw,70px);line-height:1.28;letter-spacing:-.05em;margin:8px 0 16px}
h2{font-size:29px;letter-spacing:-.04em;margin:52px 0 14px}h3{font-size:19px}p{color:var(--mute);margin:.4em 0;max-width:72ch}
small,strong,.eyebrow{color:var(--cyan);font-size:13px;font-weight:bold}.eyebrow{font:700 13px monospace;letter-spacing:.18em}
a{text-decoration:none;color:var(--cyan)}a:hover{color:var(--amber)}nav{display:flex;gap:26px;position:sticky;top:0;z-index:5;background:#0c151ef5;border-block:1px solid var(--wire);padding-block:14px;overflow:auto;white-space:nowrap;font-weight:700}
[id]{scroll-margin-top:82px}article:target{outline:2px solid var(--cyan)}img{object-fit:contain;vertical-align:middle}
.hero{position:relative;display:grid;place-items:center;width:330px;flex-shrink:0;background:radial-gradient(circle,#1c5260 0,transparent 67%)}
.hero:after,.hero:before{content:"";position:absolute;width:245px;height:245px;border-radius:50%;border:1px dashed #66f4de57}
.hero:after{width:291px;height:291px;border-style:solid;border-color:#66f4de1f}
.hero img{margin:38px 0;z-index:1;filter:drop-shadow(0 12px 10px #00141b99)}
.grid,.cards{display:grid;gap:12px;grid-template-columns:repeat(2,minmax(0,1fr))}.cards{grid-template-columns:repeat(3,minmax(0,1fr))}
article,.panel{display:flex;gap:18px;padding:19px;background:#14232f;border:1px solid #243944;border-radius:12px}
article img{align-self:flex-start;flex-shrink:0;margin-top:3px}.cards article{gap:13px}.cards p{font-size:13px}
strong{font:700 26px monospace;color:var(--amber)}.cost{color:#ffe0b2}.tag{vertical-align:middle;display:inline-flex;align-items:center;gap:7px;color:var(--ink);margin:3px 8px 3px 0;font-size:14px}a.tag:hover{text-decoration:underline}
.line{display:grid;grid-template-columns:1.5fr 1fr 1fr;gap:20px;align-items:center;padding:14px 10px;border-top:1px solid var(--wire)}
.via{display:grid;grid-template-columns:48px auto;align-items:center}.via img{grid-row:span 2}.via b{font-size:14px}.via small{font-size:12px}
.panel{display:block;border-left:3px solid var(--cyan);padding:22px 26px}.panel input{position:absolute;opacity:0;width:1px;height:1px}
label{padding:7px 15px;display:inline-block;cursor:pointer;color:var(--mute);border:1px solid var(--wire);border-radius:8px;margin:4px;font-weight:700}
input:checked+label{background:var(--cyan);color:#122633}input:focus-visible+label{outline:2px solid white}
.batch{display:none;padding:18px 0 2px}.batch b{font-size:22px;color:var(--amber)}.batch p{max-width:none}
@@RULES@@
.steps{display:grid;grid-template-columns:repeat(3,1fr);gap:14px;margin-top:22px}
.steps div{padding:15px 18px;border-radius:10px;border:1px solid var(--wire);background:#13242f}.steps p{font-size:14px}
.steps img{float:right;margin:3px 0 3px 10px}.steps b{color:var(--amber)}
footer{border-top:1px solid var(--wire);margin:42px 0;padding:20px 0;color:var(--mute)}
@media(max-width:950px){.cards{grid-template-columns:repeat(2,minmax(0,1fr))}.hero{width:215px}.hero:before,.hero:after{display:none}}
@media(max-width:740px){.hero{display:none}nav,header,main{padding-inline:16px}.cards,.grid,.steps,.line{grid-template-columns:1fr}.line{gap:6px}.via{border-left:2px solid var(--amber);padding-left:12px}article{padding:14px}nav{font-size:13px;gap:6px 16px;flex-wrap:wrap} [id]{scroll-margin-top:112px}.panel{padding:12px}h2{font-size:24px}}
@media print{nav{position:static}article,.line,.panel{break-inside:avoid}body{background:white;color:#112030}*{color:#152c37!important;background:none!important}}
</style></head><body>
<header><div><div class="eyebrow">SOUNDING &nbsp; / &nbsp; FIELD MANUAL &nbsp; 1.0.0</div>
<h1>심층 측선</h1>
<p>서로 다른 깊이를 가리키는 두 신호. 지층에 탐침을 내려 반사파를 수신하고 자이로로 두 기록의 기준을 맞추세요. 세 관측소를 한 전력망에 연결하면 세 곳에서 전력 180을 얻습니다.</p>
<p class="cost">광맥 3종 &nbsp; / &nbsp; 품목 26종 &nbsp; / &nbsp; 유체 4종 &nbsp; / &nbsp; 건물 16종 &nbsp; / &nbsp; 공정 32개</p></div>
<div class="hero"><img src="beacon.png" width="202" height="202" alt="심층 관측소"></div></header>
<nav><a href="#order">건설 소요량</a><a href="#paths">생산 경로</a><a href="#tech">연구 순서</a><a href="#machines">설비</a><a href="#recipes">제작표</a><a href="#goods">품목과 유체</a><a href="README.md">설치 안내 ↗</a></nav>
<main>
<h2 id="order">관측소 건설 소요량</h2>
<div class="panel">@@CHOICE@@<p>위는 건설비, 아래는 그 원료입니다. 채취는 광맥과 샘을, 합성은 기본 자원으로 만든 대체재를 사용합니다. 묶음 올림과 잔량 공유를 반영했습니다. 설비 건설, 연구, 발전 연료, 배관의 충전량은 별도입니다.</p></div>
<h2 id="paths">생산 경로</h2>
<div class="steps">
<div><img src="quartz.png" width="52" height="52" alt=""><b>01 / 결정</b><p>청명석 → 압전 모래 → 웨이퍼 → 렌즈와 위상 결정</p></div>
<div><img src="shale.png" width="52" height="52" alt=""><b>02 / 구조재</b><p>이판암 → 층판 → 소결 애자와 내압 프레임</p></div>
<div><img src="amber.png" width="52" height="52" alt=""><b>03 / 절연</b><p>호박 → 정제 수지 → 절연 바니시 → 도광 섬유와 검출 코일</p></div>
<div><img src="probe.png" width="52" height="52" alt=""><b>04 / 하강</b><p>감지기 3개 중 2개를 탐침으로 보냅니다. 결합 젤을 연결하세요.</p></div>
<div><img src="receiver.png" width="52" height="52" alt=""><b>05 / 수신</b><p>기록계와 반사판을 합칩니다. 전용 조립실에 바니시를 공급하세요.</p></div>
<div><img src="gyro.png" width="52" height="52" alt=""><b>06 / 교정</b><p>교정 한 번에 감지기 1개를 씁니다. 두 배관을 분리하고 자이로는 2개가 쌓이기 전에 출고하세요.</p></div>
</div>
<h2 id="tech">연구 순서</h2><p>기본 연구 4개와 새 연구 13개를 함께 표시합니다. 재료는 전체 주기의 합계입니다. 각 단계에서 소모할 재료를 추가로 생산하세요.</p><br><div class="grid">@@TECH@@</div>
<h2 id="machines">설비</h2><div class="grid">@@MACHINES@@</div>
<h2 id="recipes">제작표</h2><p>입력 → 설비와 해금 연구 → 한 묶음 산출. 신규 품목과 유체의 아이콘을 선택하면 사용처로 이동합니다.</p><br>@@RECIPES@@
<h2 id="goods">품목과 유체</h2><div class="cards">@@CARDS@@</div>
<footer>SOUNDING / Planet Miner 외부 모드 &nbsp; <a href="#order">위로 ↑</a></footer></main></body></html>
