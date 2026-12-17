# -*- coding: utf-8 -*-
"""Drive the assembly sequence dialog outside Revit and screenshot it.

    powershell -STA -ExecutionPolicy Bypass -File run_window_check.ps1 -Driver assembly_window_check.py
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
from System.Windows import Visibility
from System.Windows.Media import PixelFormats
from System.Windows.Media.Imaging import BitmapFrame, PngBitmapEncoder, RenderTargetBitmap
from System.Windows.Threading import DispatcherPriority

import uniqube_cnc_assembly_window as assembly_window
import uniqube_cnc_preview as preview
import uniqube_cnc_rollform_window as rollform_window

FAILURES = 0
FIXTURES = Path.Combine(Path.GetDirectoryName(OUT), "fixtures")


def check(label, condition, detail=""):
    global FAILURES
    if condition:
        print("  ok    " + label)
    else:
        FAILURES += 1
        print("  FAIL  " + label + ("  -> " + str(detail) if detail else ""))


def program(name):
    return preview.parse_program(File.ReadAllText(Path.Combine(FIXTURES, name)))["components"]


ILB18 = program("ILB18_362S162-54(50)_.csv")
GI12 = program("GI12_C92-38-1.5.csv")
LATER = []


def load(index, done):
    if index == 2:
        LATER.append(lambda: done(GI12, None))      # as if Revit were still reading it
    elif index == 3:
        done(None, "no exportable framing in WP-9")
    else:
        done([ILB18, GI12][index], None)


source = assembly_window.PanelSource(["ILB18", "GI12", "GI12 (late)", "WP-9"], load,
                                     ["92", "", "", ""])
view = assembly_window.AssemblyWindow(source, start=0)
win = view.window
win.Width, win.Height = 1600, 940


def settle(window=None):
    (window or win).Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, Action(lambda: None))


def pump(milliseconds):
    for _ in range(max(1, milliseconds // 10)):
        Thread.CurrentThread.Join(10)
        settle()


def shot(name, window=None):
    window = window or win
    settle(window)
    root = window.Content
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


def visible(element):
    return element.Visibility == Visibility.Visible


win.Show()
settle()
view.fit()
pump(900)

print("first panel")
check("opens on the first step", view.step == 0 and view._StepNoText.Text == "1")
check("the panel is named with its profile", view._PanelNameText.Text == "ILB18"
      and view._ProfileTagText.Text == "92" and visible(view._ProfileTag))
check("the sequence lists every member under its stage",
      len(view._rows) == 18 and view._StepCountText.Text == "18 STEPS")
check("tracks go first", view._MemberText.Text == "ILB18-TBOT1", view._MemberText.Text)
check("no screws on the first member", "first member" in view._FixText.Text)
shot("asmw_01_first_step")

view.go_to(4)
pump(900)
check("step 5 is the right end stud", view._MemberText.Text == "ILB18-E2"
      and view._RoleText.Text == "End stud", view._MemberText.Text)
check("it says which joints to screw", view._FixText.Text.startswith("Screw 1 joint"),
      view._FixText.Text)
check("the instruction has bold parts", view._InstructionText.Inlines.Count >= 3)
check("progress follows the steps", abs(view._StepProgress.Value - 4.0 / 18.0) < 1e-6)
shot("asmw_02_end_stud")

view.go_to(13)
pump(900)
check("step 14 is the top track, capping the frame", view._MemberText.Text == "ILB18-TTOP1"
      and view._RoleText.Text == "Top track", view._MemberText.Text)
check("it screws onto every stud end", view._FixText.Text.startswith("Screw 10 joints"),
      view._FixText.Text)
shot("asmw_02b_top_track")

view.go_to(11)
pump(900)
check("step 12 is the first noggin", view._MemberText.Text == "ILB18-HB1")
check("measured from the bottom of the frame", view._PositionText.Text == "1,200 mm from the bottom edge",
      view._PositionText.Text)
shot("asmw_03_noggin")

view.set_view("top")
pump(400)
shot("asmw_04_top_view")
view.set_view("table")

view._user_step(99)
pump(500)
check("the end shows the panel complete", visible(view._DoneBanner)
      and view._MemberText.Text == "Panel complete")
check("Next is off at the end", not view._NextButton.IsEnabled)
shot("asmw_05_complete")

print("panels")
view.open_panel(view.index + 1)
pump(700)
check("Next panel opens the next one at step 1", view._PanelNameText.Text == "GI12"
      and view.step == 0 and view._PanelCountText.Text == "2 / 4")
check("its profile comes from the sections", view._ProfileTagText.Text == "92")
shot("asmw_06_next_panel")

view.open_panel(view.index + 1)
pump(200)
check("a panel still being read says so", visible(view._LoadingBox)
      and "Reading GI12 (late)" in view._LoadingText.Text)
shot("asmw_07_reading")
LATER.pop()()
pump(400)
check("and shows once it arrives", not visible(view._LoadingBox) and len(view._rows) == 7)

view.open_panel(view.index + 1)
pump(300)
check("a panel without a program says why", visible(view._LoadingBox)
      and "WP-9" in view._LoadingText.Text)
view.open_panel(view.index + 1)
pump(500)
check("Next panel wraps round to the first", view._PanelNameText.Text == "ILB18")
view.open_panel(view.index - 1)
pump(300)
check("Previous panel goes back", view._PanelCountText.Text == "4 / 4")

print("playback")
view.open_panel(0)
pump(500)
view.play()
check("Play shows Pause", "Pause" in str(view._PlayButton.Content))
assembly_window.PLAY_SECONDS = 0.2
view._play_left = 0.2
pump(1200)
check("playing walks the steps", view.step >= 2, view.step)
view.pause()
check("errors none", not view.errors, view.errors)
win.Close()

print("from the roll forming view")
comp = [c for c in ILB18 if c["label"] == "ILB18-S2"][0]
roll = rollform_window.RollformWindow(comp, op_color=lambda name: "#FF059669", panel=ILB18)
roll.window.Show()
settle(roll.window)
check("the roll forming view has Start assembly", roll._AssemblyButton is not None
      and roll._AssemblyButton.IsEnabled)
opened = roll.open_assembly()
settle(opened.window)
pump(300)
check("Start assembly opens the dialog on this panel", opened._PanelNameText.Text == "ILB18"
      and len(opened._rows) == 18 and opened._PanelCountText.Text == "1 / 1")
check("one panel: no previous / next", not opened._NextPanelButton.IsEnabled)
opened.window.Close()
roll.window.Close()

print("\nFAILURES: {}".format(FAILURES))
