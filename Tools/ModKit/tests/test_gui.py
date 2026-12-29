"""Exercise the desktop workflow with temporary files and a hidden Tk window."""
import json
import tempfile
import unittest
from pathlib import Path

from modkit.analysis import inspect
from modkit.gui import Request, Window, run_check, tk

from pack_fixtures import SOUNDING

ROOT = Path(__file__).resolve().parents[3]
IRON = ROOT/"Examples/Mods/ironworks"


class TestDesktop(unittest.TestCase):
    def setUp(self):
        scratch = ROOT/"Library/ModSystemValidation/ToolTemp"
        scratch.mkdir(parents=True,exist_ok=True)
        outputs = tempfile.TemporaryDirectory(dir=scratch)
        self.addCleanup(outputs.cleanup)
        self.output = Path(outputs.name)

    def test_check_diff_and_zip_use_distinct_folders(self):
        first,status,_ = run_check(Request((IRON,), self.output, export=True))
        self.assertEqual(0,status)
        profile = json.loads((first/"Profile.json").read_bytes())
        self.assertEqual(profile,inspect([first/"Runtime.zip"]).profile)
        second,status,_ = run_check(Request((IRON,SOUNDING),self.output,first/"Profile.json",
                                             export=True,pack_id="sounding"))
        self.assertEqual(3,status)
        self.assertNotEqual(first,second)
        self.assertEqual(inspect([SOUNDING]).profile,inspect([second/"Runtime.zip"]).profile)
        self.assertEqual(profile,json.loads((first/"Profile.json").read_bytes()))

    def test_guard_inputs_and_keep_diagnostics_on_failure(self):
        with self.assertRaises(ValueError):
            run_check(Request((),self.output))
        with self.assertRaises(ValueError):
            run_check(Request((self.output,),self.output))
        path = self.output/"problem"
        path.mkdir()
        (path/"manifest.json").write_text("{}",encoding="utf-8")
        folder,status,message = run_check(Request((path,),self.output,export=True))
        self.assertEqual(1,status)
        self.assertIn("SCHEMA_REQUIRED",message)
        self.assertEqual(["Check.json","Report.html"],sorted(f.name for f in folder.iterdir()))

    def test_no_gui_output_beside_an_installed_pack(self):
        mods = self.output/"Mods"
        pack = mods/"ironworks"
        pack.mkdir(parents=True)
        (pack/"manifest.json").write_bytes((IRON/"manifest.json").read_bytes())
        with self.assertRaises(ValueError):
            run_check(Request((pack,),mods,keep_set=True))
        self.assertEqual([pack],list(mods.iterdir()))

    def test_hidden_window_schedules_the_actual_inspection(self):
        try:
            root = tk.Tk()
        except tk.TclError as exc:
            self.skipTest(str(exc))
        root.withdraw()
        view = Window(root)
        try:
            view.add([IRON,IRON,SOUNDING])
            self.assertEqual(2,view.inputs.size())
            view.inputs.selection_set(0)
            view.remove()
            self.assertEqual(1,view.inputs.size())
            view.output.set(str(self.output))
            view.export.set(True)
            view.keep_set.set(True)
            view.submit()
            self.assertIsNotNone(view.task)
            def wait_result():
                if view.task is None:
                    root.quit()
                else:
                    root.after(50,wait_result)
            root.after(50,wait_result)
            root.after(12000,root.quit)
            root.mainloop()
            self.assertIsNone(view.task)
            self.assertEqual("검사 완료",view.state.get())
            self.assertTrue(view.report.is_file())
            self.assertEqual(0,inspect([view.report.parent/"Runtime.zip"]).status())
            combo=view.report.parent/"Snapshot"
            self.assertEqual(0,inspect([], [combo/"Mods"],baseline=combo/"Profile.json").status())
        finally:
            view.worker.shutdown(wait=True)
            root.destroy()
