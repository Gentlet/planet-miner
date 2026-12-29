"""Desktop view for the explicitly selected slot and optional comparison file."""
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import tkinter as tk
from tkinter import filedialog, ttk
from tkinter.scrolledtext import ScrolledText

from .cli import save_new
from .exports import encode
from .slot_report import inspect, summary


class Window:
    def __init__(self, root):
        self.root = root
        self.pool = ThreadPoolExecutor(max_workers=1)
        self.work = None
        self.result = None
        self.slot, self.against = tk.StringVar(root), tk.StringVar(root)
        self.status = tk.StringVar(root, "검사용 사본을 선택하세요.")
        self.controls = []
        root.title("Planet Miner  /  저장 조합 확인")
        root.minsize(610, 400)
        panel = ttk.Frame(root, padding=18)
        panel.pack(fill="both", expand=True)
        panel.columnconfigure(1, weight=1)
        panel.rowconfigure(6, weight=1)
        ttk.Label(panel, text="저장에 필요한 팩", font=("TkDefaultFont", 15, "bold")).grid(
            row=0, column=0, columnspan=4, sticky="w")
        ttk.Label(panel, text="선택한 파일만 읽습니다. 복원 판정과 모드 적용은 게임에서 진행하세요.").grid(
            row=1, column=0, columnspan=4, sticky="w", pady=(5, 12))
        for row, field, label in ((2, self.slot, "저장 사본"), (3, self.against, "비교 파일")):
            ttk.Label(panel, text=label).grid(row=row, column=0, sticky="w", padx=(0, 12))
            ttk.Entry(panel, textvariable=field, state="readonly").grid(row=row, column=1, sticky="ew", pady=4)
            self.button(panel, "선택", lambda f=field: self.pick(f)).grid(row=row, column=2, padx=(8, 0))
        self.button(panel, "비우기", lambda: self.select(self.against, "")).grid(row=3, column=3, padx=(6, 0))
        ttk.Label(panel, text="비교는 선택 사항입니다. ModKit의 Profile.json 또는 두 번째 .sav를 지정하세요.").grid(
            row=4, column=0, columnspan=4, sticky="w", pady=(2, 10))
        actions = ttk.Frame(panel)
        actions.grid(row=5, column=0, columnspan=4, sticky="ew", pady=(0, 10))
        self.button(actions, "팩 목록 읽기", self.submit).pack(side="left")
        self.export = ttk.Button(actions, text="목록 JSON 내보내기", state="disabled", command=self.save)
        self.export.pack(side="right")
        self.text = ScrolledText(panel, wrap="word", width=84, height=16, state="disabled", padx=8, pady=8)
        self.text.grid(row=6, column=0, columnspan=4, sticky="nsew")
        note = ttk.Label(panel, textvariable=self.status, wraplength=540)
        note.grid(row=7, column=0, columnspan=4, sticky="w", pady=(9, 0))
        root.protocol("WM_DELETE_WINDOW", self.close)

    def button(self, parent, label, action):
        control = ttk.Button(parent, text=label, command=action)
        self.controls.append(control)
        return control

    def pick(self, field):
        filters = [("저장 사본", "*.sav")]
        if field is self.against:
            filters.insert(0, ("ModKit 프로필 또는 저장 사본", "*.json *.sav"))
        path = filedialog.askopenfilename(parent=self.root, filetypes=filters)
        if path:
            self.select(field, path)

    def select(self, field, path):
        if self.work is not None:
            return
        field.set(str(path))
        self.render(None)
        self.status.set("읽을 파일을 확인하고 팩 목록 읽기를 누르세요.")

    def render(self, result):
        self.result = result
        self.export.configure(state="normal" if result else "disabled")
        self.text.configure(state="normal")
        self.text.delete("1.0", "end")
        if result:
            self.text.insert("end", summary(result))
        self.text.configure(state="disabled")

    def submit(self):
        if self.work is not None:
            return
        if not self.slot.get():
            self.status.set("검사용 .sav 사본부터 선택하세요.")
            return
        self.render(None)
        for button in self.controls:
            button.configure(state="disabled")
        self.status.set("저장 헤더, 팩 지문과 섹션 경계를 확인하는 중입니다.")
        self.work = self.pool.submit(inspect, self.slot.get(), self.against.get())
        self.root.after(40, self.poll)

    def poll(self):
        if not self.work.done():
            self.root.after(40, self.poll)
            return
        try:
            self.render(self.work.result())
            self.status.set("목록에는 경로, 저장 시각, 월드의 건물/재고가 들어가지 않습니다.")
        except (ValueError, OSError, OverflowError) as error:
            self.status.set(f"확인 중단 / {error}")
        finally:
            self.work = None
            for button in self.controls:
                button.configure(state="normal")

    def save(self):
        if not self.result or self.work is not None:
            return
        path = filedialog.asksaveasfilename(parent=self.root, defaultextension=".json", initialfile="SlotList.json",
                                           filetypes=[("팩 목록", "*.json")], confirmoverwrite=False)
        if not path:
            return
        try:
            save_new(Path(path), encode(self.result))
            self.status.set(f"새 목록을 저장했습니다. {path}")
        except (ValueError, OSError) as error:
            self.status.set(f"내보내기 중단 / {error}")

    def close(self):
        self.pool.shutdown(wait=False, cancel_futures=True)
        self.root.destroy()


def start():
    root = tk.Tk()
    Window(root)
    root.mainloop()
