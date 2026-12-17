# -*- coding: utf-8 -*-
"""Roll forming view: one CNC member run through the line in 3D.

Opened from the Generate CNC window with the member selected there. The
strip, the punching and the forming all come from ``uniqube_cnc_rollform``,
which reads the same parsed CSV rows as the drawing, so what plays here is
the program the rollformer receives.

No Revit or pyRevit imports, which keeps this window testable outside Revit.
"""
from __future__ import print_function

import math

import clr

clr.AddReference("PresentationFramework")
clr.AddReference("PresentationCore")
clr.AddReference("WindowsBase")
clr.AddReference("System.Xaml")

from System import TimeSpan
from System.Diagnostics import Stopwatch
from System.IO import File
from System.IO import Path as IOPath
from System.Windows import CornerRadius, FontWeights, GridLength, Point, Size, Thickness
from System.Windows import VerticalAlignment, Visibility
from System.Windows.Controls import Border, Canvas, Grid, StackPanel, TextBlock, WrapPanel
from System.Windows.Controls import ColumnDefinition, Orientation
from System.Windows.Input import Cursors, Key, Keyboard, ModifierKeys, MouseButton
from System.Windows.Markup import XamlReader
from System.Windows.Media import ColorConverter, FontFamily, SolidColorBrush
from System.Windows.Media import VisualTreeHelper
from System.Windows.Media.Media3D import (
    AmbientLight,
    DiffuseMaterial,
    DirectionalLight,
    GeometryModel3D,
    MaterialGroup,
    MeshGeometry3D,
    Model3DGroup,
    ModelVisual3D,
    PerspectiveCamera,
    Point3D,
    Point3DCollection,
    RayMeshGeometry3DHitTestResult,
    SpecularMaterial,
    TranslateTransform3D,
    Vector3D,
)
from System.Windows.Media import Int32Collection
from System.Windows.Shapes import Ellipse, Line
from System.Windows.Threading import DispatcherPriority, DispatcherTimer

import uniqube_brand as brand
import uniqube_cnc_preview as preview
import uniqube_cnc_rollform as rollform

XAML_NAME = "CncRollformWindow.xaml"
FRAME_MS = 16
SPEEDS = (("Speed025", 0.25), ("Speed05", 0.5), ("Speed1", 1.0), ("Speed2", 2.0))
DEFAULT_SPEED = 0.5
ORBIT_RATE = 0.008
MIN_DISTANCE, MAX_DISTANCE = 120.0, 60000.0
PITCH_MIN, PITCH_MAX = -0.2, 1.52
FIELD_OF_VIEW = 40.0
NEAR = 10.0
CAMERA_MOVE_S = 0.45
WHEEL_STEP = 0.85
BUTTON_ZOOM = 0.75
TURN_STEP = math.pi / 8.0
FOCUS_DISTANCE = 900.0
LEADER_PX = 26.0
# name -> (yaw, pitch) for the view buttons and keys 1-4
VIEWS = {
    "iso": (-1.0, 0.55),
    "top": (-math.pi / 2.0, 1.5),
    "side": (-math.pi / 2.0, 0.05),
    "end": (0.0, 0.15),
}
# Whole panel: from the front of the wall, a little from the left and above.
PANEL_VIEW = (-math.pi / 2.0 - 0.35, 0.22)
# kind -> (background, text, border, leader)
LABEL_STYLES = {
    "current": ("#FFF7902C", "#FFFFFFFF", "#FFF7902C", "#FFF7902C"),
    "next": ("#FFFFF4E2", "#FF9A4D00", "#FFF7902C", "#B3F7902C"),
    "done": ("#F7FFFFFF", "#FF111827", "#FFD1D5DB", "#FF9CA3AF"),
    "length": ("#FF1F2937", "#FFFFFFFF", "#FF1F2937", "#FF1F2937"),
    "machine": ("#E6FFFFFF", "#FF374151", "#FFD1D5DB", "#00000000"),
}
MONO = FontFamily("Consolas")
UI_FONT = FontFamily("Segoe UI")

# material -> (diffuse colour, specular colour or None, specular power)
MATERIALS = {
    rollform.STEEL: ("#FFCDD4DC", "#FFFFFFFF", 60.0),
    "stock": ("#FFA9B1BA", "#FF9AA3AD", 40.0),
    "mark:DIMPLE": ("#FF1D4ED8", "#FF8FB0FF", 30.0),
    "mark:SWAGE": ("#FFD97706", "#FFFFD08A", 30.0),
    "frame": ("#FF52606B", "#FF7A8893", 20.0),
    "bed": ("#FF454D57", None, 0.0),
    "roller": ("#FF9AA3AD", "#FFFFFFFF", 80.0),
    "tool": ("#FFF7902C", "#FFFFD9A8", 40.0),
    "coil": ("#FF8E979F", "#FFD5DBE1", 50.0),
    "table": ("#FF636B75", None, 0.0),
    "strap": ("#FF8FA3B8", "#FFFFFFFF", 40.0),
    "selected": ("#FFF7B267", "#FFFFE2BF", 50.0),
}
STRIP_MATERIALS = (rollform.STEEL, "stock", "mark:DIMPLE", "mark:SWAGE")
LEGEND = (
    ("Steel strip", "#FFCDD4DC"),
    ("Dimple", "#FF1D4ED8"),
    ("Swage", "#FFD97706"),
    ("Press and shear", "#FFF7902C"),
)

TEXT = "#FF111827"
MUTED = "#FF6B7280"
CURRENT_BG = "#FFFFF4E2"
DONE_TEXT = "#FF15803D"
PLAY_TEXT = u"\u25B6  Play"
PAUSE_TEXT = u"\u275A\u275A  Pause"


def _brush(code):
    brush = SolidColorBrush(ColorConverter.ConvertFromString(code))
    brush.Freeze()
    return brush


def _material(name):
    diffuse, specular, power = MATERIALS[name]
    group = MaterialGroup()
    group.Children.Add(DiffuseMaterial(_brush(diffuse)))
    if specular:
        group.Children.Add(SpecularMaterial(_brush(specular), power))
    group.Freeze()
    return group


def _mesh(polygons):
    """A frozen mesh of quads and triangles, each with its own corners so
    every face is lit flat."""
    positions = Point3DCollection()
    indices = Int32Collection()
    count = 0
    for polygon in polygons:
        for p in polygon:
            positions.Add(Point3D(p[0], p[1], p[2]))
        indices.Add(count)
        indices.Add(count + 1)
        indices.Add(count + 2)
        if len(polygon) == 4:
            indices.Add(count)
            indices.Add(count + 2)
            indices.Add(count + 3)
        count += len(polygon)
    mesh = MeshGeometry3D()
    mesh.Positions = positions
    mesh.TriangleIndices = indices
    mesh.Freeze()
    return mesh


def _model(polygons, material, transform=None):
    shade = _material(material)
    model = GeometryModel3D(_mesh(polygons), shade)
    model.BackMaterial = shade
    if transform is not None:
        model.Transform = transform
    return model


class RollformWindow(object):
    """The roll forming view of one member.

    comp       a component of ``uniqube_cnc_preview.parse_program``
    owner      the window that opened this one, or None
    op_color   callable(operation name) -> "#AARRGGBB" for the sequence list
    panel      every component of the member's panel, for the whole-panel view
    assembly   callable() -> (PanelSource, start index) for the assembly
               dialog's panel list; None shows this panel alone
    """

    def __init__(self, comp, owner=None, op_color=None, xaml_path=None, panel=None,
                 assembly=None):
        self.comp = comp
        self.panel = list(panel) if panel else [comp]
        self._assembly_source = assembly
        self.assembly_view = None
        self._op_color = op_color or (lambda name: MUTED)
        self._mode = "line"
        self._panel_scene = None
        self._panel_moves = []
        self.profile = rollform.profile(comp)
        self.plan = rollform.plan(comp, self.profile)
        self.line = rollform.timeline(comp)
        self.errors = []

        self._t = 0.0
        self._speed = DEFAULT_SPEED
        self._playing = False
        self._dirty = True
        self._syncing = False
        self._shown_group = None
        self._shown_punched = None
        self._follow = False
        self._drag = None
        self._anim = None
        self._ready = False
        self._pool = []
        self._machine_labels = rollform.machine_labels(self.profile, comp["length"])
        self._clock = Stopwatch.StartNew()
        self._last = 0.0

        if xaml_path is None:
            xaml_path = IOPath.Combine(IOPath.GetDirectoryName(__file__), "ui", XAML_NAME)
        self.window = XamlReader.Parse(File.ReadAllText(xaml_path))
        if owner is not None:
            try:
                self.window.Owner = owner
            except Exception:
                pass
        find = self.window.FindName
        for name in ("BrandLogo", "TitleText", "SubtitleText", "ViewHost", "View",
                     "PhaseText", "StandsText", "CountText", "MemberText", "ProfileText",
                     "SequenceScroll", "SequenceList", "LegendPanel", "PlayButton",
                     "RestartButton", "TimeSlider", "TimeText", "ViewLine", "ViewPress",
                     "ViewStands", "ViewSection", "ViewShear", "ViewFollow", "Labels",
                     "LabelOps", "LabelMachine", "NavZoomIn", "NavZoomOut", "NavFit",
                     "NavIso", "NavTop", "NavSide", "NavEnd", "NavLeft", "NavRight",
                     "HudBox", "GoPanel", "NavPad", "HintBox", "ResultButton",
                     "PanelButton", "ExplodeBox", "ExplodeSlider", "PanelBackButton",
                     "AssemblyButton", "ProfileTag", "ProfileTagText", "RunProgress",
                     "StrokeCountText", "LeadText", "ModeText", "RoleText", "SectionText",
                     "SteelText", "StripText", "LengthText", "OpsText"):
            setattr(self, "_" + name, find(name))
        self._speed_buttons = [(find(name), value) for name, value in SPEEDS]
        self._presets = {"line": self._ViewLine, "press": self._ViewPress,
                         "stands": self._ViewStands, "section": self._ViewSection,
                         "shear": self._ViewShear}
        try:
            if brand.load_logo(self._BrandLogo, dark=False, header=True):
                self._BrandLogo.Visibility = Visibility.Visible
                self._BrandLogo.Margin = Thickness(0, 0, 0, 4)
        except Exception:
            pass

        self._build_scene()
        self._fill_texts()
        self._fill_sequence()
        self._fill_legend()
        self._TimeSlider.Maximum = self.line["duration"]
        self._set_speed(DEFAULT_SPEED)
        self._preset("line", animate=False)
        self._wire()
        self._ready = True

        self._timer = DispatcherTimer(DispatcherPriority.Render)
        self._timer.Interval = TimeSpan.FromMilliseconds(FRAME_MS)
        self._timer.Tick += self._guard(self._on_tick)
        self._render()

    # ------------------------------------------------------------------ setup
    def _guard(self, handler):
        def guarded(sender, args):
            try:
                handler(sender, args)
            except Exception as ex:
                self.errors.append(u"{}".format(ex))
                try:
                    self._PhaseText.Text = u"Something went wrong: {}".format(ex)
                except Exception:
                    pass
        return guarded

    def _build_scene(self):
        parts = rollform.machine(self.profile, self.comp["length"])
        group = Model3DGroup()
        group.Children.Add(AmbientLight(ColorConverter.ConvertFromString("#FF6E747C")))
        group.Children.Add(DirectionalLight(ColorConverter.ConvertFromString("#FFFFFFFF"),
                                            Vector3D(-0.35, 0.55, -0.75)))
        group.Children.Add(DirectionalLight(ColorConverter.ConvertFromString("#FF707884"),
                                            Vector3D(0.6, -0.4, -0.3)))
        # The lights stay; the line and the whole panel swap under them.
        self._root = group
        group = Model3DGroup()
        self._line_group = group
        self._panel_group = Model3DGroup()
        self._root.Children.Add(group)
        for material, polygons in parts["static"].items():
            if polygons:
                group.Children.Add(_model(polygons, "stock" if material == "stock" else material))
        self._press_move = TranslateTransform3D(0.0, 0.0, 0.0)
        self._shear_move = TranslateTransform3D(0.0, 0.0, 0.0)
        self._press_travel = parts["press_travel"]
        self._shear_travel = parts["shear_travel"]
        group.Children.Add(_model(parts["press"], "tool", self._press_move))
        group.Children.Add(_model(parts["shear"], "tool", self._shear_move))
        self._strip = {}
        for material in STRIP_MATERIALS:
            shade = _material(material)
            model = GeometryModel3D(MeshGeometry3D(), shade)
            model.BackMaterial = shade
            group.Children.Add(model)
            self._strip[material] = model
        visual = ModelVisual3D()
        visual.Content = self._root
        self._View.Children.Add(visual)
        self._camera = PerspectiveCamera()
        self._camera.FieldOfView = FIELD_OF_VIEW
        self._camera.NearPlaneDistance = 10.0
        self._camera.FarPlaneDistance = 200000.0
        self._camera.UpDirection = Vector3D(0.0, 0.0, 1.0)
        self._View.Camera = self._camera

    def _fill_texts(self):
        comp, prof = self.comp, self.profile
        import uniqube_cnc_assembly as assembly
        import uniqube_cnc_assembly_window as assembly_window

        count = len(comp["ops"])
        strokes = len(self.line["groups"])
        role = assembly.classify(comp)[2] or comp["role"] or "Member"
        self._TitleText.Text = comp["label"]
        self._SubtitleText.Text = u"{}  \u00b7  {}  \u00b7  {} mm  \u00b7  {} operation{} in {} press stroke{}".format(
            role, comp["section"], comp["text"]["length"], count, "" if count == 1 else "s",
            strokes, "" if strokes == 1 else "s")
        tag = assembly_window._profile_of([comp])
        if tag:
            self._ProfileTagText.Text = tag
            self._ProfileTag.Background = _brush(assembly_window.PROFILE_COLOURS.get(tag, "#FF4B5563"))
        else:
            self._ProfileTag.Visibility = Visibility.Collapsed
        self._MemberText.Text = comp["label"]
        self._RoleText.Text = role
        self._SectionText.Text = comp["section"]
        self._ProfileText.Text = u"C {} web \u00d7 {} flange \u00d7 {} lip".format(
            preview.fmt_overall(prof["web"]), preview.fmt_overall(prof["flange"]),
            preview.fmt_overall(prof["lip"]))
        self._SteelText.Text = u"{} mm".format(preview.fmt(prof["thickness"]))
        self._StripText.Text = u"{} mm wide".format(preview.fmt_overall(prof["strip"]))
        self._LengthText.Text = u"{} mm".format(comp["text"]["length"])
        self._OpsText.Text = u"{} in {} press stroke{}".format(count, strokes, "" if strokes == 1 else "s")
        self._StrokeCountText.Text = u"{} STROKE{}".format(strokes, "" if strokes == 1 else "S")

    def _fill_sequence(self):
        self._rows = []
        mono = FontFamily("Consolas")
        for number, group in enumerate(self.line["groups"], 1):
            row = Border()
            row.CornerRadius = CornerRadius(5)
            row.Padding = Thickness(8, 6, 8, 6)
            row.Margin = Thickness(0, 0, 0, 1)
            grid = Grid()
            for width in (30.0, 76.0):
                column = ColumnDefinition()
                column.Width = GridLength(width)
                grid.ColumnDefinitions.Add(column)
            grid.ColumnDefinitions.Add(ColumnDefinition())
            index_text = TextBlock()
            index_text.Text = str(number)
            index_text.Foreground = _brush(MUTED)
            index_text.FontFamily = mono
            station = TextBlock()
            station.Text = preview.fmt(group["s"])
            station.FontFamily = mono
            station.Foreground = _brush(TEXT)
            Grid.SetColumn(station, 1)
            names = WrapPanel()
            Grid.SetColumn(names, 2)
            seen = []
            for op_index in group["ops"]:
                name = self.comp["ops"][op_index]["name"]
                if name in seen:
                    continue
                seen.append(name)
                dot = Ellipse()
                dot.Width = dot.Height = 8.0
                dot.Fill = _brush(self._op_color(name))
                dot.Margin = Thickness(0, 0, 5, 0)
                dot.VerticalAlignment = VerticalAlignment.Center
                label = TextBlock()
                label.Text = name
                label.Foreground = _brush(TEXT)
                label.FontSize = 12
                chip = StackPanel()
                chip.Orientation = Orientation.Horizontal
                chip.Margin = Thickness(0, 0, 10, 0)
                chip.Children.Add(dot)
                chip.Children.Add(label)
                names.Children.Add(chip)
            for child in (index_text, station, names):
                grid.Children.Add(child)
            row.Child = grid
            self._SequenceList.Children.Add(row)
            self._rows.append((row, index_text, station))

    def _fill_legend(self):
        for text, colour in LEGEND:
            chip = StackPanel()
            chip.Orientation = Orientation.Horizontal
            chip.Margin = Thickness(0, 0, 12, 4)
            swatch = Border()
            swatch.Width = swatch.Height = 10.0
            swatch.CornerRadius = CornerRadius(2)
            swatch.Background = _brush(colour)
            swatch.Margin = Thickness(0, 0, 5, 0)
            swatch.VerticalAlignment = VerticalAlignment.Center
            label = TextBlock()
            label.Text = text
            label.Foreground = _brush(TEXT)
            label.FontSize = 11.5
            chip.Children.Add(swatch)
            chip.Children.Add(label)
            self._LegendPanel.Children.Add(chip)

    def _wire(self):
        guard = self._guard
        self._PlayButton.Click += guard(lambda s, e: self.toggle())
        self._RestartButton.Click += guard(lambda s, e: self.restart())
        self._ResultButton.Click += guard(lambda s, e: self.show_result())
        self._PanelButton.Click += guard(lambda s, e: self.show_panel())
        self._PanelBackButton.Click += guard(lambda s, e: self.leave_panel())
        self._AssemblyButton.Click += guard(lambda s, e: self.open_assembly())
        self._ExplodeSlider.ValueChanged += guard(lambda s, e: self._explode())
        self._TimeSlider.ValueChanged += guard(self._on_slider)
        for button, value in self._speed_buttons:
            button.Click += guard(lambda s, e, v=value: self._set_speed(v))
        for name, button in self._presets.items():
            button.Click += guard(lambda s, e, n=name: self._preset(n))
        self._ViewFollow.Click += guard(self._on_follow)
        self._NavZoomIn.Click += guard(lambda s, e: self._zoom(BUTTON_ZOOM))
        self._NavZoomOut.Click += guard(lambda s, e: self._zoom(1.0 / BUTTON_ZOOM))
        self._NavFit.Click += guard(lambda s, e: self._fit())
        for name in ("Iso", "Top", "Side", "End"):
            yaw, pitch = VIEWS[name.lower()]
            getattr(self, "_Nav" + name).Click += guard(
                lambda s, e, y=yaw, p=pitch: self._view_angle(y, p))
        self._NavLeft.Click += guard(lambda s, e: self._go(yaw=self._yaw + TURN_STEP))
        self._NavRight.Click += guard(lambda s, e: self._go(yaw=self._yaw - TURN_STEP))
        for toggle in (self._LabelOps, self._LabelMachine):
            toggle.Click += guard(lambda s, e: self._draw_labels())
        self._View.SizeChanged += guard(lambda s, e: self._draw_labels())
        host = self._ViewHost
        host.MouseDown += guard(self._on_mouse_down)
        host.MouseMove += guard(self._on_mouse_move)
        host.MouseUp += guard(self._on_mouse_up)
        host.LostMouseCapture += guard(lambda s, e: setattr(self, "_drag", None))
        host.MouseWheel += guard(self._on_wheel)
        self.window.PreviewKeyDown += guard(self._on_key)
        self.window.Loaded += guard(lambda s, e: self._timer.Start())
        self.window.Closed += guard(self._on_closed)

    # --------------------------------------------------------------- playback
    def show(self):
        self.window.Show()
        self.window.Activate()

    def play(self):
        if self._mode == "panel":
            self.leave_panel()
        if self._t >= self.line["duration"] - 1e-6:
            self._t = 0.0
        self._playing = True
        self._last = self._clock.Elapsed.TotalSeconds
        self._PlayButton.Content = PAUSE_TEXT
        self._dirty = True

    def pause(self):
        self._playing = False
        self._PlayButton.Content = PLAY_TEXT

    def toggle(self):
        if self._playing:
            self.pause()
        else:
            self.play()

    def restart(self):
        self._t = 0.0
        self.play()

    def seek(self, t):
        self._t = max(0.0, min(self.line["duration"], t))
        self._dirty = True
        self._render()

    def show_result(self):
        """Skip the run: the member formed and cut, framed on the table."""
        if self._mode == "panel":
            self.leave_panel()
        self.pause()
        self.seek(self.line["duration"])
        self._set_follow(False)
        self._fit()

    # ------------------------------------------------------------ whole panel
    def show_panel(self):
        """Every member of the panel, formed with its tooling, in place.
        The member opened here is picked out in orange."""
        if self._mode == "panel":
            return
        self.pause()
        if self._panel_scene is None:
            self._build_panel()
        self._mode = "panel"
        self._root.Children.Remove(self._line_group)
        self._root.Children.Add(self._panel_group)
        self._ExplodeBox.Visibility = Visibility.Visible
        self._PanelButton.IsEnabled = False
        self._set_follow(False)
        self._unpick_presets()
        count = len(self.panel)
        self._PhaseText.Text = u"Whole panel - {} member{}".format(count, "" if count == 1 else "s")
        self._StandsText.Text = u"{} picked out in orange".format(self.comp["label"])
        self._CountText.Text = u"All formed and cut"
        self._LeadText.Text = u"Use the slider to pull the members apart"
        self._ModeText.Text = u"WHOLE PANEL"
        self._fit_panel(animate=False)

    def open_assembly(self):
        """The assembly sequence dialog, starting at this member's panel."""
        import uniqube_cnc_assembly_window as assembly_window

        self.pause()
        if self.assembly_view is not None:
            try:
                self.assembly_view.window.Close()
            except Exception:
                pass
        if self._assembly_source is not None:
            source, start = self._assembly_source()
        else:
            name = self.comp["label"].rsplit("-", 1)[0] or self.comp["label"]
            source, start = assembly_window.static_source([(name, self.panel)]), 0
        self.assembly_view = assembly_window.open_assembly(source, start, owner=self.window)
        return self.assembly_view

    def leave_panel(self):
        if self._mode != "panel":
            return
        self._mode = "line"
        self._root.Children.Remove(self._panel_group)
        self._root.Children.Add(self._line_group)
        self._ExplodeBox.Visibility = Visibility.Collapsed
        self._PanelButton.IsEnabled = True
        self._ModeText.Text = u"ON THE LINE"
        self._shown_group = self._shown_punched = None
        self._preset("line", animate=False)
        self._dirty = True
        self._render()

    def _build_panel(self):
        self._panel_scene = rollform.panel_scene(self.panel)
        self._panel_moves = []
        for member in self._panel_scene:
            move = TranslateTransform3D(0.0, 0.0, 0.0)
            mine = member["comp"] is self.comp or member["comp"]["index"] == self.comp["index"]
            for material, quads in member["quads"].items():
                if not quads:
                    continue
                shade = "selected" if mine and material == rollform.STEEL else material
                self._panel_group.Children.Add(_model(quads, shade, move))
            self._panel_moves.append(move)
        self._explode()

    def _explode(self):
        if self._panel_scene is None:
            return
        amount = self._ExplodeSlider.Value
        for member, move in zip(self._panel_scene, self._panel_moves):
            move.OffsetX, move.OffsetY, move.OffsetZ = rollform.explode_offset(member, amount)
        self._draw_labels()

    def _fit_panel(self, animate=True):
        _cx, _cy, width, height = rollform.panel_centre(self.panel)
        spread = 1.0 + rollform.EXPLODE_SPREAD * self._ExplodeSlider.Value
        wide = 2.0 * math.tan(math.radians(FIELD_OF_VIEW / 2.0))
        size = max(width, height * 1.7) * spread
        self._go((0.0, 0.0, 0.0), PANEL_VIEW[0], PANEL_VIEW[1], (size * 1.15 + 400.0) / wide,
                 animate)

    def _set_speed(self, value):
        self._speed = value
        for button, speed in self._speed_buttons:
            button.IsChecked = abs(speed - value) < 1e-9

    def _on_tick(self, sender, args):
        now = self._clock.Elapsed.TotalSeconds
        elapsed, self._last = now - self._last, now
        if self._playing:
            self._t += min(elapsed, 0.1) * self._speed
            if self._t >= self.line["duration"]:
                self._t = self.line["duration"]
                self.pause()
            self._dirty = True
        if self._dirty:
            self._render()
        if self._anim is not None:
            self._step_camera(now)

    def _on_slider(self, sender, args):
        if self._syncing:
            return
        if self._mode == "panel":
            self.leave_panel()
        self._t = self._TimeSlider.Value
        self._dirty = True
        self._render()

    def _render(self):
        self._dirty = False
        state = rollform.state_at(self.line, self._t)
        quads = rollform.frame_quads(self.plan, self.line, state)
        for material, model in self._strip.items():
            model.Geometry = _mesh(quads.get(material, []))
        self._press_move.OffsetZ = -self._press_travel * state["press"]
        self._shear_move.OffsetZ = -self._shear_travel * state["shear"]
        if self._follow:
            target = (self._member_centre(state), 0.0, 30.0)
            if self._anim is not None:
                start, end, began = self._anim
                self._anim = (start, (target,) + end[1:], began)
            else:
                self._target = target
        if self._anim is None:
            self._apply_camera()
        if self._mode == "line":
            self._hud(state)
        self._syncing = True
        try:
            self._TimeSlider.Value = state["t"]
        finally:
            self._syncing = False
        self._TimeText.Text = u"{:5.1f} / {:.1f} s".format(state["t"], self.line["duration"])
        self._RunProgress.Value = state["t"] / max(1e-6, self.line["duration"])

    def _member_centre(self, state):
        return (state["head"] - self.comp["length"] / 2.0
                + rollform.EJECT_MM * state["eject"])

    def _hud(self, state):
        self._PhaseText.Text = rollform.describe(self.comp, self.line, state)
        stands = rollform.stands_holding(self.line, state)
        if state["cut"]:
            where = "Formed and cut - on the run-out table"
        elif stands:
            where = u"In roll stand{} {} of {}".format(
                "" if len(stands) == 1 else "s",
                stands[0] if len(stands) == 1 else u"{}-{}".format(stands[0], stands[-1]),
                rollform.STANDS)
        elif state["head"] < rollform.FORM_START_X:
            where = "Flat strip - not in the stands yet"
        else:
            where = "Through the stands"
        self._StandsText.Text = where
        self._CountText.Text = u"{} of {}".format(state["punched"], len(self.line["groups"]))
        self._LeadText.Text = u"{} mm from the press".format(preview.fmt(state["head"]))
        if state["punched"] != self._shown_punched or state["group"] != self._shown_group:
            self._shown_punched, self._shown_group = state["punched"], state["group"]
            self._mark_rows(state)

    def _mark_rows(self, state):
        current = state["group"] if state["kind"] == "punch" else None
        for number, (row, index_text, station) in enumerate(self._rows):
            if number == current:
                row.Background = _brush(CURRENT_BG)
                index_text.Text = u"\u25B6"
                index_text.Foreground = _brush("#FFD97B0C")
            elif number < state["punched"]:
                row.Background = None
                index_text.Text = u"\u2713"
                index_text.Foreground = _brush(DONE_TEXT)
            else:
                row.Background = None
                index_text.Text = str(number + 1)
                index_text.Foreground = _brush(MUTED)
        if current is not None and current < len(self._rows):
            self._rows[current][0].BringIntoView()

    # ----------------------------------------------------------------- camera
    # The camera orbits ``_target`` at ``_distance``; ``_yaw`` turns it
    # round Z and ``_pitch`` lifts it. Every change goes through _go (a
    # short eased move) or _apply_camera (at once).
    def _basis(self):
        """Camera position, forward, right and up as tuples."""
        cp = math.cos(self._pitch)
        back = (cp * math.cos(self._yaw), cp * math.sin(self._yaw), math.sin(self._pitch))
        position = tuple(self._target[i] + self._distance * back[i] for i in range(3))
        forward = tuple(-b for b in back)
        right = _unit(_cross(forward, (0.0, 0.0, 1.0)))
        up = _cross(right, forward)
        return position, forward, right, up

    def _apply_camera(self):
        position, forward, _right, _up = self._basis()
        self._camera.Position = Point3D(*position)
        self._camera.LookDirection = Vector3D(*[f * self._distance for f in forward])
        self._draw_labels()

    def _go(self, target=None, yaw=None, pitch=None, distance=None, animate=True):
        end = (
            tuple(target) if target is not None else self._target,
            self._yaw if yaw is None else yaw,
            self._pitch if pitch is None else max(PITCH_MIN, min(PITCH_MAX, pitch)),
            self._distance if distance is None
            else max(MIN_DISTANCE, min(MAX_DISTANCE, distance)),
        )
        if not animate:
            self._anim = None
            self._target, self._yaw, self._pitch, self._distance = end
            self._apply_camera()
            return
        start = (self._target, self._yaw, self._pitch, self._distance)
        self._anim = (start, end, self._clock.Elapsed.TotalSeconds)

    def _step_camera(self, now):
        start, end, began = self._anim
        k = min(1.0, (now - began) / CAMERA_MOVE_S)
        e = k * k * (3.0 - 2.0 * k)
        turn = (end[1] - start[1] + math.pi) % (2.0 * math.pi) - math.pi
        self._target = tuple(start[0][i] + (end[0][i] - start[0][i]) * e for i in range(3))
        self._yaw = start[1] + turn * e
        self._pitch = start[2] + (end[2] - start[2]) * e
        # Zoom in proportion, so near and far moves feel the same.
        self._distance = start[3] * (end[3] / start[3]) ** e
        if k >= 1.0:
            self._anim = None
        self._apply_camera()

    def _preset(self, name, animate=True):
        if self._mode == "panel":
            self.leave_panel()
        length = self.comp["length"]
        first, last = rollform.stand_x(1), rollform.stand_x(rollform.STANDS)
        if name == "line":
            x0 = rollform.COIL_X - rollform.COIL_RADIUS
            x1 = rollform.SHEAR_X + rollform.EJECT_MM + max(length, 1500.0)
            # Aimed a little past the middle so the run-out clears the nav pad.
            view = (x0 + (x1 - x0) * 0.56, 0.0, -200.0), -1.3, 0.38, (x1 - x0) * 1.12
        elif name == "press":
            view = (rollform.PRESS_X + 320.0, 0.0, 0.0), -0.55, 0.78, 1500.0
        elif name == "stands":
            view = ((first + last) / 2.0, 0.0, 40.0), -0.7, 0.5, 3300.0
        elif name == "section":
            view = (first + 4.0 * rollform.STAND_PITCH, 0.0, 20.0), math.pi, 0.2, 1100.0
        else:
            view = (rollform.SHEAR_X + 250.0, 0.0, 40.0), -0.9, 0.42, 1500.0
        target, yaw, pitch, distance = view
        self._set_follow(False)
        for key, button in self._presets.items():
            button.IsChecked = key == name
        self._go(target, yaw, pitch, distance, animate)

    def _fit(self):
        """Frame the member where it is now, or the whole panel."""
        if self._mode == "panel":
            self._fit_panel()
            return
        state = rollform.state_at(self.line, self._t)
        length = self.comp["length"]
        shown = min(length, state["head"] - rollform.ENTRY_X)
        centre = state["head"] - shown / 2.0 + rollform.EJECT_MM * state["eject"]
        wide = 2.0 * math.tan(math.radians(FIELD_OF_VIEW / 2.0))
        self._unpick_presets()
        self._go((centre, 0.0, 20.0), distance=(1.25 * shown + 250.0) / wide)

    def _view_angle(self, yaw, pitch):
        self._unpick_presets()
        self._go(yaw=yaw, pitch=pitch)

    def _zoom(self, factor, around=None):
        """Zoom by ``factor``, keeping ``around`` (a scene point) still."""
        if self._follow:
            around = None
        distance = max(MIN_DISTANCE, min(MAX_DISTANCE, self._distance * factor))
        k = 1.0 - distance / self._distance
        target = self._target
        if around is not None:
            target = tuple(target[i] + (around[i] - target[i]) * k for i in range(3))
        self._anim = None
        self._target, self._distance = target, distance
        self._unpick_presets()
        self._apply_camera()

    def _set_follow(self, value):
        self._follow = value
        self._ViewFollow.IsChecked = value

    def _on_follow(self, sender, args):
        wanted = bool(self._ViewFollow.IsChecked)
        if self._mode == "panel":
            self.leave_panel()
        self._set_follow(wanted)
        if self._follow:
            self._unpick_presets()
            self._go(distance=min(self._distance, max(1600.0, self.comp["length"] * 0.9)))
            self._dirty = True

    def _unpick_presets(self):
        for button in self._presets.values():
            button.IsChecked = False

    # -------------------------------------------------------------- picking
    def _scale(self):
        width = max(1.0, self._View.ActualWidth)
        return width, max(1.0, self._View.ActualHeight), \
            (width / 2.0) / math.tan(math.radians(FIELD_OF_VIEW / 2.0))

    def _project(self, point, basis):
        """Screen position of a scene point, or None behind the camera."""
        position, forward, right, up = basis
        width, height, scale = self._scale()
        d = tuple(point[i] - position[i] for i in range(3))
        depth = _dot(d, forward)
        if depth < NEAR:
            return None
        return (width / 2.0 + _dot(d, right) / depth * scale,
                height / 2.0 - _dot(d, up) / depth * scale)

    def _pick(self, screen):
        """The scene point under a screen position: what the mouse is on,
        else the floor plane through the strip, else the target."""
        try:
            hit = VisualTreeHelper.HitTest(self._View, screen)
        except Exception:
            hit = None
        if isinstance(hit, RayMeshGeometry3DHitTestResult):
            p = hit.PointHit
            return (p.X, p.Y, p.Z)
        position, forward, right, up = self._basis()
        width, height, scale = self._scale()
        a = (screen.X - width / 2.0) / scale
        b = -(screen.Y - height / 2.0) / scale
        ray = tuple(forward[i] + right[i] * a + up[i] * b for i in range(3))
        if abs(ray[2]) > 1e-6:
            k = -position[2] / ray[2]
            if 0.0 < k < 20.0 * self._distance:
                return tuple(position[i] + ray[i] * k for i in range(3))
        return self._target

    # ---------------------------------------------------------------- mouse
    def _on_mouse_down(self, sender, args):
        if args.ChangedButton not in (MouseButton.Left, MouseButton.Right, MouseButton.Middle):
            return
        here = args.GetPosition(self._View)
        if args.ChangedButton == MouseButton.Left and args.ClickCount == 2:
            point = self._pick(here)
            self._set_follow(False)
            self._unpick_presets()
            self._go(point, distance=min(self._distance, FOCUS_DISTANCE))
            args.Handled = True
            return
        pan = (args.ChangedButton != MouseButton.Left
               or Keyboard.Modifiers & ModifierKeys.Shift == ModifierKeys.Shift)
        self._drag = ("pan" if pan else "orbit", here)
        self._anim = None
        self._ViewHost.CaptureMouse()
        self._ViewHost.Cursor = Cursors.SizeAll if pan else Cursors.Hand
        args.Handled = True

    def _on_mouse_move(self, sender, args):
        if self._drag is None:
            return
        mode, start = self._drag
        here = args.GetPosition(self._View)
        dx, dy = here.X - start.X, here.Y - start.Y
        self._drag = (mode, here)
        if mode == "orbit":
            self._yaw -= dx * ORBIT_RATE
            self._pitch = max(PITCH_MIN, min(PITCH_MAX, self._pitch + dy * ORBIT_RATE))
        else:
            _position, _forward, right, up = self._basis()
            width, _height, scale = self._scale()
            pixel = self._distance / scale
            self._target = tuple(self._target[i] - right[i] * dx * pixel + up[i] * dy * pixel
                                 for i in range(3))
            self._set_follow(False)
        self._unpick_presets()
        self._apply_camera()

    def _on_mouse_up(self, sender, args):
        if self._drag is not None:
            self._drag = None
            self._ViewHost.ReleaseMouseCapture()
            self._ViewHost.Cursor = Cursors.Arrow

    def _on_wheel(self, sender, args):
        factor = WHEEL_STEP ** (args.Delta / 120.0)
        self._zoom(factor, self._pick(args.GetPosition(self._View)))
        args.Handled = True

    def _on_key(self, sender, args):
        key = args.Key
        handled = True
        if key == Key.Space:
            self.toggle()
        elif key == Key.Escape:
            self.window.Close()
        elif key in (Key.OemPlus, Key.Add):
            self._zoom(BUTTON_ZOOM)
        elif key in (Key.OemMinus, Key.Subtract):
            self._zoom(1.0 / BUTTON_ZOOM)
        elif key == Key.F:
            self._fit()
        elif key == Key.R:
            self.show_result()
        elif key == Key.P:
            if self._mode == "panel":
                self.leave_panel()
            else:
                self.show_panel()
        elif key == Key.A:
            self.open_assembly()
        elif key == Key.Home:
            self._preset("line")
        elif key == Key.Left:
            self._go(yaw=self._yaw + TURN_STEP)
        elif key == Key.Right:
            self._go(yaw=self._yaw - TURN_STEP)
        elif key == Key.Up:
            self._go(pitch=self._pitch + TURN_STEP / 2.0)
        elif key == Key.Down:
            self._go(pitch=self._pitch - TURN_STEP / 2.0)
        elif key in (Key.D1, Key.NumPad1):
            self._view_angle(*VIEWS["iso"])
        elif key in (Key.D2, Key.NumPad2):
            self._view_angle(*VIEWS["top"])
        elif key in (Key.D3, Key.NumPad3):
            self._view_angle(*VIEWS["side"])
        elif key in (Key.D4, Key.NumPad4):
            self._view_angle(*VIEWS["end"])
        elif key == Key.M:
            self._ViewFollow.IsChecked = not self._follow
            self._on_follow(None, None)
        elif key == Key.O:
            self._LabelOps.IsChecked = not self._LabelOps.IsChecked
            self._draw_labels()
        elif key == Key.L:
            self._LabelMachine.IsChecked = not self._LabelMachine.IsChecked
            self._draw_labels()
        else:
            handled = False
        if handled:
            args.Handled = True

    # --------------------------------------------------------------- labels
    def _label(self):
        """A label from the pool: a leader line and a tag."""
        line = Line()
        line.StrokeThickness = 1.0
        tag = Border()
        tag.CornerRadius = CornerRadius(4)
        tag.Padding = Thickness(7, 3, 7, 3)
        row = StackPanel()
        row.Orientation = Orientation.Horizontal
        dot = Ellipse()
        dot.Width = dot.Height = 7.0
        dot.Margin = Thickness(0, 0, 5, 0)
        dot.VerticalAlignment = VerticalAlignment.Center
        text = TextBlock()
        text.FontSize = 11.5
        row.Children.Add(dot)
        row.Children.Add(text)
        tag.Child = row
        self._Labels.Children.Add(line)
        self._Labels.Children.Add(tag)
        item = {"line": line, "tag": tag, "dot": dot, "text": text, "key": None, "size": None}
        self._pool.append(item)
        return item

    def _dress(self, item, text, kind, op):
        key = (text, kind, op)
        if item["key"] == key:
            return
        style = LABEL_STYLES[kind]
        item["tag"].Background = _brush(style[0])
        item["tag"].BorderBrush = _brush(style[2])
        item["tag"].BorderThickness = Thickness(1 if style[2] != style[0] else 0)
        item["text"].Text = text
        item["text"].Foreground = _brush(style[1])
        item["text"].FontWeight = FontWeights.SemiBold if kind in ("current", "length") \
            else FontWeights.Normal
        item["text"].FontFamily = MONO if kind != "machine" else UI_FONT
        if op:
            item["dot"].Fill = _brush(self._op_color(op))
            item["dot"].Visibility = Visibility.Visible
        else:
            item["dot"].Visibility = Visibility.Collapsed
        item["line"].Stroke = _brush(style[3])
        # A collapsed element measures as zero.
        item["tag"].Visibility = Visibility.Hidden
        item["tag"].Measure(Size(1e6, 1e6))
        item["size"] = (item["tag"].DesiredSize.Width, item["tag"].DesiredSize.Height)
        item["key"] = key

    def _draw_labels(self):
        if not self._ready:
            return
        wanted = []
        if self._mode == "panel":
            if self._LabelOps.IsChecked or self._LabelMachine.IsChecked:
                wanted = self._panel_labels()
        elif self._LabelOps.IsChecked:
            state = rollform.state_at(self.line, self._t)
            for label in rollform.operation_labels(self.comp, self.plan, self.line, state):
                wanted.append((label["text"], label["kind"], label["op"], label["point"]))
        if self._mode == "line" and self._LabelMachine.IsChecked:
            for text, point in self._machine_labels:
                wanted.append((text, "machine", None, point))
        basis = self._basis()
        width, height, _scale = self._scale()
        panels = [self._box(panel) for panel in (self._NavPad, self._ExplodeBox)]
        placed = []
        used = 0
        for text, kind, op, point in wanted:
            screen = self._project(point, basis)
            if screen is None or not (0.0 < screen[0] < width and 0.0 < screen[1] < height):
                continue
            item = self._pool[used] if used < len(self._pool) else self._label()
            self._dress(item, text, kind, op)
            w, h = item["size"]
            lift = 0.0 if kind == "machine" else LEADER_PX
            left, top = screen[0] - w / 2.0, screen[1] - lift - h
            left = max(2.0, min(width - w - 2.0, left))
            box = (left - 3.0, top - 3.0, left + w + 3.0, top + h + 3.0)
            for panel in panels:
                if _overlap(box, panel) and screen[0] < panel[2]:
                    left = panel[0] - w - 6.0
                    box = (left - 3.0, top - 3.0, left + w + 3.0, top + h + 3.0)
            if top < 0.0 or left < 0.0 or any(_overlap(box, b) for b in panels):
                continue
            # The stroke under the press and the next one always show.
            if kind not in ("current", "next") and any(_overlap(box, b) for b in placed):
                continue
            placed.append(box)
            Canvas.SetLeft(item["tag"], left)
            Canvas.SetTop(item["tag"], top)
            item["tag"].Visibility = Visibility.Visible
            line = item["line"]
            if lift:
                line.X1, line.Y1 = screen[0], screen[1]
                line.X2, line.Y2 = max(left + 4.0, min(left + w - 4.0, screen[0])), top + h
                line.Visibility = Visibility.Visible
            else:
                line.Visibility = Visibility.Collapsed
            used += 1
        for item in self._pool[used:]:
            item["tag"].Visibility = Visibility.Collapsed
            item["line"].Visibility = Visibility.Collapsed

    def _panel_labels(self):
        """Each member's mark at its middle, this member's first."""
        out = []
        amount = self._ExplodeSlider.Value
        for member in self._panel_scene or []:
            comp = member["comp"]
            dx, dy, dz = rollform.explode_offset(member, amount)
            x, y, z = member["middle"]
            mine = comp is self.comp or comp["index"] == self.comp["index"]
            label = (comp["label"], "current" if mine else "machine", None,
                     (x + dx, y + dy, z + dz))
            if mine:
                out.insert(0, label)
            else:
                out.append(label)
        return out

    def _box(self, element):
        """Screen box of an overlay panel over the view."""
        if element.ActualWidth <= 0.0:
            return (0.0, 0.0, 0.0, 0.0)
        corner = element.TranslatePoint(Point(0.0, 0.0), self._View)
        return (corner.X, corner.Y, corner.X + element.ActualWidth,
                corner.Y + element.ActualHeight)

    def _on_closed(self, sender, args):
        self._timer.Stop()
        self._playing = False


def _overlap(a, b):
    return a[0] < b[2] and b[0] < a[2] and a[1] < b[3] and b[1] < a[3]


def _dot(a, b):
    return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]


def _cross(a, b):
    return (a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0])


def _unit(v):
    length = math.sqrt(_dot(v, v)) or 1.0
    return (v[0] / length, v[1] / length, v[2] / length)


def open_member(comp, owner=None, op_color=None, panel=None, assembly=None):
    """Open the roll forming view of ``comp`` and start it playing.
    ``panel`` is every component of its panel, for the whole-panel view;
    ``assembly`` gives the panel list of the assembly dialog."""
    view = RollformWindow(comp, owner=owner, op_color=op_color, panel=panel, assembly=assembly)
    view.show()
    view.play()
    return view
