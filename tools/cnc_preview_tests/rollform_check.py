# -*- coding: utf-8 -*-
"""Drive the roll forming view outside Revit and screenshot it.

    powershell -STA -ExecutionPolicy Bypass -File run_window_check.ps1 -Driver rollform_check.py
"""
import sys

import clr

clr.AddReference(MODULES)
from IronPython.Modules import ResourceMetaPathImporter

sys.meta_path.append(
    ResourceMetaPathImporter(LOADER, "pyRevitLoader.python_2712pr_lib.zip")
)
sys.path.insert(0, LIB)

clr.AddReference("PresentationFramework")
clr.AddReference("PresentationCore")
clr.AddReference("WindowsBase")

from System import Action
from System.IO import File, FileMode, FileStream, Path
from System.Threading import Thread
from System.Windows.Media import PixelFormats
from System.Windows.Media.Imaging import BitmapFrame, PngBitmapEncoder, RenderTargetBitmap
from System.Windows.Threading import DispatcherPriority

import uniqube_cnc_preview as preview
import uniqube_cnc_rollform as rollform
import uniqube_cnc_rollform_window as rollform_window

FAILURES = 0


def check(label, condition, detail=""):
    global FAILURES
    if condition:
        print("  ok    " + label)
    else:
        FAILURES += 1
        print("  FAIL  " + label + ("  -> " + str(detail) if detail else ""))


program = preview.parse_program(File.ReadAllText(Path.Combine(SAMPLES, "ELB-1_600S162-54(50)_.csv")))
comp = [c for c in program["components"] if c["label"] == "ELB1-E1"][0]

view = rollform_window.RollformWindow(comp, op_color=lambda name: "#FF059669")
win = view.window


def settle():
    win.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, Action(lambda: None))


def pump(milliseconds):
    for _ in range(max(1, milliseconds // 10)):
        Thread.CurrentThread.Join(10)
        settle()


def shot(name):
    settle()
    root = win.Content
    bitmap = RenderTargetBitmap(int(root.ActualWidth), int(root.ActualHeight), 96.0, 96.0,
                                PixelFormats.Pbgra32)
    bitmap.Render(root)
    encoder = PngBitmapEncoder()
    encoder.Frames.Add(BitmapFrame.Create(bitmap))
    path = Path.Combine(OUT, name + ".png")
    stream = FileStream(path, FileMode.Create)
    try:
        encoder.Save(stream)
    finally:
        stream.Close()
    print("  shot  " + path)


win.Show()
settle()
line = view.line
lip = [g for g in line["groups"]
       if any(comp["ops"][i]["name"] == "LIP NOTCH" for i in g["ops"])][0]

view.seek(lip["hit"])
check("the lip notch stroke shows in the status",
      "LIP NOTCH" in view._PhaseText.Text, view._PhaseText.Text)
check("the press is down on it", abs(view._press_move.OffsetZ + view._press_travel) < 1.0,
      view._press_move.OffsetZ)
view._preset("press", animate=False)
view.seek(lip["hit"])
shot("rollform_press")

view._preset("line", animate=False)
view.seek(line["duration"] * 0.55)
check("mid run the member is in the stands", "stand" in view._StandsText.Text,
      view._StandsText.Text)
shot("rollform_line")

view._preset("stands", animate=False)
view.seek(line["duration"] * 0.55)
shot("rollform_stands")

view._preset("section", animate=False)
view.seek(line["duration"] * 0.55)
shot("rollform_section")

view._preset("shear", animate=False)
view.seek(line["cut_at"])
check("the shear is down at the cut", view._shear_move.OffsetZ < -view._shear_travel * 0.9,
      view._shear_move.OffsetZ)
shot("rollform_shear")

notch_s = comp["ops"][lip["ops"][0]]["station"]
view.seek(line["duration"])
view._unpick_presets()
notch_x = line["cut_head"] + rollform.EJECT_MM - notch_s
view._target = (notch_x, 0.0, 20.0)
view._yaw, view._pitch, view._distance = -0.95, 0.7, 520.0
view._apply_camera()
shot("rollform_notch")


def shown_labels():
    return [item["text"].Text for item in view._pool
            if item["tag"].Visibility == rollform_window.Visibility.Visible]


# --- controls ---------------------------------------------------------------
from System.Windows import Point as ScreenPoint

groups = line["groups"]
view.seek((groups[3]["hit"] + groups[4]["hit"]) / 2.0)
view._fit()
pump(700)
check("Fit eases the camera there and stops", view._anim is None)
texts = shown_labels()
check("Fit shows the member with op labels",
      any("LIP NOTCH" in t or "DIMPLE" in t or "SWAGE" in t for t in texts), texts)
check("the next stroke is labelled", any(t.startswith("Next:") for t in texts), texts)
shot("rollform_fit_labels")

width, height = view._View.ActualWidth, view._View.ActualHeight
corner = ScreenPoint(width * 0.8, height * 0.3)
before = view._pick(corner)
view._zoom(0.6, before)
after = view._pick(corner)
drift = max(abs(before[i] - after[i]) for i in range(3))
check("wheel zoom keeps the point under the cursor still", drift < 25.0, drift)

target = view._target
view._drag = ("pan", ScreenPoint(300, 300))
class Move(object):
    def GetPosition(self, element):
        return ScreenPoint(360, 300)
view._on_mouse_move(None, Move())
view._drag = None
check("pan moves the target sideways", abs(view._target[0] - target[0]) +
      abs(view._target[1] - target[1]) > 1.0, (target, view._target))

view._LabelOps.IsChecked = False
view._LabelMachine.IsChecked = False
view._draw_labels()
check("labels switch off", not shown_labels(), shown_labels())
view._LabelOps.IsChecked = True
view._LabelMachine.IsChecked = True

view._preset("line", animate=False)
view.seek(line["duration"])
texts = shown_labels()
check("the line view names the machine",
      "Pre-punch press" in texts and "Post-cut shear" in texts, texts)
check("the cut member shows its length", any(comp["text"]["length"] in t for t in texts), texts)
shot("rollform_line_labels")

class KeyArgs(object):
    Handled = False
    def __init__(self, key):
        self.Key = key
view._on_key(None, KeyArgs(rollform_window.Key.D2))
pump(700)
check("key 2 eases to the top view", abs(view._pitch - rollform_window.VIEWS["top"][1]) < 1e-6,
      view._pitch)
view._on_key(None, KeyArgs(rollform_window.Key.F))
pump(700)
shot("rollform_top_fit")

view.play()
pump(800)
check("playing moves time on", view._t > 0.0, view._t)
check("no faults while playing", not view.errors, view.errors)
view.pause()
win.Close()
settle()

gi12 = preview.parse_program(File.ReadAllText(Path.Combine(
    Path.GetDirectoryName(Path.GetDirectoryName(LIB)), "tools", "cnc_preview_tests", "fixtures",
    "GI12_C92-38-1.5.csv")))["components"]
for label, name in (("GI12-D", "rollform_web_notch"), ("GI12-C", "rollform_web_hole")):
    comp = [c for c in gi12 if c["label"] == label][0]
    view = rollform_window.RollformWindow(comp, op_color=lambda n: "#FF7C3AED")
    win = view.window
    win.Show()
    view.seek(view.line["duration"])
    view._unpick_presets()
    centre = view.line["cut_head"] + rollform.EJECT_MM - comp["length"] / 2.0
    view._target = (centre, 0.0, 20.0)
    view._yaw, view._pitch, view._distance = -0.95, 0.85, 620.0
    view._apply_camera()
    shot(name)
    check(label + ": no faults", not view.errors, view.errors)
    win.Close()
    settle()

# --- Show result and the whole panel ----------------------------------------
ilb = preview.parse_program(File.ReadAllText(Path.Combine(
    Path.GetDirectoryName(Path.GetDirectoryName(LIB)), "tools", "cnc_preview_tests", "fixtures",
    "ILB18_362S162-54(50)_.csv")))["components"]
comp = [c for c in ilb if c["label"] == "ILB18-HB1"][0]
view = rollform_window.RollformWindow(comp, op_color=lambda n: "#FF059669", panel=ilb)
win = view.window
win.Show()
view.play()
pump(300)
view.show_result()
pump(700)
check("Show result jumps to the end and stops",
      view._t == view.line["duration"] and not view._playing, view._t)
check("and the member is cut", "Done" in view._PhaseText.Text, view._PhaseText.Text)
shot("rollform_result")

view.show_panel()
settle()
check("Whole panel shows every member", len(view._panel_moves) == len(ilb),
      (len(view._panel_moves), len(ilb)))
check("the line is hidden", not view._root.Children.Contains(view._line_group))
shot("rollform_panel")
view._ExplodeSlider.Value = 0.7
view._fit_panel(animate=False)
settle()
moved = [m.OffsetX for m in view._panel_moves]
check("the slider pulls the members apart", max(moved) - min(moved) > 500.0, moved)
shot("rollform_panel_apart")
view._preset("press", animate=False)
check("a GO TO button brings the line back",
      view._mode == "line" and view._root.Children.Contains(view._line_group))
check("panel: no faults", not view.errors, view.errors)
win.Close()
settle()

print("")
print("FAILURES: {}".format(FAILURES))
