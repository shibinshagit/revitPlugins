# -*- coding: utf-8 -*-
"""Assembly sequence dialog: a panel put together member by member.

Opened from the roll forming view. The frame lies on the assembly table;
each step drops the next member into place, says where it goes and which
joints to screw. Previous / next panel walk through the panels listed in
the Generate CNC window. The order comes from ``uniqube_cnc_assembly``, the
same one the shop-floor display shows.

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
from System.Windows import CornerRadius, FontWeights, HorizontalAlignment, Thickness
from System.Windows import VerticalAlignment, Visibility
from System.Windows.Controls import Border, Canvas, ColumnDefinition, Grid, StackPanel, TextBlock
from System.Windows.Documents import Bold, Run
from System.Windows.Input import Cursors, Key, Keyboard, ModifierKeys, MouseButton
from System.Windows.Markup import XamlReader
from System.Windows.Media import ColorConverter, SolidColorBrush
from System.Windows.Media.Media3D import (
    AmbientLight,
    DiffuseMaterial,
    DirectionalLight,
    GeometryModel3D,
    MaterialGroup,
    Model3DGroup,
    ModelVisual3D,
    PerspectiveCamera,
    Point3D,
    SpecularMaterial,
    TranslateTransform3D,
    Vector3D,
)
from System.Windows.Threading import DispatcherPriority, DispatcherTimer

import uniqube_brand as brand
import uniqube_cnc_assembly as assembly
import uniqube_cnc_preview as preview
import uniqube_cnc_rollform as rollform
from uniqube_cnc_rollform_window import _mesh

XAML_NAME = "CncAssemblyWindow.xaml"
FRAME_MS = 16
PLAY_SECONDS = 2.8
DROP_SECONDS = 0.6
DROP_HEIGHT = 650.0
FIELD_OF_VIEW = 38.0
NEAR = 10.0
ORBIT_RATE = 0.008
WHEEL_STEP = 0.85
PITCH_MIN, PITCH_MAX = 0.15, 1.54
TABLE_MARGIN = 220.0
# name -> (yaw, pitch): the operator stands at the bottom edge of the panel.
VIEWS = {"table": (-math.pi / 2.0 - 0.12, 0.92), "top": (-math.pi / 2.0, 1.54)}

MATERIALS = {
    "placed": ("#FF9EAAB8", "#FFFFFFFF", 50.0),
    "strap": ("#FF7F93A8", "#FFFFFFFF", 40.0),
    "current": ("#FFF7902C", "#FFFFD9A8", 40.0),
    "ghost": ("#22708096", None, 0.0),
    "table": ("#FFE2E6EB", None, 0.0),
    "table-edge": ("#FFC9CFD7", None, 0.0),
    "jig": ("#FFEAB308", "#FFFFF1B8", 30.0),
    "fix": ("#FF16A34A", "#FFBBF7D0", 30.0),
    "mark:DIMPLE": ("#FF1D4ED8", "#FF8FB0FF", 30.0),
    "mark:SWAGE": ("#FFD97706", "#FFFFD08A", 30.0),
    "stock": ("#FFA9B1BA", "#FF9AA3AD", 40.0),
}

TEXT = "#FF111827"
MUTED = "#FF6B7280"
SOFT = "#FFEEF0F3"
ACCENT = "#FFF7902C"
ACCENT_SOFT = "#FFFFF4E2"
GOOD = "#FF15803D"
GOOD_SOFT = "#FFECFDF3"
PROFILE_COLOURS = {"92": "#FF2563EB", "152": "#FFEA7A12", "64": "#FF7C3AED"}
BADGE = {
    "done": ("#FFECFDF3", "#FF16A34A", "#FF15803D"),
    "next": ("#E6FFFFFF", "#FFD1D5DB", "#FF9CA3AF"),
    "current": (ACCENT, "#FFFFFFFF", "#FFFFFFFF"),
}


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


def _model(polygons, material, transform=None):
    shade = _material(material)
    model = GeometryModel3D(_mesh(polygons), shade)
    model.BackMaterial = shade
    if transform is not None:
        model.Transform = transform
    return model


def _dot(a, b):
    return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]


def _cross(a, b):
    return (a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0])


def _unit(v):
    length = math.sqrt(_dot(v, v)) or 1.0
    return (v[0] / length, v[1] / length, v[2] / length)


def _mm(value):
    return u"{:,} mm".format(int(round(value)))


class PanelSource(object):
    """The panels the dialog walks through.

    names     [display name]
    load      callable(index, done) that calls done(components, error) once
              the panel's program is known - at once, or later
    profiles  [profile tag or ""] (optional)
    """

    def __init__(self, names, load, profiles=None):
        self.names = list(names)
        self._load = load
        self.profiles = list(profiles) if profiles else [""] * len(self.names)

    def count(self):
        return len(self.names)

    def load(self, index, done):
        self._load(index, done)


def static_source(panels):
    """A source over panels already read: [(name, components, profile)]."""
    names = [p[0] for p in panels]
    profiles = [p[2] if len(p) > 2 else "" for p in panels]

    def load(index, done):
        done(panels[index][1], None)

    return PanelSource(names, load, profiles)


class AssemblyWindow(object):
    """The assembly sequence of one panel at a time."""

    def __init__(self, source, start=0, owner=None, xaml_path=None):
        self.source = source
        self.errors = []
        self.index = None
        self.panel = None            # {"components", "sequence", "scene", ...}
        self.step = 0
        self._token = 0
        self._playing = False
        self._play_left = 0.0
        self._drop = None
        self._drag = None
        self._auto_fit = True        # keep the panel framed until the user moves the camera
        self._rows = []
        self._badges = []
        self._clock = Stopwatch.StartNew()
        self._last = 0.0
        self._yaw, self._pitch = VIEWS["table"]
        self._distance = 6000.0
        self._target = (0.0, 0.0, 0.0)

        if xaml_path is None:
            xaml_path = IOPath.Combine(IOPath.GetDirectoryName(__file__), "ui", XAML_NAME)
        self.window = XamlReader.Parse(File.ReadAllText(xaml_path))
        if owner is not None:
            try:
                self.window.Owner = owner
            except Exception:
                pass
        find = self.window.FindName
        for name in ("BrandLogo", "PanelNameText", "ProfileTag", "ProfileTagText", "PanelMetaText",
                     "PrevPanelButton", "NextPanelButton", "PanelCountText", "StepProgress",
                     "StepCountText", "SequenceScroll", "SequenceList", "ViewTable", "ViewTop",
                     "NumbersToggle", "FitButton", "ViewHost", "View", "Labels", "DoneBanner",
                     "LoadingBox", "LoadingText", "StageText", "StepNoText", "StepOfText",
                     "MemberText", "RoleChip", "RoleText", "LengthText", "SectionText",
                     "PositionText", "OpenText", "SitsOnText", "InstructionText", "FixBox",
                     "FixText", "RestartButton", "BackButton", "PlayButton", "NextButton",
                     "FinishedButton"):
            setattr(self, "_" + name, find(name))
        try:
            if brand.load_logo(self._BrandLogo, dark=False, header=True):
                self._BrandLogo.Visibility = Visibility.Visible
                self._BrandLogo.Margin = Thickness(0, 0, 0, 4)
        except Exception:
            pass

        self._build_viewport()
        self._wire()
        self._timer = DispatcherTimer(DispatcherPriority.Render)
        self._timer.Interval = TimeSpan.FromMilliseconds(FRAME_MS)
        self._timer.Tick += self._guard(self._on_tick)
        self.open_panel(start)

    # ------------------------------------------------------------------ setup
    def _guard(self, handler):
        def guarded(sender, args):
            try:
                handler(sender, args)
            except Exception as ex:
                self.errors.append(u"{}".format(ex))
                try:
                    self._LoadingText.Text = u"Something went wrong: {}".format(ex)
                    self._LoadingBox.Visibility = Visibility.Visible
                except Exception:
                    pass
        return guarded

    def _build_viewport(self):
        root = Model3DGroup()
        root.Children.Add(AmbientLight(ColorConverter.ConvertFromString("#FF7A8088")))
        root.Children.Add(DirectionalLight(ColorConverter.ConvertFromString("#FFFFFFFF"),
                                           Vector3D(-0.3, 0.45, -0.85)))
        root.Children.Add(DirectionalLight(ColorConverter.ConvertFromString("#FF6E7680"),
                                           Vector3D(0.5, -0.3, -0.4)))
        self._root = root
        self._scene = Model3DGroup()
        root.Children.Add(self._scene)
        visual = ModelVisual3D()
        visual.Content = root
        self._View.Children.Add(visual)
        self._camera = PerspectiveCamera()
        self._camera.FieldOfView = FIELD_OF_VIEW
        self._camera.NearPlaneDistance = NEAR
        self._camera.FarPlaneDistance = 300000.0
        self._camera.UpDirection = Vector3D(0.0, 0.0, 1.0)
        self._View.Camera = self._camera

    def _wire(self):
        guard = self._guard
        self._PrevPanelButton.Click += guard(lambda s, e: self.open_panel(self.index - 1))
        self._NextPanelButton.Click += guard(lambda s, e: self.open_panel(self.index + 1))
        self._RestartButton.Click += guard(lambda s, e: self._user_step(0))
        self._BackButton.Click += guard(lambda s, e: self._user_step(self.step - 1))
        self._NextButton.Click += guard(lambda s, e: self._user_step(self.step + 1))
        self._FinishedButton.Click += guard(lambda s, e: self._user_step(self._count()))
        self._PlayButton.Click += guard(lambda s, e: self.toggle())
        self._ViewTable.Click += guard(lambda s, e: self.set_view("table"))
        self._ViewTop.Click += guard(lambda s, e: self.set_view("top"))
        self._FitButton.Click += guard(lambda s, e: self.fit())
        self._NumbersToggle.Click += guard(lambda s, e: self._draw_labels())
        self._View.SizeChanged += guard(self._on_resized)
        host = self._ViewHost
        host.MouseDown += guard(self._on_mouse_down)
        host.MouseMove += guard(self._on_mouse_move)
        host.MouseUp += guard(self._on_mouse_up)
        host.LostMouseCapture += guard(lambda s, e: setattr(self, "_drag", None))
        host.MouseWheel += guard(self._on_wheel)
        self.window.PreviewKeyDown += guard(self._on_key)
        self.window.Loaded += guard(lambda s, e: self._timer.Start())
        self.window.Closed += guard(self._on_closed)

    def show(self):
        self.window.Show()
        self.window.Activate()

    def _on_resized(self, sender, args):
        if self._auto_fit:
            self.fit()
        else:
            self._draw_labels()

    # ----------------------------------------------------------------- panels
    def open_panel(self, index):
        count = self.source.count()
        if count == 0:
            return
        index %= count
        self.pause()
        self.index = index
        self._token += 1
        token = self._token
        name = self.source.names[index]
        self._PanelNameText.Text = name
        self._PanelCountText.Text = u"{} / {}".format(index + 1, count)
        self._PrevPanelButton.IsEnabled = self._NextPanelButton.IsEnabled = count > 1
        self._set_profile(self.source.profiles[index] if index < len(self.source.profiles) else "")
        self._PanelMetaText.Text = u"Reading from the model..."
        self._LoadingText.Text = u"Reading {} from the model...".format(name)
        self._LoadingBox.Visibility = Visibility.Visible
        self._loading = True

        def done(components, error):
            if token != self._token:
                return
            try:
                self._panel_ready(name, components, error)
            except Exception as ex:
                self.errors.append(u"{}".format(ex))
                self._LoadingText.Text = u"{} could not be shown: {}".format(name, ex)
                self._LoadingBox.Visibility = Visibility.Visible

        self.source.load(index, done)

    def _panel_ready(self, name, components, error):
        self._loading = False
        if error or not components:
            self.panel = None
            self._scene.Children.Clear()
            self._clear_labels()
            self._SequenceList.Children.Clear()
            self._LoadingText.Text = u"{} has no program to assemble.\n{}".format(
                name, error or "")
            self._LoadingBox.Visibility = Visibility.Visible
            self._PanelMetaText.Text = u"No program"
            return
        seq = assembly.sequence(components)
        steps = seq["steps"]
        box = seq["bounds"]
        cx, cy, _w, _h = rollform.panel_centre(components)
        wall = rollform._wall(components)
        self.panel = {
            "name": name, "components": components, "sequence": seq, "steps": steps,
            "bounds": box, "centre": (cx, cy), "wall": wall, "models": {},
        }
        self._prepare_scene()
        job = ""
        sections = []
        for comp in components:
            if comp["section"] not in sections:
                sections.append(comp["section"])
        self._PanelMetaText.Text = u"   ·   ".join(part for part in (
            u"{} members".format(len(steps)),
            u"{} x {}".format(_mm(box[2] - box[0]), _mm(box[3] - box[1])),
            u", ".join(sections), job) if part)
        if not self._source_profile():
            self._set_profile(_profile_of(components))
        self._fill_sequence()
        self._LoadingBox.Visibility = Visibility.Collapsed
        self.step = 0
        self.fit(animate=False)
        self._show_step(drop=True)

    def _source_profile(self):
        profiles = self.source.profiles
        return profiles[self.index] if self.index < len(profiles) else ""

    def _set_profile(self, tag):
        if tag:
            self._ProfileTagText.Text = tag
            self._ProfileTag.Background = _brush(PROFILE_COLOURS.get(tag, "#FF4B5563"))
            self._ProfileTag.Visibility = Visibility.Visible
        else:
            self._ProfileTag.Visibility = Visibility.Collapsed

    # ------------------------------------------------------------------ scene
    def _table_point(self, p, flip=False):
        """Scene point of ``rollform.panel_scene`` to the table: the panel
        lies flat, the wall's thickness standing up."""
        z = -p[1]
        return (p[0], p[2], -z if flip else z)

    def _prepare_scene(self):
        panel = self.panel
        scene = rollform.panel_scene(panel["components"])
        by_index = dict((m["comp"]["index"], m) for m in scene)
        cx, cy = panel["centre"]
        wall = panel["wall"]
        members = {}
        for step in panel["steps"]:
            member = by_index.get(step["index"])
            if member is None:
                continue
            flip = step["face"] == 1
            quads = {}
            for material, polygons in member["quads"].items():
                if polygons:
                    quads[material] = [tuple(self._table_point(p, flip) for p in quad)
                                       for quad in polygons]
            members[step["index"]] = quads
        panel["quads"] = members

        # The table and the jig stops along the datum edges.
        x0, y0, x1, y1 = panel["bounds"]
        x0, x1, y0, y1 = x0 - cx, x1 - cx, y0 - cy, y1 - cy
        under = -wall / 2.0 - 1.0
        self._static = Model3DGroup()
        self._static.Children.Add(_model(rollform.box(
            x0 - TABLE_MARGIN, x1 + TABLE_MARGIN, y0 - TABLE_MARGIN, y1 + TABLE_MARGIN,
            under - 60.0, under), "table"))
        stops = []
        step_x = max(500.0, (x1 - x0) / 4.0)
        x = x0 + 150.0
        while x < x1 - 100.0:
            stops.extend(rollform.box(x, x + 120.0, y0 - 40.0, y0 - 4.0, under, under + 60.0))
            x += step_x
        step_y = max(500.0, (y1 - y0) / 5.0)
        y = y0 + 150.0
        while y < y1 - 100.0:
            stops.extend(rollform.box(x0 - 40.0, x0 - 4.0, y, y + 120.0, under, under + 60.0))
            y += step_y
        if stops:
            self._static.Children.Add(_model(stops, "jig"))

    def _member_model(self, index, state):
        """Cached model of a member as placed, being placed or still to come."""
        key = (index, state)
        models = self.panel["models"]
        if key in models:
            return models[key]
        quads = self.panel["quads"].get(index, {})
        group = Model3DGroup()
        if state == "ghost":
            plain = [q for material, polys in quads.items()
                     if not material.startswith("mark:") for q in polys]
            if plain:
                group.Children.Add(_model(plain, "ghost"))
        else:
            # Tooling marks only on the member being placed: on the rest an
            # orange swage would read as "place now".
            by_shade = {}
            for material, polys in quads.items():
                if state == "current":
                    shade = material if material.startswith("mark:") else "current"
                elif material == "strap":
                    shade = "strap"
                else:
                    shade = "placed"
                by_shade.setdefault(shade, []).extend(polys)
            for shade, polys in by_shade.items():
                group.Children.Add(_model(polys, shade))
        if state == "current":
            move = TranslateTransform3D(0.0, 0.0, 0.0)
            group.Transform = move
        models[key] = group
        return group

    def _rebuild(self):
        panel = self.panel
        children = self._scene.Children
        children.Clear()
        children.Add(self._static)
        steps = panel["steps"]
        ghosts = []
        for number, step in enumerate(steps):
            if number < self.step:
                children.Add(self._member_model(step["index"], "placed"))
            elif number == self.step:
                children.Add(self._member_model(step["index"], "current"))
            else:
                ghosts.append(self._member_model(step["index"], "ghost"))
        if self.step < len(steps):
            fixes = self._fix_boxes(steps[self.step])
            if fixes is not None:
                children.Add(fixes)
        # Transparent members last, so the solid frame shows through them.
        for model in ghosts:
            children.Add(model)

    def _fix_boxes(self, step):
        if not step["fixes"]:
            return None
        cx, cy = self.panel["centre"]
        top = self.panel["wall"] / 2.0 + 1.5
        quads = []
        for x, y in step["fixes"]:
            px, py = x - cx, y - cy
            quads.extend(rollform.box(px - 9.0, px + 9.0, py - 9.0, py + 9.0, top, top + 8.0))
        return _model(quads, "fix")

    # ------------------------------------------------------------------ steps
    def _count(self):
        return len(self.panel["steps"]) if self.panel else 0

    def _user_step(self, number):
        self.pause()
        self.go_to(number)

    def go_to(self, number):
        if not self.panel:
            return
        number = max(0, min(self._count(), number))
        if number == self.step:
            return
        self.step = number
        self._show_step(drop=True)

    def _show_step(self, drop):
        panel = self.panel
        steps = panel["steps"]
        count = len(steps)
        done = self.step >= count
        self._rebuild()
        if not done and drop:
            self._drop = (self._member_model(steps[self.step]["index"], "current").Transform,
                          self._clock.Elapsed.TotalSeconds)
            self._drop[0].OffsetZ = DROP_HEIGHT
        else:
            self._drop = None
        self._StepProgress.Value = float(min(self.step, count)) / count if count else 0.0
        self._DoneBanner.Visibility = Visibility.Visible if done else Visibility.Collapsed
        self._BackButton.IsEnabled = self._RestartButton.IsEnabled = self.step > 0
        self._NextButton.IsEnabled = self._FinishedButton.IsEnabled = not done
        self._StepOfText.Text = u"OF {}".format(count)
        if done:
            self._fill_done()
        else:
            self._fill_step(steps[self.step])
        self._mark_rows()
        self._draw_labels()

    def _fill_step(self, step):
        comp = step["comp"]
        self._StepNoText.Text = u"{}".format(step["number"])
        self._MemberText.Text = comp["label"]
        self._RoleText.Text = step["name"]
        self._RoleChip.Visibility = Visibility.Visible
        self._StageText.Text = step["stage_name"].upper()
        self._LengthText.Text = u"{} mm".format(comp["text"]["length"])
        self._SectionText.Text = comp["section"]
        self._PositionText.Text = step["position"]
        self._OpenText.Text = step["open_side"][:1].upper() + step["open_side"][1:]
        self._SitsOnText.Text = u", ".join(step["lands_on"]) or u"The jig"
        self._set_instruction(step["instruction"])
        fixes = len(step["fixes"])
        if fixes:
            self._FixBox.Background = _brush(GOOD_SOFT)
            self._FixBox.BorderBrush = _brush("#FFBBF7D0")
            self._FixText.Foreground = _brush(GOOD)
            self._FixText.Text = u"Screw {} joint{} where it meets the frame (standard minimum screws).".format(
                fixes, "" if fixes == 1 else "s")
        else:
            self._FixBox.Background = _brush("#FFF8F9FB")
            self._FixBox.BorderBrush = _brush("#FFE2E5EA")
            self._FixText.Foreground = _brush(MUTED)
            self._FixText.Text = (u"No screws yet - this is the first member."
                                  if step["number"] == 1 else u"Nothing to screw yet.")

    def _fill_done(self):
        count = self._count()
        self._StepNoText.Text = u"\u2713"
        self._MemberText.Text = u"Panel complete"
        self._RoleText.Text = u"{} members placed".format(count)
        self._StageText.Text = u"DONE"
        for field in (self._LengthText, self._PositionText, self._OpenText, self._SitsOnText):
            field.Text = u"-"
        self._SectionText.Text = u", ".join(sorted(set(
            c["section"] for c in self.panel["components"])))
        last = self.index >= self.source.count() - 1
        self._set_instruction(
            u"Check every joint is screwed and lift the frame to the robotic line."
            if last else
            u"Check every joint is screwed, lift the frame to the robotic line, "
            u"then press **Next panel**.")
        self._FixBox.Background = _brush(GOOD_SOFT)
        self._FixBox.BorderBrush = _brush("#FFBBF7D0")
        self._FixText.Foreground = _brush(GOOD)
        self._FixText.Text = u"All joints of this frame are fixed."

    def _set_instruction(self, text):
        inlines = self._InstructionText.Inlines
        inlines.Clear()
        for part, strong in assembly.runs(text):
            inlines.Add(Bold(Run(part)) if strong else Run(part))

    # --------------------------------------------------------------- sequence
    def _fill_sequence(self):
        listing = self._SequenceList.Children
        listing.Clear()
        self._rows = []
        steps = self.panel["steps"]
        self._StepCountText.Text = u"{} STEPS".format(len(steps))
        stage = None
        for step in steps:
            if step["stage"] != stage:
                stage = step["stage"]
                head = TextBlock()
                head.Text = step["stage_name"].upper()
                head.FontSize = 10.5
                head.FontWeight = FontWeights.SemiBold
                head.Foreground = _brush(MUTED)
                head.Margin = Thickness(16, 12, 16, 4)
                listing.Add(head)
            listing.Add(self._sequence_row(step))

    def _sequence_row(self, step):
        row = Border()
        row.Padding = Thickness(13, 6, 12, 6)
        row.BorderThickness = Thickness(3, 0, 0, 0)
        row.Cursor = Cursors.Hand
        grid = Grid()
        first = ColumnDefinition()
        first.Width = _grid_auto()
        grid.ColumnDefinitions.Add(first)
        grid.ColumnDefinitions.Add(ColumnDefinition())
        disc = Border()
        disc.Width = disc.Height = 26.0
        disc.CornerRadius = CornerRadius(13)
        disc.VerticalAlignment = VerticalAlignment.Center
        number = TextBlock()
        number.Text = u"{}".format(step["number"])
        number.FontWeight = FontWeights.SemiBold
        number.FontSize = 12
        number.HorizontalAlignment = HorizontalAlignment.Center
        number.VerticalAlignment = VerticalAlignment.Center
        disc.Child = number
        grid.Children.Add(disc)
        texts = StackPanel()
        texts.Margin = Thickness(10, 0, 0, 0)
        Grid.SetColumn(texts, 1)
        label = TextBlock()
        label.Text = step["comp"]["label"]
        label.FontWeight = FontWeights.SemiBold
        sub = TextBlock()
        sub.Text = u"{}  ·  {} mm".format(step["name"], step["comp"]["text"]["length"])
        sub.FontSize = 11.5
        sub.Foreground = _brush(MUTED)
        texts.Children.Add(label)
        texts.Children.Add(sub)
        grid.Children.Add(texts)
        row.Child = grid
        target = step["number"] - 1
        row.MouseLeftButtonUp += self._guard(lambda s, e, n=target: self._user_step(n))
        self._rows.append((row, disc, number, label))
        return row

    def _mark_rows(self):
        current = None
        for position, (row, disc, number, label) in enumerate(self._rows):
            if position < self.step:
                row.Background = _brush("#00FFFFFF")
                row.BorderBrush = _brush("#00FFFFFF")
                disc.Background = _brush(GOOD_SOFT)
                number.Foreground = _brush(GOOD)
                label.Foreground = _brush(MUTED)
            elif position == self.step:
                row.Background = _brush(ACCENT_SOFT)
                row.BorderBrush = _brush(ACCENT)
                disc.Background = _brush(ACCENT)
                number.Foreground = _brush("#FFFFFFFF")
                label.Foreground = _brush(TEXT)
                current = row
            else:
                row.Background = _brush("#00FFFFFF")
                row.BorderBrush = _brush("#00FFFFFF")
                disc.Background = _brush(SOFT)
                number.Foreground = _brush(MUTED)
                label.Foreground = _brush(TEXT)
        if current is not None:
            try:
                current.BringIntoView()
            except Exception:
                pass

    # --------------------------------------------------------------- playback
    def play(self):
        if not self.panel:
            return
        if self.step >= self._count():
            self.go_to(0)
        self._playing = True
        self._play_left = PLAY_SECONDS
        self._PlayButton.Content = u"\u275A\u275A  Pause"

    def pause(self):
        self._playing = False
        self._PlayButton.Content = u"\u25B6  Play"

    def toggle(self):
        if self._playing:
            self.pause()
        else:
            self.play()

    def _on_tick(self, sender, args):
        now = self._clock.Elapsed.TotalSeconds
        elapsed, self._last = now - self._last, now
        if self._drop is not None:
            move, began = self._drop
            k = min(1.0, (now - began) / DROP_SECONDS)
            move.OffsetZ = DROP_HEIGHT * (1.0 - k) ** 3
            if k >= 1.0:
                self._drop = None
            self._draw_labels()
        if self._playing and self.panel:
            self._play_left -= min(elapsed, 0.1)
            if self._play_left <= 0.0:
                self._play_left = PLAY_SECONDS
                if self.step >= self._count():
                    self.pause()
                else:
                    self.go_to(self.step + 1)
                    if self.step >= self._count():
                        self.pause()

    # ----------------------------------------------------------------- camera
    def _basis(self):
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

    def set_view(self, name):
        self._ViewTable.IsChecked = name == "table"
        self._ViewTop.IsChecked = name == "top"
        self._yaw, self._pitch = VIEWS[name]
        self.fit()

    def fit(self, animate=False):
        if not self.panel:
            return
        self._auto_fit = True
        x0, y0, x1, y1 = self.panel["bounds"]
        cx, cy = self.panel["centre"]
        width = x1 - x0 + 2.0 * TABLE_MARGIN
        depth = y1 - y0 + 2.0 * TABLE_MARGIN
        aspect = max(0.5, self._View.ActualWidth / max(1.0, self._View.ActualHeight)) \
            if self._View.ActualHeight > 0 else 1.4
        # WPF's field of view is horizontal.
        half = math.tan(math.radians(FIELD_OF_VIEW / 2.0))
        seen_depth = depth * (0.3 + 0.7 * math.sin(self._pitch))
        needed = max(width, seen_depth * aspect) * 0.5 / half
        self._target = ((x0 + x1) / 2.0 - cx, (y0 + y1) / 2.0 - cy, 0.0)
        self._distance = needed * 1.08 + 300.0
        self._apply_camera()

    def _scale(self):
        width = max(1.0, self._View.ActualWidth)
        return width, max(1.0, self._View.ActualHeight), \
            (width / 2.0) / math.tan(math.radians(FIELD_OF_VIEW / 2.0))

    def _project(self, point, basis):
        position, forward, right, up = basis
        width, height, scale = self._scale()
        d = tuple(point[i] - position[i] for i in range(3))
        depth = _dot(d, forward)
        if depth < NEAR:
            return None
        return (width / 2.0 + _dot(d, right) / depth * scale,
                height / 2.0 - _dot(d, up) / depth * scale)

    # ----------------------------------------------------------------- labels
    def _clear_labels(self):
        self._Labels.Children.Clear()
        self._badges = []

    def _badge(self, text, kind, big=False):
        fill, stroke, colour = BADGE[kind]
        size = 30.0 if big else 22.0
        disc = Border()
        disc.Width = disc.Height = size
        disc.CornerRadius = CornerRadius(size / 2.0)
        disc.Background = _brush(fill)
        disc.BorderBrush = _brush(stroke)
        disc.BorderThickness = Thickness(2 if big else 1.5)
        number = TextBlock()
        number.Text = text
        number.FontSize = 13 if big else 11
        number.FontWeight = FontWeights.SemiBold
        number.Foreground = _brush(colour)
        number.HorizontalAlignment = HorizontalAlignment.Center
        number.VerticalAlignment = VerticalAlignment.Center
        disc.Child = number
        return disc

    def _draw_labels(self):
        self._clear_labels()
        if not self.panel or self._View.ActualWidth <= 0:
            return
        basis = self._basis()
        cx, cy = self.panel["centre"]
        top = self.panel["wall"] / 2.0 + 6.0
        steps = self.panel["steps"]
        numbers = bool(self._NumbersToggle.IsChecked)
        lift = 0.0
        if self._drop is not None:
            lift = self._drop[0].OffsetZ
        for position, step in enumerate(steps):
            current = position == self.step
            if not numbers and not current:
                continue
            mx, my = assembly._middle(step["comp"])
            z = (-top if step["face"] == 1 else top) + (lift if current else 0.0)
            screen = self._project((mx - cx, my - cy, z), basis)
            if screen is None:
                continue
            kind = "done" if position < self.step else ("current" if current else "next")
            badge = self._badge(u"{}".format(step["number"]), kind, big=current)
            size = badge.Width
            Canvas.SetLeft(badge, screen[0] - size / 2.0)
            Canvas.SetTop(badge, screen[1] - size / 2.0)
            if current:
                Canvas.SetZIndex(badge, 10)
                tag = Border()
                tag.Background = _brush("#FFFFFFFF")
                tag.BorderBrush = _brush(ACCENT)
                tag.BorderThickness = Thickness(1.5)
                tag.CornerRadius = CornerRadius(5)
                tag.Padding = Thickness(8, 3, 8, 3)
                text = TextBlock()
                text.Text = step["comp"]["label"]
                text.FontWeight = FontWeights.SemiBold
                text.FontSize = 14
                text.Foreground = _brush(TEXT)
                tag.Child = text
                Canvas.SetLeft(tag, screen[0] + size / 2.0 + 6.0)
                Canvas.SetTop(tag, screen[1] - 13.0)
                Canvas.SetZIndex(tag, 10)
                self._Labels.Children.Add(tag)
            self._Labels.Children.Add(badge)
            self._badges.append(badge)

    # ------------------------------------------------------------------ input
    def _on_mouse_down(self, sender, args):
        if args.ChangedButton not in (MouseButton.Left, MouseButton.Right, MouseButton.Middle):
            return
        pan = (args.ChangedButton != MouseButton.Left
               or Keyboard.Modifiers & ModifierKeys.Shift == ModifierKeys.Shift)
        self._drag = ("pan" if pan else "orbit", args.GetPosition(self._View))
        self._auto_fit = False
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
            self._ViewTable.IsChecked = self._ViewTop.IsChecked = False
        else:
            _p, _f, right, up = self._basis()
            _w, _h, scale = self._scale()
            pixel = self._distance / scale
            self._target = tuple(self._target[i] - right[i] * dx * pixel + up[i] * dy * pixel
                                 for i in range(3))
        self._apply_camera()

    def _on_mouse_up(self, sender, args):
        if self._drag is not None:
            self._drag = None
            self._ViewHost.ReleaseMouseCapture()
            self._ViewHost.Cursor = Cursors.Arrow

    def _on_wheel(self, sender, args):
        self._auto_fit = False
        self._distance = max(300.0, min(80000.0, self._distance * WHEEL_STEP ** (args.Delta / 120.0)))
        self._apply_camera()
        args.Handled = True

    def _on_key(self, sender, args):
        key = args.Key
        if key == Key.Right:
            self._user_step(self.step + 1)
        elif key == Key.Left:
            self._user_step(self.step - 1)
        elif key in (Key.PageDown, Key.Next):
            self.open_panel(self.index + 1)
        elif key in (Key.PageUp, Key.Prior):
            self.open_panel(self.index - 1)
        elif key == Key.Space:
            self.toggle()
        elif key == Key.Home:
            self._user_step(0)
        elif key == Key.End:
            self._user_step(self._count())
        elif key == Key.F:
            self.fit()
        elif key == Key.Escape:
            self.window.Close()
        else:
            return
        args.Handled = True

    def _on_closed(self, sender, args):
        self._timer.Stop()
        self._playing = False
        self._token += 1


def _grid_auto():
    from System.Windows import GridLength, GridUnitType
    return GridLength(1.0, GridUnitType.Auto)


def _profile_of(components):
    for comp in components:
        if preview.is_flat_strap(comp):
            continue
        web = rollform.profile(comp)["web"]
        if 140.0 <= web <= 165.0:
            return "152"
        if 80.0 <= web <= 110.0:
            return "92"
        if 55.0 <= web <= 75.0:
            return "64"
        return ""
    return ""


def open_assembly(source, start=0, owner=None):
    """Open the assembly sequence dialog over ``source`` at panel ``start``."""
    view = AssemblyWindow(source, start=start, owner=owner)
    view.show()
    return view
