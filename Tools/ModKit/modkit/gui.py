"""Local desktop front end. Tk stays on the main thread and never opens the game."""
from __future__ import annotations

import webbrowser
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass
from datetime import datetime
from pathlib import Path
from tempfile import mkdtemp
import tkinter as tk
from tkinter import filedialog, ttk

from . import __version__
from .analysis import inspect
from .cli import STATUS
from .exports import check_destination, encode, runtime_zip, snapshot
from .diagnostics import clipped
from .report import render
from .sources import check_path


@dataclass(frozen=True)
class Request:
    sources: tuple[Path, ...]
    output: Path
    baseline: Path | None = None
    survey: Path | None = None
    strict: bool = False
    export: bool = False
    pack_id: str = ""
    keep_set: bool = False


def run_check(request):
    """Inspect selected sources and write a new report folder only after rendering succeeds."""
    if not request.sources:
        raise ValueError("ZIP 또는 팩 폴더를 하나 이상 선택하세요.")
    check_path(request.output, directory=True)
    destination = request.output.resolve()
    check_destination(destination/"ModKit", request.sources)
    result = inspect(request.sources, baseline=request.baseline, survey=request.survey)
    report = result.report
    status = result.status(request.strict)
    files = {"Check.json":encode(report), "Report.html":render(result).encode("utf-8")}
    notes = []
    if status != 1:
        files["Profile.json"] = encode(result.profile)
        if request.export:
            packs = result.issues.packs
            key = request.pack_id or (next(iter(packs)) if len(packs) == 1 else None)
            if key in packs:
                files["Runtime.zip"] = runtime_zip(packs[key])
                notes.append(f"{key} 실행 파일만 ZIP에 담았습니다. 설명서와 의존 팩은 별도입니다.")
            else:
                notes.append("내보낼 팩 ID를 확인한 뒤 다시 검사하세요. ZIP을 생략했습니다.")
    else:
        notes.append("오류 또는 엄격 검사 경고로 프로필, ZIP과 조합 보관을 생략했습니다.")
    out = Path(mkdtemp(dir=destination, prefix=datetime.now().strftime("ModKit-%Y%m%d-%H%M%S-")))
    check_path(out, directory=True)
    for name, raw in files.items():
        with (out / name).open("xb") as handle:
            handle.write(raw)
    if request.keep_set and status != 1:
        count = snapshot(out/"Snapshot", result, sources=request.sources)
        notes.append(f"Snapshot 폴더에 팩 조합 전체를 보관하고 파일 {count}개를 대조했습니다.")
    counts = report["counts"]
    summary = f"오류 {counts['error']}    경고 {counts['warning']}    참고 {counts['info']}"
    if "comparison" in report:
        summary += "    /    " + STATUS[report["comparison"]["status"]]
    lines = [summary, str(out), ", ".join(files), *notes]
    for item in report["issues"]:
        location = item["file"] + (f" ({item['line']}, {item['column']})" if item["line"] else "")
        lines.extend(("", f"[{item['code']}] {item['message']}", location, item["path"], item["hint"]))
    if sum(counts.values()) > len(report["issues"]):
        lines.append("진단을 일부만 표시합니다. 앞쪽 문제부터 확인하세요.")
    return out, status, "\n".join(lines)


class Window:
    def __init__(self, root):
        self.root = root
        root.title(f"Planet Miner / ModKit {__version__}")
        root.minsize(760, 650)
        root.geometry("900x765")
        root.protocol("WM_DELETE_WINDOW", self.close)
        self.worker = ThreadPoolExecutor(max_workers=1)
        self.task = None
        self.report = None
        self.actions = []
        body = ttk.Frame(root, padding=(24,18))
        body.pack(fill="both", expand=True)
        body.columnconfigure(1,weight=1)
        body.rowconfigure(3,weight=1)
        body.rowconfigure(11,weight=2)

        ttk.Label(body,text="Planet Miner   /   모드 검사", font=("Malgun Gothic",18,"bold")).grid(
            row=0,column=0,columnspan=3,sticky="w")
        ttk.Label(body,text="선택한 팩을 한 조합으로 검사합니다. 게임 설치, 저장 슬롯과 활성 설정은 변경하지 않습니다.").grid(
            row=1,column=0,columnspan=3,sticky="w",pady=(5,14))
        tools=ttk.Frame(body)
        tools.grid(row=2,column=0,columnspan=3,sticky="ew")
        self._button(tools,"ZIP / manifest 추가",self.pick_files).pack(side="left")
        self._button(tools,"팩 폴더 추가",self.pick_folder).pack(side="left",padx=8)
        self._button(tools,"목록에서 제외",self.remove).pack(side="right")
        self.inputs=tk.Listbox(body,height=5,selectmode="extended",exportselection=False,
                               activestyle="none",relief="flat",font=("Malgun Gothic",10))
        self.inputs.grid(row=3,column=0,columnspan=3,sticky="nsew",pady=(7,0))
        scroll=ttk.Scrollbar(body,orient="vertical",command=self.inputs.yview)
        scroll.grid(row=3,column=3,sticky="ns",pady=(7,0))
        across=ttk.Scrollbar(body,orient="horizontal",command=self.inputs.xview)
        across.grid(row=4,column=0,columnspan=3,sticky="ew",pady=(0,7))
        self.inputs.configure(yscrollcommand=scroll.set,xscrollcommand=across.set)
        self.inputs.bind("<Delete>",lambda _: self.remove())
        self.baseline=self._path(body,5,"기준 프로필 (선택)")
        self.survey=self._path(body,6,"지형 표본 (선택)")
        self.output=self._path(body,7,"결과 폴더",directory=True)

        extra=ttk.Frame(body)
        extra.grid(row=8,column=0,columnspan=3,sticky="ew",pady=(12,10))
        self.strict=tk.BooleanVar(root)
        self.export=tk.BooleanVar(root)
        self.keep_set=tk.BooleanVar(root)
        self.pack_id=tk.StringVar(root)
        for label,flag in [("경고도 실패 처리",self.strict),("조합 전체 보관",self.keep_set),("한 팩 ZIP 만들기",self.export)]:
            button=ttk.Checkbutton(extra,text=label,variable=flag)
            button.pack(side="left",padx=(0,16))
            self.actions.append(button)
        ttk.Label(extra,text="여러 팩 중 내보낼 ID").pack(side="left",padx=(0,6))
        pack=ttk.Entry(extra,textvariable=self.pack_id,width=20)
        pack.pack(side="left",fill="x",expand=True)
        self.actions.append(pack)
        bottom=ttk.Frame(body)
        bottom.grid(row=9,column=0,columnspan=3,sticky="ew",pady=(2,9))
        self._button(bottom,"검사하기",self.submit).pack(side="left")
        self.progress=ttk.Progressbar(bottom,length=100,mode="indeterminate")
        self.progress.pack(side="left",padx=(12,6))
        self.state=tk.StringVar(root,value="입력을 선택하세요")
        ttk.Label(bottom,textvariable=self.state).pack(side="left",padx=8)
        self.open_button=ttk.Button(bottom,text="보고서 열기",command=self.open_report,state="disabled")
        self.open_button.pack(side="right")
        ttk.Separator(body).grid(row=10,column=0,columnspan=3,sticky="ew")
        self.text=tk.Text(body,height=9,wrap="word",relief="flat",padx=12,pady=10,font=("Malgun Gothic",10),
                          background="#13232e",foreground="#e4f4f5",selectbackground="#366477")
        self.text.grid(row=11,column=0,columnspan=3,sticky="nsew",pady=(8,0))
        scroll=ttk.Scrollbar(body,command=self.text.yview)
        scroll.grid(row=11,column=3,sticky="ns",pady=(8,0))
        self.text.configure(yscrollcommand=scroll.set)
        self.log("결과 폴더 아래에 매번 새 폴더를 만듭니다.\n보고서에 선택한 파일의 경로와 이미지가 포함됩니다.\n"
                 "저장 호환성 비교에는 이전 검사에서 만든 Profile.json을 사용하세요.")

    def log(self, message):
        self.text.configure(state="normal")
        self.text.delete("1.0","end")
        self.text.insert("end",message)
        self.text.configure(state="disabled")

    def _button(self, panel, title, command):
        button=ttk.Button(panel,text=title,command=command)
        self.actions.append(button)
        return button

    def _path(self, parent, row, label, directory=False):
        value=tk.StringVar(self.root)
        def select():
            params=dict(parent=self.root,title=label)
            path=filedialog.askdirectory(mustexist=True,**params) if directory else filedialog.askopenfilename(
                filetypes=[("JSON","*.json")],**params)
            if path:
                value.set(path)
        ttk.Label(parent,text=label).grid(row=row,column=0,sticky="w")
        entry=ttk.Entry(parent,textvariable=value)
        entry.grid(row=row,column=1,sticky="ew",padx=10,pady=4)
        self.actions.append(entry)
        self._button(parent,"찾기",select).grid(row=row,column=2,sticky="ew")
        return value

    def add(self, paths):
        current={Path(s) for s in self.inputs.get(0,"end")}
        for value in paths:
            path=Path(value)
            if path not in current:
                self.inputs.insert("end",str(path))
                current.add(path)

    def pick_files(self):
        self.add(filedialog.askopenfilenames(parent=self.root,title="설치 전 팩 선택",
                                             filetypes=[("모드 파일","*.zip manifest.json"),("ZIP","*.zip"),("JSON","*.json")]))

    def pick_folder(self):
        folder=filedialog.askdirectory(parent=self.root,title="manifest.json이 있는 폴더",mustexist=True)
        if folder:
            self.add([folder])

    def remove(self):
        if self.task is None:
            for idx in reversed(self.inputs.curselection()):
                self.inputs.delete(idx)

    def submit(self):
        if self.task is not None:
            return
        if not self.output.get().strip():
            self.state.set("결과 폴더를 지정하세요")
            return
        def optional(field):
            value=field.get().strip()
            return Path(value) if value else None
        request=Request(tuple(Path(s) for s in self.inputs.get(0,"end")),Path(self.output.get().strip()),
                        optional(self.baseline),optional(self.survey),self.strict.get(),self.export.get(),
                        self.pack_id.get().strip(),self.keep_set.get())
        self.open_button.configure(state="disabled")
        self.report=None
        for widget in self.actions:
            widget.configure(state="disabled")
        self.state.set("팩 검사 중")
        self.progress.start(12)
        self.task=self.worker.submit(run_check,request)
        self.root.after(70,self.poll)

    def poll(self):
        if not self.task.done():
            self.root.after(70,self.poll)
            return
        self.progress.stop()
        for widget in self.actions:
            widget.configure(state="normal")
        try:
            folder,status,message=self.task.result()
            self.report=folder/"Report.html"
            self.open_button.configure(state="normal")
            self.state.set({0:"검사 완료",1:"입력 확인 필요",3:"조합 차이 또는 판정 보류"}[status])
            self.log(message)
        except Exception as exc:
            self.state.set("검사 중단")
            self.log(clipped(str(exc)))
        finally:
            self.task=None

    def open_report(self):
        if self.report:
            try:
                check_path(self.report)
                webbrowser.open(self.report.resolve().as_uri())
            except (ValueError,OSError) as exc:
                self.log(clipped(str(exc)))

    def close(self):
        if self.task is not None:
            self.state.set("검사 종료 후 닫을 수 있습니다")
            return
        self.worker.shutdown(wait=False)
        self.root.destroy()


def start():
    root=tk.Tk()
    Window(root)
    root.mainloop()
