# -*- coding: utf-8 -*-
"""Roll forming of one CNC member, as a timeline and as 3D geometry, for
the roll forming view of the Generate CNC window.

The line is the XHH-C92-152-254: the strip comes off the uncoiler, the
hydraulic press pre-punches every operation into the flat strip, twelve
roll stands fold it into the C, and the post-cut shear cuts it to length
onto the run-out table.

Everything is in millimetres in a frame fixed to the machine: X along the
feed, Y across the strip, Z up. The web runs on Z = 0 and the C opens
upward. A point of the member is addressed by ``s``, its station from the
leading end (the CSV stations), and ``u``, its offset across the flat strip
from the strip centre.

No Revit or WPF imports: this runs under IronPython 2.7 and CPython.
"""
from __future__ import print_function

import math
import re

import uniqube_cnc_preview as preview

STANDS = 12
# The line forms lips of 7-10 mm; drawn at the middle of that.
LIP_MM = 8.5
DEFAULT_THICKNESS_MM = 1.0

# Machine layout along X.
PRESS_X = 0.0
STAND_PITCH = 380.0
FIRST_STAND_X = 1100.0
LAST_STAND_X = FIRST_STAND_X + (STANDS - 1) * STAND_PITCH
FORM_START_X = FIRST_STAND_X - STAND_PITCH
FORM_END_X = FORM_START_X + STANDS * STAND_PITCH
SHEAR_X = LAST_STAND_X + 520.0
# Strip before this is still on the uncoiler.
ENTRY_X = -1500.0
COIL_X = ENTRY_X - 900.0
COIL_RADIUS = 620.0
TABLE_GAP = 120.0

# Timing at 1x: 45 m/min is the line's forming speed without punching.
FEED_MM_S = 750.0
STROKE_S = 0.6
CUT_S = 0.7
EJECT_S = 1.4
EJECT_MM = 450.0
HOLD_S = 1.0
SAME_STROKE_MM = 0.5

# Tooling sizes from the XHH profile drawing.
SERVICE_SLOT = (60.0, 30.0)
WEB_HOLE_MM = 10.0
DIMPLE_HOLE_MM = 4.8
DIMPLE_PRESS_MM = 14.0

STEEL = "steel"
CUT = None

_SSMA_RE = re.compile(r"^\s*(\d{3,4})\s*[A-Za-z]+\s*\d{3}\s*-\s*(\d+)")
_METRIC_RE = re.compile(r"^\s*[A-Za-z]*\s*(\d{2,3})\s*-\s*(\d{2})\s*-\s*(\d+(?:\.\d+)?)")


def _clamp(value, low=0.0, high=1.0):
    return max(low, min(high, value))


def _ease(value):
    value = _clamp(value)
    return value * value * (3.0 - 2.0 * value)


# --- profile ----------------------------------------------------------------
def profile(comp):
    """The C the line forms for ``comp``: {web, flange, lip, thickness,
    strip} in mm. Web and thickness from the section name (the CSV depth
    field is the width the member shows in the panel, web or flange) and
    flange as the drawing reads it; every project runs the 41 mm flange,
    so C152-38-1.2 is still drawn with 41."""
    section = comp.get("section") or ""
    web = None
    flange = comp.get("flange") or preview.DEFAULT_FLANGE_MM
    thickness = DEFAULT_THICKNESS_MM
    ssma = _SSMA_RE.match(section)
    metric = _METRIC_RE.match(section)
    if ssma:
        web = int(ssma.group(1)) / 100.0 * 25.4
        thickness = int(ssma.group(2)) * 0.0254
    elif metric:
        web = float(metric.group(1))
        thickness = float(metric.group(3))
    if not web:
        depth = comp.get("depth") or 0.0
        web = depth if depth > flange + 1.0 else 92.0
    return {
        "web": float(web),
        "flange": float(flange),
        "lip": LIP_MM,
        "thickness": thickness,
        "strip": float(web) + 2.0 * float(flange) + 2.0 * LIP_MM,
    }


def bend_angles(progress):
    """(flange, lip) bend in radians, 0 flat to 90 degrees formed. The
    flanges lead; the lips follow from a quarter of the way in."""
    quarter = math.pi / 2.0
    return (quarter * _ease(progress),
            quarter * _ease((progress - 0.25) / 0.75))


def progress_at(x):
    """How far the strip at machine position ``x`` is formed: 0 before the
    first stand, k/12 at stand k, 1 after the last."""
    return _clamp((x - FORM_START_X) / (FORM_END_X - FORM_START_X))


def stand_x(number):
    """Machine position of roll stand 1..12."""
    return FIRST_STAND_X + (number - 1) * STAND_PITCH


def section_point(u, prof, flange_angle, lip_angle):
    """(y, z) of strip offset ``u`` with the flanges and lips bent."""
    half_web = prof["web"] / 2.0
    flange = prof["flange"]
    side = 1.0 if u >= 0.0 else -1.0
    a = abs(u)
    if a <= half_web:
        return u, 0.0
    d = a - half_web
    if d <= flange:
        return side * (half_web + d * math.cos(flange_angle)), d * math.sin(flange_angle)
    e = d - flange
    cy = half_web + flange * math.cos(flange_angle)
    cz = flange * math.sin(flange_angle)
    turn = flange_angle + lip_angle
    return side * (cy + e * math.cos(turn)), cz + e * math.sin(turn)


# --- what the tooling does to the flat strip --------------------------------
def _rect(op, kind, material, s0, s1, u0, u1):
    return {"op": op, "kind": kind, "material": material,
            "s0": s0, "s1": s1, "u0": min(u0, u1), "u1": max(u0, u1)}


def _both_sides(out, op, kind, material, s0, s1, d0, d1, prof):
    """A rectangle on both flanges, ``d`` measured across the flange from
    the web corner (beyond the flange is the lip)."""
    half_web = prof["web"] / 2.0
    for side in (1.0, -1.0):
        out.append(_rect(op, kind, material, s0, s1,
                         side * (half_web + d0), side * (half_web + d1)))


def _rounded(out, op, kind, material, centre_s, centre_u, length, width, slices=4):
    """A slot (or a hole, when length == width) as stepped rectangles."""
    radius = width / 2.0
    straight = max(0.0, length - width) / 2.0
    out.append(_rect(op, kind, material, centre_s - straight, centre_s + straight,
                     centre_u - radius, centre_u + radius))
    step = radius / slices
    for i in range(slices):
        x = (i + 0.5) * step
        h = radius * math.sqrt(max(0.0, 1.0 - (x / radius) ** 2))
        for sign in (1.0, -1.0):
            a = centre_s + sign * (straight + i * step)
            b = centre_s + sign * (straight + (i + 1) * step)
            out.append(_rect(op, kind, material, a, b, centre_u - h, centre_u + h))


def features(comp, prof):
    """What each operation takes out of (``cut``) or presses into
    (``mark``) the flat strip, as rectangles in (s, u).

    Lip notches, web notches and swages are the same bands the drawing
    cuts (``uniqube_cnc_preview.cuts``), one operation at a time. A web
    notch takes out the whole web over its band and leaves the flanges, as
    the XHH drawing shows, so a crossing member passes through. Holes and
    dimples follow the XHH tooling."""
    out = []
    flange, lip = prof["flange"], prof["lip"]
    ops = comp["ops"]
    dimples = [op for op in ops if op["name"] == "DIMPLE"]
    for index, op in enumerate(ops):
        name, s = op["name"], op["station"]
        if name in preview.NOTCHES or name == "SWAGE":
            alone = dict(comp, ops=[op] + dimples)
            for band in preview.cuts(alone):
                own = band.get("ops", [band["op_index"]])
                if 0 not in own or band["name"] != name:
                    continue
                if name == "SWAGE":
                    if band["edge"] == "lip":
                        _both_sides(out, index, "mark", "mark:SWAGE",
                                    band["t0"], band["t1"], 0.0, flange + lip, prof)
                elif band["edge"] == "lip":
                    # The lip notch takes the lip return only; the flange stays whole.
                    _both_sides(out, index, "cut", CUT, band["t0"], band["t1"],
                                flange, flange + lip, prof)
                else:
                    half_web = prof["web"] / 2.0
                    out.append(_rect(index, "cut", CUT, band["t0"], band["t1"],
                                     -half_web, half_web))
        elif name == "SERVICE HOLE":
            _rounded(out, index, "cut", CUT, s, 0.0, SERVICE_SLOT[0], SERVICE_SLOT[1])
        elif name == "WEB HOLE":
            _rounded(out, index, "cut", CUT, s, 0.0, WEB_HOLE_MM, WEB_HOLE_MM)
        elif name == "DIMPLE":
            half_web = prof["web"] / 2.0
            for side in (1.0, -1.0):
                centre = side * (half_web + flange / 2.0)
                _rounded(out, index, "mark", "mark:DIMPLE", s, centre,
                         DIMPLE_PRESS_MM, DIMPLE_PRESS_MM, slices=2)
                _rounded(out, index, "cut", CUT, s, centre,
                         DIMPLE_HOLE_MM, DIMPLE_HOLE_MM, slices=2)
        elif name == "END_TRUSS":
            leg = preview.chamfer_mm(comp)
            end = 0.0 if s < comp["length"] / 2.0 else comp["length"]
            inward = 1.0 if end == 0.0 else -1.0
            steps = 3
            for i in range(steps):
                a = end + inward * leg * i / steps
                b = end + inward * leg * (i + 1) / steps
                depth = leg * (1.0 - (i + 0.5) / steps)
                _both_sides(out, index, "cut", CUT, min(a, b), max(a, b),
                            flange - depth, flange + lip, prof)
                _both_sides(out, index, "cut", CUT, min(a, b), max(a, b),
                            0.0, depth, prof)
    return out


def plan(comp, prof=None):
    """The flat strip of ``comp`` cut into strips across it, each split
    along its length wherever a feature starts or stops. Built once; a
    frame only decides which features are punched yet."""
    prof = prof or profile(comp)
    length = comp["length"]
    rects = features(comp, prof)
    half = prof["strip"] / 2.0
    half_web, flange = prof["web"] / 2.0, prof["flange"]
    breaks = [-half, -(half_web + flange), -half_web, half_web, half_web + flange, half]
    for rect in rects:
        breaks.extend([rect["u0"], rect["u1"]])
    us = []
    for u in sorted(_clamp(u, -half, half) for u in breaks):
        if not us or u - us[-1] > 1e-6:
            us.append(u)
    strips = []
    for u0, u1 in zip(us, us[1:]):
        mid = (u0 + u1) / 2.0
        cover = [r for r in rects if r["u0"] <= mid <= r["u1"]]
        stations = set([0.0, length])
        for rect in cover:
            stations.add(_clamp(rect["s0"], 0.0, length))
            stations.add(_clamp(rect["s1"], 0.0, length))
        stations = sorted(stations)
        cells = []
        for s0, s1 in zip(stations, stations[1:]):
            if s1 - s0 < 1e-6:
                continue
            m = (s0 + s1) / 2.0
            cells.append((s0, s1, [r for r in cover if r["s0"] <= m <= r["s1"]]))
        strips.append({"u0": u0, "u1": u1, "cells": cells})
    plain = [{"u0": a, "u1": b} for a, b in zip(
        [-half, -(half_web + flange), -half_web, half_web, half_web + flange],
        [-(half_web + flange), -half_web, half_web, half_web + flange, half])]
    return {"profile": prof, "length": length, "strips": strips,
            "plain": plain, "features": rects}


# --- timeline ---------------------------------------------------------------
def strokes(comp):
    """Operations grouped into press strokes, in the order the strip
    reaches the press: [{"s": station, "ops": [op index, ...]}]."""
    order = sorted(range(len(comp["ops"])), key=lambda i: comp["ops"][i]["station"])
    groups = []
    for index in order:
        s = _clamp(comp["ops"][index]["station"], 0.0, comp["length"])
        if groups and s - groups[-1]["s"] <= SAME_STROKE_MM:
            groups[-1]["ops"].append(index)
        else:
            groups.append({"s": s, "ops": [index]})
    return groups


def timeline(comp):
    """The run of one member through the line at 1x, as segments:
    feed (head moves), punch (a press stroke), cut, eject and hold.
    ``head`` is the machine position of the leading end."""
    groups = strokes(comp)
    segments = []
    t, head = 0.0, PRESS_X

    def feed(to):
        span = to - head
        if span > 1e-6:
            segments.append({"kind": "feed", "t0": t, "t1": t + span / FEED_MM_S,
                             "h0": head, "h1": to})
            return t + span / FEED_MM_S, to
        return t, head

    for number, group in enumerate(groups):
        t, head = feed(PRESS_X + group["s"])
        segments.append({"kind": "punch", "t0": t, "t1": t + STROKE_S,
                         "h0": head, "h1": head, "group": number})
        group["hit"] = t + STROKE_S / 2.0
        t += STROKE_S
    cut_head = SHEAR_X + comp["length"]
    t, head = feed(cut_head)
    for kind, span in (("cut", CUT_S), ("eject", EJECT_S), ("hold", HOLD_S)):
        segments.append({"kind": kind, "t0": t, "t1": t + span, "h0": head, "h1": head})
        t += span
    cut_time = [s for s in segments if s["kind"] == "cut"][0]
    return {"segments": segments, "groups": groups, "duration": t,
            "cut_head": cut_head, "cut_at": cut_time["t0"] + CUT_S / 2.0,
            "length": comp["length"]}


def state_at(line, t):
    """Where everything is at time ``t`` (seconds at 1x)."""
    t = _clamp(t, 0.0, line["duration"])
    segment = line["segments"][-1]
    for candidate in line["segments"]:
        if candidate["t0"] <= t < candidate["t1"]:
            segment = candidate
            break
    k = 0.0
    if segment["t1"] > segment["t0"]:
        k = _clamp((t - segment["t0"]) / (segment["t1"] - segment["t0"]))
    head = segment["h0"] + (segment["h1"] - segment["h0"]) * k
    punched = 0
    for group in line["groups"]:
        if group["hit"] <= t:
            punched += 1
    press = math.sin(math.pi * k) if segment["kind"] == "punch" else 0.0
    shear = math.sin(math.pi * k) if segment["kind"] == "cut" else 0.0
    cut = t >= line["cut_at"]
    eject = 0.0
    if segment["kind"] == "eject":
        eject = _ease(k)
    elif segment["kind"] == "hold":
        eject = 1.0
    return {"t": t, "kind": segment["kind"], "head": head, "press": press,
            "shear": shear, "cut": cut, "eject": eject, "punched": punched,
            "group": segment.get("group")}


def punched_ops(line, count):
    """Op indices of the first ``count`` press strokes."""
    done = set()
    for group in line["groups"][:count]:
        done.update(group["ops"])
    return done


def stands_holding(line, state):
    """Roll stands the member is passing through, as stand numbers."""
    if state["cut"]:
        return []
    front, back = state["head"], state["head"] - line["length"]
    return [n for n in range(1, STANDS + 1) if back <= stand_x(n) <= front]


# --- geometry ---------------------------------------------------------------
_FORM_SAMPLES = [FORM_START_X + i * STAND_PITCH / 2.0 for i in range(2 * STANDS + 1)]


def _point(prof, head, s, u, offset):
    x = head - s
    angles = bend_angles(progress_at(x))
    y, z = section_point(u, prof, angles[0], angles[1])
    return (x + offset[0], y + offset[1], z + offset[2])


def _sweep(quads, prof, head, s0, s1, u0, u1, offset):
    """Quads of strip [u0, u1] from station s0 to s1, split where the
    forming changes along it."""
    stations = [s0]
    for x in reversed(_FORM_SAMPLES):
        s = head - x
        if s0 < s < s1:
            stations.append(s)
    stations.append(s1)
    for a, b in zip(stations, stations[1:]):
        quads.append((_point(prof, head, a, u0, offset), _point(prof, head, a, u1, offset),
                      _point(prof, head, b, u1, offset), _point(prof, head, b, u0, offset)))


def member_quads(strip_plan, head, punched, offset=(0.0, 0.0, 0.0)):
    """{material: [quad, ...]} of the member with its leading end at
    ``head``. ``punched`` holds the op indices punched so far; material
    still on the uncoiler is left out."""
    prof = strip_plan["profile"]
    visible = min(strip_plan["length"], head - ENTRY_X)
    out = {}
    if visible <= 0.0:
        return out
    for strip in strip_plan["strips"]:
        runs = []
        for s0, s1, cover in strip["cells"]:
            if s0 >= visible:
                break
            s1 = min(s1, visible)
            material = STEEL
            for rect in cover:
                if rect["op"] not in punched:
                    continue
                if rect["kind"] == "cut":
                    material = CUT
                    break
                material = rect["material"]
            if runs and runs[-1][2] == material and abs(runs[-1][1] - s0) < 1e-9:
                runs[-1] = (runs[-1][0], s1, material)
            else:
                runs.append((s0, s1, material))
        for s0, s1, material in runs:
            if material is not CUT:
                _sweep(out.setdefault(material, []), prof, head, s0, s1,
                       strip["u0"], strip["u1"], offset)
    return out


def stock_quads(strip_plan, head):
    """The plain strip behind the member, from its trailing end back to
    the uncoiler."""
    prof = strip_plan["profile"]
    s0 = strip_plan["length"]
    s1 = head - ENTRY_X
    quads = []
    if s1 - s0 > 1e-6:
        for strip in strip_plan["plain"]:
            _sweep(quads, prof, head, s0, s1, strip["u0"], strip["u1"], (0.0, 0.0, 0.0))
    return quads


def frame_quads(strip_plan, line, state):
    """{material: [quad]} of the strip at ``state``: the member (moved
    onto the run-out table once cut) and the stock behind it."""
    head = state["head"]
    punched = punched_ops(line, state["punched"])
    offset = (EJECT_MM * state["eject"], 0.0, 0.0)
    out = member_quads(strip_plan, head, punched, offset)
    stock_head = min(head, line["cut_head"])
    out.setdefault("stock", []).extend(stock_quads(strip_plan, stock_head))
    return out


# --- the whole panel --------------------------------------------------------
# Scene axes for the panel view: X and Z are the panel's x and y (its
# elevation), Y runs through the wall.
EXPLODE_SPREAD = 0.6
STRAP_THICKNESS_MM = 1.5


class _Every(object):
    def __contains__(self, item):
        return True


def formed_quads(strip_plan):
    """{material: [quad]} of the finished member in its own frame:
    (s, y, z), s along it from station 0, y across the web, z from the
    web toward the lips."""
    head = FORM_END_X + strip_plan["length"] + 1.0
    out = member_quads(strip_plan, head, _Every())
    return dict((material, [tuple((head - p[0], p[1], p[2]) for p in quad) for quad in quads])
                for material, quads in out.items())


def _wall(components):
    """Web depth of the panel's C sections: the wall's thickness."""
    for comp in components:
        if not preview.is_flat_strap(comp):
            return profile(comp)["web"]
    return 92.0


def panel_member(comp, wall):
    """{material: [quad]} of one member formed and placed in its panel.
    A flat strap is a plain bar on the face of the wall."""
    flange = comp["flange"]
    if preview.is_flat_strap(comp):
        local = {"strap": box(0.0, comp["span"], -wall / 2.0 - STRAP_THICKNESS_MM,
                              -wall / 2.0, 0.0, flange)}
    else:
        local = formed_quads(plan(comp))
    out = {}
    for material, quads in local.items():
        placed = out.setdefault(material, [])
        for quad in quads:
            corners = []
            for s, y, z in quad:
                px, py = preview.offset_point(comp, s, z - flange / 2.0)
                corners.append((px, y, py))
            placed.append(tuple(corners))
    return out


def panel_centre(components):
    xs = [c[k] for c in components for k in ("x0", "x1")]
    ys = [c[k] for c in components for k in ("y0", "y1")]
    return (min(xs) + max(xs)) / 2.0, (min(ys) + max(ys)) / 2.0, \
        max(xs) - min(xs), max(ys) - min(ys)


def panel_scene(components):
    """Every member of a panel, formed with its tooling and placed:
    [{"comp", "quads": {material: [quad]}, "middle": (x, y, z)}] in scene
    axes centred on the panel."""
    cx, cy, _w, _h = panel_centre(components)
    wall = _wall(components)
    out = []
    for comp in components:
        quads = panel_member(comp, wall)
        for material in quads:
            quads[material] = [tuple((p[0] - cx, p[1], p[2] - cy) for p in quad)
                               for quad in quads[material]]
        mx, my = preview.point_at(comp, comp["span"] / 2.0)
        out.append({"comp": comp, "quads": quads, "middle": (mx - cx, 0.0, my - cy)})
    return out


def explode_offset(member, amount):
    """How far a member moves out from the panel centre when the panel is
    pulled apart by ``amount`` (0 together, 1 fully apart)."""
    x, _y, z = member["middle"]
    return (x * EXPLODE_SPREAD * amount, 0.0, z * EXPLODE_SPREAD * amount)


# --- the machine ------------------------------------------------------------
def box(x0, x1, y0, y1, z0, z1):
    """Six outward-facing quads."""
    return [
        ((x0, y0, z0), (x0, y1, z0), (x1, y1, z0), (x1, y0, z0)),
        ((x0, y0, z1), (x1, y0, z1), (x1, y1, z1), (x0, y1, z1)),
        ((x0, y0, z0), (x1, y0, z0), (x1, y0, z1), (x0, y0, z1)),
        ((x0, y1, z0), (x0, y1, z1), (x1, y1, z1), (x1, y1, z0)),
        ((x0, y0, z0), (x0, y0, z1), (x0, y1, z1), (x0, y1, z0)),
        ((x1, y0, z0), (x1, y1, z0), (x1, y1, z1), (x1, y0, z1)),
    ]


def cylinder(cx, cz, radius, y0, y1, segments=28):
    """A cylinder along Y, as quads and cap triangles."""
    out = []

    def at(angle, y):
        return (cx + radius * math.cos(angle), y, cz + radius * math.sin(angle))

    for i in range(segments):
        a = 2.0 * math.pi * i / segments
        b = 2.0 * math.pi * (i + 1) / segments
        out.append((at(a, y0), at(a, y1), at(b, y1), at(b, y0)))
        out.append(((cx, y0, cz), at(a, y0), at(b, y0)))
        out.append(((cx, y1, cz), at(b, y1), at(a, y1)))
    return out


def machine(prof, length):
    """{"static": {material: [polygons]}, "press": [...], "shear": [...]}
    for the line. The press head and shear blade are given at rest; the
    view moves them down by ``press_travel`` and ``shear_travel``."""
    half = prof["strip"] / 2.0
    half_web, flange = prof["web"] / 2.0, prof["flange"]
    wide = half + 140.0
    bed_top, floor = -230.0, -820.0
    parts = {"frame": [], "roller": [], "tool": [], "coil": [], "table": [], "bed": []}

    parts["bed"] += box(-420.0, SHEAR_X + 260.0, -wide - 40.0, wide + 40.0, floor, bed_top)

    # Press: dies below, posts and crown above, head at rest.
    parts["frame"] += box(-170.0, 170.0, -wide, wide, bed_top, -70.0)
    parts["roller"] += box(-60.0, 60.0, -half - 10.0, half + 10.0, -70.0, -2.0)
    for side in (1.0, -1.0):
        y = side * (wide - 30.0)
        parts["frame"] += box(-110.0, 110.0, min(y - 30.0, y + 30.0), max(y - 30.0, y + 30.0),
                              -70.0, 640.0)
    parts["frame"] += box(-170.0, 170.0, -wide, wide, 640.0, 760.0)
    parts["frame"] += box(-55.0, 55.0, -55.0, 55.0, 760.0, 980.0)
    press = box(-70.0, 70.0, -half - 10.0, half + 10.0, 70.0, 260.0)
    press += box(-28.0, 28.0, -28.0, 28.0, 260.0, 640.0)

    # Roll stands.
    for number in range(1, STANDS + 1):
        x = stand_x(number)
        angles = bend_angles(number / float(STANDS))
        tip = max(section_point(half, prof, angles[0], angles[1])[1], flange * math.sin(angles[0]))
        for side in (1.0, -1.0):
            y = side * (wide - 25.0)
            parts["frame"] += box(x - 45.0, x + 45.0, min(y - 25.0, y + 25.0),
                                  max(y - 25.0, y + 25.0), bed_top, 300.0)
        parts["frame"] += box(x - 45.0, x + 45.0, -wide, wide, 300.0, 350.0)
        parts["roller"] += cylinder(x, -58.0, 56.0, -half - 30.0, half + 30.0)
        parts["roller"] += cylinder(x, 44.0, 42.0, -half_web + 4.0, half_web - 4.0)
        parts["frame"] += cylinder(x, 44.0, 12.0, -wide + 25.0, wide - 25.0, segments=12)
        parts["frame"] += cylinder(x, -58.0, 14.0, -wide + 25.0, wide - 25.0, segments=12)
        reach = max(section_point(half_web + flange, prof, angles[0], angles[1])[0],
                    section_point(half, prof, angles[0], angles[1])[0], half_web)
        for side in (1.0, -1.0):
            y = side * (reach + 26.0)
            parts["roller"] += _side_roller(x, y, 0.0, max(tip, 20.0) + 6.0)
    # Shear.
    parts["frame"] += box(SHEAR_X - 120.0, SHEAR_X + 120.0, -wide, wide, bed_top, -60.0)
    for side in (1.0, -1.0):
        y = side * (wide - 30.0)
        parts["frame"] += box(SHEAR_X - 90.0, SHEAR_X + 90.0, min(y - 30.0, y + 30.0),
                              max(y - 30.0, y + 30.0), -60.0, 560.0)
    parts["frame"] += box(SHEAR_X - 120.0, SHEAR_X + 120.0, -wide, wide, 560.0, 660.0)
    shear = box(SHEAR_X - 7.0, SHEAR_X + 7.0, -half - 20.0, half + 20.0, flange + 30.0, 330.0)
    shear += box(SHEAR_X - 22.0, SHEAR_X + 22.0, -22.0, 22.0, 330.0, 560.0)

    # Run-out table, long enough for the member once ejected.
    table_x0 = SHEAR_X + TABLE_GAP
    table_x1 = SHEAR_X + EJECT_MM + max(length, 1500.0) + 200.0
    parts["table"] += box(table_x0, table_x1, -wide, wide, -40.0, -2.0)
    leg = table_x0
    while leg < table_x1:
        parts["table"] += box(leg, leg + 50.0, -wide + 20.0, -wide + 70.0, floor, -40.0)
        parts["table"] += box(leg, leg + 50.0, wide - 70.0, wide - 20.0, floor, -40.0)
        leg += 900.0

    # Uncoiler: the coil, its stand, and the strip running to the entry.
    centre_z = -COIL_RADIUS
    parts["coil"] += cylinder(COIL_X, centre_z, COIL_RADIUS, -half, half, segments=40)
    parts["frame"] += cylinder(COIL_X, centre_z, 140.0, -half - 120.0, half + 120.0)
    for side in (1.0, -1.0):
        y = side * (half + 150.0)
        parts["frame"] += box(COIL_X - 160.0, COIL_X + 160.0, min(y - 30.0, y + 30.0),
                              max(y - 30.0, y + 30.0), floor - 500.0, centre_z)
    parts["stock"] = [((COIL_X, -half, 0.0), (COIL_X, half, 0.0),
                       (ENTRY_X, half, 0.0), (ENTRY_X, -half, 0.0))]
    return {"static": parts, "press": press, "shear": shear,
            "press_travel": 70.0 - 2.0, "shear_travel": flange + 30.0 + 12.0}


def _side_roller(x, y, z0, z1):
    """A small upright edge roller beside the flange."""
    out = []
    radius, segments = 18.0, 16
    for i in range(segments):
        a = 2.0 * math.pi * i / segments
        b = 2.0 * math.pi * (i + 1) / segments
        pa = (x + radius * math.cos(a), y + radius * math.sin(a))
        pb = (x + radius * math.cos(b), y + radius * math.sin(b))
        out.append(((pa[0], pa[1], z0), (pb[0], pb[1], z0), (pb[0], pb[1], z1), (pa[0], pa[1], z1)))
        out.append(((x, y, z1), (pa[0], pa[1], z1), (pb[0], pb[1], z1)))
    return out


# --- labels -----------------------------------------------------------------
def machine_labels(prof, length):
    """[(text, (x, y, z))] naming the parts of the line."""
    side = prof["strip"] / 2.0 + 140.0
    out = [
        (u"Uncoiler", (COIL_X, 0.0, 90.0)),
        (u"Pre-punch press", (PRESS_X, 0.0, 1010.0)),
        (u"Post-cut shear", (SHEAR_X, 0.0, 700.0)),
        (u"Run-out table", (SHEAR_X + TABLE_GAP + EJECT_MM + max(length, 1500.0) / 2.0,
                            -side, 0.0)),
    ]
    for number in range(1, STANDS + 1):
        out.append((u"Stand {}".format(number), (stand_x(number), 0.0, 380.0)))
    return out


def _stroke_text(comp, group):
    names = []
    for index in group["ops"]:
        name = comp["ops"][index]["name"]
        if name not in names:
            names.append(name)
    return names, u"{}   {}".format(" + ".join(names), preview.fmt(group["s"]))


def operation_labels(comp, strip_plan, line, state):
    """Labels on the member at ``state``, nearest first in importance:
    the stroke being punched, the next one waiting at the press, the cut
    length once cut, then every stroke already punched, each at its
    station on the member.

    [{"text", "op", "kind": "current"|"next"|"length"|"done", "point"}]"""
    prof = strip_plan["profile"]
    length = strip_plan["length"]
    head = state["head"]
    visible = min(length, head - ENTRY_X)
    offset = (EJECT_MM * state["eject"], 0.0, 0.0)
    current = state["group"] if state["kind"] == "punch" else None
    out = []
    for number, group in enumerate(line["groups"]):
        if number == current:
            kind = "current"
        elif number < state["punched"]:
            kind = "done"
        elif number == state["punched"]:
            kind = "next"
        else:
            continue
        if group["s"] > visible:
            continue
        names, text = _stroke_text(comp, group)
        if kind == "next":
            text = u"Next:  " + text
        x, y, z = _point(prof, head, group["s"], 0.0, offset)
        out.append({"text": text, "op": names[0], "kind": kind, "point": (x, y, z + 2.0)})
    if state["cut"]:
        x = head - length / 2.0 + offset[0]
        out.append({"text": u"{}   {} mm".format(comp["label"], comp["text"]["length"]),
                    "op": None, "kind": "length", "point": (x, 0.0, prof["flange"] + 25.0)})
    order = {"current": 0, "next": 1, "length": 2, "done": 3}
    out.sort(key=lambda label: order[label["kind"]])
    return out


# --- words for the view -----------------------------------------------------
def describe(comp, line, state):
    """What the line is doing at ``state``, in one line of text."""
    kind = state["kind"]
    groups = line["groups"]
    if kind == "punch" and state["group"] is not None:
        group = groups[state["group"]]
        names = []
        for index in group["ops"]:
            name = comp["ops"][index]["name"]
            if name not in names:
                names.append(name)
        return u"Punching {} at {} mm".format(" + ".join(names), preview.fmt(group["s"]))
    if kind == "feed":
        upcoming = [g for g in groups if g["hit"] > state["t"]]
        if upcoming:
            nxt = upcoming[0]
            return u"Feeding to the press - next {} at {} mm".format(
                comp["ops"][nxt["ops"][0]]["name"], preview.fmt(nxt["s"]))
        return u"Forming - running to the shear"
    if kind == "cut":
        return u"Cutting to length at {} mm".format(preview.fmt(line["length"]))
    if kind == "eject":
        return u"Cut - out onto the run-out table"
    return u"Done - {} formed".format(comp["label"])
