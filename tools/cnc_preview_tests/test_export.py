# -*- coding: utf-8 -*-
"""Checks for the joint rules in uniqube_cnc_export, run on member geometry
taken from CNC files (no Revit needed).

    python tools/cnc_preview_tests/test_export.py
"""
from __future__ import print_function

import math
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)

import test_preview as base  # noqa: E402
import uniqube_cnc_export as export  # noqa: E402
import uniqube_cnc_preview as preview  # noqa: E402

check, read, FAILURES = base.check, base.read, base.FAILURES
FIXTURES = os.path.join(HERE, "fixtures")


# The production program's role words, as our role codes.
PRODUCTION_ROLES = {"STUD": "SV", "NOGGIN": "HB", "BOTTOM TRACK": "TBOT", "TOP TRACK": "TTOP"}


def panel(name, prefix):
    """Export records with the geometry of a CNC file, tooling rebuilt."""
    records = base.records_from(preview.parse_program(read(os.path.join(FIXTURES, name))),
                                prefix)
    for number, rec in enumerate(records):
        rec["role"] = PRODUCTION_ROLES.get(rec["role"], rec["role"])
        rec["x0"], rec["y0"], rec["x1"], rec["y1"] = export._normalize_ends(
            rec["role"], rec["x0"], rec["y0"], rec["x1"], rec["y1"])
        dx, dy = rec["x1"] - rec["x0"], rec["y1"] - rec["y0"]
        rec["id"] = number
        rec["vertical"] = abs(dy) > abs(dx)
        rec["brace"] = rec["role"] in export.WALL_TRACK_ROLES and not export._is_level(dx, dy)
    crossings = export.find_crossings(records)
    for rec in records:
        rec["ops"] = export.build_operations(rec, crossings[rec["id"]])
    return dict((rec["label"], rec) for rec in records)


def at(rec, station, tol=0.05):
    return sorted(name for name, s in rec["ops"] if abs(s - station) <= tol)


def named(rec, name):
    return [round(s, 2) for n, s in rec["ops"] if n == name]


def noggin_ends_on_stud():
    print("a noggin ending on a stud runs across it")
    # The production program (not Vertex): GI12, two noggins between the
    # end studs A and F, stud B between.
    gi12 = panel("GI12_C92-38-1.5.csv", "GI12")
    for label in ("A", "F"):
        stud = gi12[label]
        check(label + ": swaged, not lip notched, where the noggins end",
              at(stud, 1198.5) == ["DIMPLE", "SWAGE"] and at(stud, 2398.5) == ["DIMPLE", "SWAGE"]
              and not named(stud, "LIP NOTCH"), stud["ops"])
    noggin = [r for r in gi12.values() if r["role"] == "HB"][0]
    for station in (17.5, 90.5, 301.5):
        check("noggin: web and lip notched over the stud at {}".format(station),
              at(noggin, station) == ["DIMPLE", "LIP NOTCH", "WEB NOTCH"], noggin["ops"])
    check("noggin: no end swage inside the notches", not named(noggin, "SWAGE"), noggin["ops"])

    ilb = panel("ILB18_362S162-54(50)_.csv", "ILB18")
    for label in ("E1", "E2"):
        end = ilb[label]
        check("ILB18-{}: swaged where HB1 and HB2 end".format(label),
              at(end, 1198.56) == ["DIMPLE", "SWAGE"] and at(end, 2398.56) == ["DIMPLE", "SWAGE"],
              end["ops"])
    for label in ("HB1", "HB2"):
        hb = ilb[label]
        first, last = 19.14, hb["length"] - 19.14
        check("ILB18-{}: notched over both end studs".format(label),
              at(hb, first) == ["DIMPLE", "LIP NOTCH", "WEB NOTCH"]
              and at(hb, last) == ["DIMPLE", "LIP NOTCH", "WEB NOTCH"], hb["ops"])
        check("ILB18-{}: no end swages".format(label), not named(hb, "SWAGE"), hb["ops"])
    check("ILB18-S1: still swaged at both noggins",
          at(ilb["S1"], 1198.56) == ["DIMPLE", "SWAGE"]
          and at(ilb["S1"], 2398.56) == ["DIMPLE", "SWAGE"], ilb["S1"]["ops"])
    track = ilb["TBOT1"]
    check("tracks: studs landing still give lip notches only",
          at(track, 329.0) == ["DIMPLE", "LIP NOTCH"] and not named(track, "WEB NOTCH"),
          track["ops"])


def free_member_no_end_swage():
    print("a member that joins nothing gets no end swage")
    # WB-2 style: a stud beside the frame, not touching the tracks.
    depth = 91.95
    frame = [
        {"id": 1, "label": "E1", "role": "EV", "orient": "INVERTED", "section": "362S162-54(50)",
         "x0": 20.0, "y0": 20.0, "x1": 20.0, "y1": 760.0, "length": 740.0,
         "depth": depth, "vertical": True, "brace": False, "ops": []},
        {"id": 2, "label": "E2", "role": "EV", "orient": "NORMAL", "section": "362S162-54(50)",
         "x0": 440.0, "y0": 20.0, "x1": 440.0, "y1": 760.0, "length": 740.0,
         "depth": depth, "vertical": True, "brace": False, "ops": []},
        {"id": 3, "label": "TBOT1", "role": "TBOT", "orient": "NORMAL", "section": "362S162-54(50)",
         "x0": 0.0, "y0": 20.0, "x1": 460.0, "y1": 20.0, "length": 460.0,
         "depth": depth, "vertical": False, "brace": False, "ops": []},
        {"id": 4, "label": "TTOP1", "role": "TTOP", "orient": "INVERTED", "section": "362S162-54(50)",
         "x0": 0.0, "y0": 760.0, "x1": 460.0, "y1": 760.0, "length": 460.0,
         "depth": depth, "vertical": False, "brace": False, "ops": []},
        {"id": 5, "label": "S1", "role": "SV", "orient": "INVERTED", "section": "362S162-54(50)",
         "x0": 600.0, "y0": 100.0, "x1": 600.0, "y1": 654.0, "length": 554.0,
         "depth": depth, "vertical": True, "brace": False, "ops": []},
    ]
    crossings = export.find_crossings(frame)
    for rec in frame:
        rec["ops"] = export.build_operations(rec, crossings[rec["id"]])
    by = dict((r["label"], r) for r in frame)
    check("free S1: no SWAGE at all", not named(by["S1"], "SWAGE"), by["S1"]["ops"])
    check("free S1: no DIMPLE either (nothing joins it)",
          not named(by["S1"], "DIMPLE"), by["S1"]["ops"])
    check("end studs that butt the tracks keep their end SWAGE",
          export.SWAGE_END_OFFSET in named(by["E1"], "SWAGE")
          and round(by["E1"]["length"] - export.SWAGE_END_OFFSET, 2) in named(by["E1"], "SWAGE"),
          by["E1"]["ops"])


def stud_ends_on_noggin():
    print("a stud ending on a noggin is notched on the side it comes in")
    ilb = panel("ILB18_362S162-54(50)_.csv", "ILB18")
    hb = dict(ilb["HB1"])
    lips = export._lip_normal(hb)
    check("HB1 (INVERTED) has its lips facing down", lips[1] < -0.99, lips)

    def landing(y0, y1):
        records = [dict(hb, id=1, ops=[]),
                   {"id": 2, "label": "S9", "role": "SV", "orient": "INVERTED",
                    "x0": 700.0, "y0": y0, "x1": 700.0, "y1": y1,
                    "length": abs(y1 - y0), "depth": 91.95, "vertical": True,
                    "brace": False, "ops": []}]
        crossing = export.find_crossings(records)[1]
        ops = export.build_operations(records[0], crossing)
        return at(dict(hb, ops=ops), 700.0 - hb["x0"])

    check("from above (the web side): web notch",
          landing(1200.0, 2400.0) == ["DIMPLE", "WEB NOTCH"], landing(1200.0, 2400.0))
    check("from below (the lip side): lip notch",
          landing(0.0, 1200.0) == ["DIMPLE", "LIP NOTCH"], landing(0.0, 1200.0))


def flat_straps():
    print("flat straps stay in the preview, leave the CNC file")
    check("FS100x1.5 is recognised as a flat strap",
          export._is_flat_strap({"section": "FS100x1.5"}))
    check("a C-section is not a flat strap",
          not export._is_flat_strap({"section": "362S162-54(50)"}))
    ilb = panel("ILB18_362S162-54(50)_.csv", "ILB18")
    straps = [r for r in ilb.values() if r["section"] == "FS100x1.5"]
    framing = export.cnc_records(list(ilb.values()))
    check("ILB18 has four straps in the model", len(straps) == 4,
          [r["label"] for r in straps])
    preview_text = export.format_csv("TEST", list(ilb.values()), prefix="ILB18")
    cnc_text = export.format_csv("TEST", framing, prefix="ILB18")
    check("the preview text still shows the straps",
          "FS100x1.5" in preview_text and "CB1" in preview_text)
    check("the CNC file text has no flat-strap rows",
          "FS100x1.5" not in cnc_text and "CB1" not in cnc_text, cnc_text[:200])
    check("CNC count is framing only",
          cnc_text.count("\nCOMPONENT,") == len(framing), cnc_text.count("\nCOMPONENT,"))
    # Crossings ignore straps, so studs/tracks get no tooling for them.
    s1 = ilb["S1"]
    check("a stud a strap crosses: no swage or dimple for it",
          not at(s1, 492.95) and not at(s1, 3103.05), s1["ops"])
    check("the end stud: no lip notch for the strap landing",
          not named(ilb["E1"], "LIP NOTCH"), ilb["E1"]["ops"])
    check("the tracks: no lip notch where a strap ends",
          not at(ilb["TBOT1"], 12.77, 1.0) and not at(ilb["TTOP1"], 12.02, 1.0),
          (ilb["TBOT1"]["ops"], ilb["TTOP1"]["ops"]))
    hb = ilb["HB1"]
    check("the noggin: no notch where a strap crosses it",
          not at(hb, 798.49, 15.0) and not at(hb, 1598.63, 15.0), hb["ops"])

    components = preview.parse_program(read(os.path.join(FIXTURES, "ILB18_362S162-54(50)_.csv")))
    components = components["components"]
    tbot = [c for c in components if c["label"] == "ILB18-TBOT1"][0]
    index = [i for i, op in enumerate(tbot["ops"]) if op["name"] == "LIP NOTCH"][0]
    check("the drawing seats no notch on a strap",
          preview.seated_punches(tbot, index, components) is None)


def profile_tags():
    print("profile tags for the 92 / 152 filter")
    check("362S section is 92", export.profile_tag_from_section("362S162-54(50)") == "92")
    check("600S section is 152", export.profile_tag_from_section("600S162-54(50)") == "152")
    check("metric C92 is 92", export.profile_tag_from_section("C92-38-1.5") == "92")
    check("metric C152 is 152", export.profile_tag_from_section("C152-38-1.2") == "152")
    check("a flat strap has no profile tag",
          export.profile_tag_from_section("FS100x1.5") == "")
    check("91.95 mm depth is 92", export.profile_tag_from_depth(91.95) == "92")
    check("152.4 mm depth is 152", export.profile_tag_from_depth(152.4) == "152")


# Pitched roof truss (RT-1 style), mm in the truss-local frame.
# Bottom chord level; top chords rise to the ridge and fall again.
PITCH_BOTTOM_Y = 20.57
PITCH_EAVE_Y = 640.0
PITCH_RIDGE_Y = 860.0
PITCH_HALF = 6000.0
PITCH_SPAN = 12000.0


def _top_y(x):
    if x <= PITCH_HALF:
        return PITCH_EAVE_Y + (PITCH_RIDGE_Y - PITCH_EAVE_Y) * x / PITCH_HALF
    return PITCH_RIDGE_Y - (PITCH_RIDGE_Y - PITCH_EAVE_Y) * (x - PITCH_HALF) / PITCH_HALF


def _member(number, label, role, p_from, p_to, before, after):
    """A member whose centreline runs through p_from and p_to, carried
    ``before`` mm past p_from and ``after`` mm past p_to (the cut ends)."""
    dx, dy = p_to[0] - p_from[0], p_to[1] - p_from[1]
    span = math.hypot(dx, dy)
    ux, uy = dx / span, dy / span
    x0, y0 = p_from[0] - ux * before, p_from[1] - uy * before
    x1, y1 = p_to[0] + ux * after, p_to[1] + uy * after
    x0, y0, x1, y1 = export._normalize_ends(role, x0, y0, x1, y1)
    return {"id": number, "label": label, "role": role, "orient": "NORMAL",
            "section": "362S162-54(50)", "x0": x0, "y0": y0, "x1": x1, "y1": y1,
            "length": math.hypot(x1 - x0, y1 - y0), "depth": 91.95,
            "vertical": abs(y1 - y0) > abs(x1 - x0), "brace": False, "ops": []}


def pitched_truss():
    recs = [
        _member(1, "BC1-2", "BottomChord", (0.0, PITCH_BOTTOM_Y), (PITCH_SPAN, PITCH_BOTTOM_Y), 0.0, 0.0),
        _member(2, "TC3-4", "TopChord", (0.0, PITCH_EAVE_Y), (PITCH_HALF, PITCH_RIDGE_Y), 0.0, 0.0),
        _member(3, "TC4-5", "TopChord", (PITCH_HALF, PITCH_RIDGE_Y), (PITCH_SPAN, PITCH_EAVE_Y), 0.0, 0.0),
    ]
    number = 4
    # Vertical supports; the ends run past the chords by different amounts,
    # and the two back-to-back supports at the ridge share the label WB4-44.
    supports = [
        ("WB1-3", 20.57, 17.1, 16.0),
        ("WB6-7", 1500.0, 17.1, 22.0),
        ("WB4-44", 5979.0, 17.1, 30.0),
        ("WB4-44", 6020.0, 17.1, 12.0),
        ("WB8-9", 4500.0, 17.1, 25.0),
        ("WB10-11", 7500.0, 17.1, 19.0),
        ("WB12-13", 10500.0, 17.1, 28.0),
        ("WB2-5", 11979.43, 17.1, 16.0),
    ]
    for label, x, below, above in supports:
        recs.append(_member(number, label, "Support", (x, PITCH_BOTTOM_Y), (x, _top_y(x)), below, above))
        number += 1
    # Inclined webs, each leaning toward the ridge, ends cut past the
    # chord centrelines by unequal amounts.
    webs = [
        ("WB3-6", 560.0, 60.0, 9.1, 14.0),
        ("WB7-8", 1150.0, 640.0, 9.3, 21.0),
        ("WB9-10", 3000.0, 2500.0, 9.3, 17.0),
        ("WB12-13A", 4400.0, 3900.0, 9.3, 26.0),
        ("WB13-14", 5600.0, 5100.0, 9.3, 11.0),
        ("WB13-14A", 6400.0, 6900.0, 9.3, 24.0),
        ("WB12-13B", 7600.0, 8100.0, 9.3, 15.0),
        ("WB15-16", 10850.0, 11360.0, 9.3, 20.0),
        ("WB5-41", 11440.0, 11940.0, 9.1, 13.0),
    ]
    for label, xb, xt, below, above in webs:
        recs.append(_member(number, label, "Web", (xb, PITCH_BOTTOM_Y), (xt, _top_y(xt)), below, above))
        number += 1
    return recs


def point_at(rec, station):
    t = station / rec["length"] if rec["length"] else 0.0
    return (rec["x0"] + t * (rec["x1"] - rec["x0"]),
            rec["y0"] + t * (rec["y1"] - rec["y0"]))


def run_truss(records):
    """Same steps as build_unit_program for a truss, then the CSV read back."""
    joints = export._truss_joints(records)
    for rec in records:
        rec["ops"] = export.build_truss_operations(rec, joints.get(rec["id"], []))
    export._chamfer_inclined_ends(records)
    text = export.format_csv("PITCHED", records, prefix="")
    program = preview.parse_program(text)
    parsed = []
    for comp in program["components"]:
        parsed.append({"label": comp["label"], "role": comp["role"], "length": comp["length"],
                       "x0": comp["x0"], "y0": comp["y0"], "x1": comp["x1"], "y1": comp["y1"],
                       "ops": [(op["name"], op["station"]) for op in comp["ops"]]})
    return joints, parsed, program


def nearest_op(rec, name, station):
    stations = [s for n, s in rec["ops"] if n == name]
    if not stations:
        return None
    return min(stations, key=lambda s: abs(s - station))


def pitched_roof_truss_dimples():
    print("pitched roof truss: web and support dimples sit on the chord crossings")
    records = pitched_truss()
    joints, parsed, program = run_truss(records)
    errors = [p for p in program["problems"] if p.get("level") == "error"]
    check("pitched truss: CSV reads back with no errors", not errors, errors)
    check("pitched truss: every member is written once", len(parsed) == len(records),
          (len(parsed), len(records)))

    def match(rec):
        return [p for p in parsed if p["role"] == rec["role"]
                and abs(p["x0"] - rec["x0"]) < 0.01 and abs(p["y0"] - rec["y0"]) < 0.01
                and abs(p["x1"] - rec["x1"]) < 0.01 and abs(p["y1"] - rec["y1"]) < 0.01]

    by_id = {}
    for rec in records:
        found = match(rec)
        check("{} at ({:.2f}, {:.2f}): one CSV row".format(rec["label"], rec["x0"], rec["y0"]),
              len(found) == 1, len(found))
        if len(found) == 1:
            by_id[rec["id"]] = found[0]

    chords = [r for r in records if r["role"] in export.TRUSS_CHORD_ROLES]
    others = [r for r in records if r["role"] in ("Web", "Support")]
    joints_checked = 0
    worst = 0.0
    for chord in chords:
        for other in others:
            hit = export._segment_cross(chord, other)
            if hit is None or chord["id"] not in by_id or other["id"] not in by_id:
                continue
            px, py = hit
            c_station = export._station(chord, px, py)
            o_station = export._station(other, px, py)
            c_dimple = nearest_op(by_id[chord["id"]], "DIMPLE", c_station)
            o_dimple = nearest_op(by_id[other["id"]], "DIMPLE", o_station)
            if c_dimple is None or o_dimple is None:
                check("{} x {}: both carry a DIMPLE".format(chord["label"], other["label"]),
                      False, (c_dimple, o_dimple))
                continue
            cx, cy = point_at(by_id[chord["id"]], c_dimple)
            ox, oy = point_at(by_id[other["id"]], o_dimple)
            gap = math.hypot(cx - ox, cy - oy)
            worst = max(worst, gap)
            joints_checked += 1
            check("{} x {} ({}): dimples meet within 0.05 mm".format(
                chord["label"], other["label"], other["role"]), gap < 0.05,
                "gap {:.3f} mm, chord dimple {:.2f}, member dimple {:.2f}".format(
                    gap, c_dimple, o_dimple))
            check("{} x {}: the member dimple is the crossing station".format(
                chord["label"], other["label"]), abs(o_dimple - o_station) < 0.05,
                (o_dimple, o_station))
    check("pitched truss: every chord crossing was checked",
          joints_checked == 2 * len(others), (joints_checked, 2 * len(others)))
    print("  {} joints, worst dimple gap {:.3f} mm".format(joints_checked, worst))

    for rec in records:
        if rec["role"] == "Web" and rec["id"] in by_id:
            ends = sorted(s for n, s in by_id[rec["id"]]["ops"] if n == "END_TRUSS")
            check("{}: END_TRUSS stays at 0.00 and {:.2f}".format(rec["label"], rec["length"]),
                  len(ends) == 2 and abs(ends[0]) < 0.005
                  and abs(ends[1] - by_id[rec["id"]]["length"]) < 0.01, ends)

    twins = [r for r in records if r["label"] == "WB4-44"]
    check("two back-to-back supports share the label WB4-44", len(twins) == 2)
    twin_rows = [by_id[r["id"]] for r in twins if r["id"] in by_id]
    if len(twin_rows) == 2:
        tops = []
        for row in twin_rows:
            dimples = sorted(s for n, s in row["ops"] if n == "DIMPLE")
            tops.append(round(dimples[-1], 2) if dimples else None)
            check("WB4-44 at x {:.2f}: bottom dimple on the bottom chord".format(row["x0"]),
                  bool(dimples) and abs(dimples[0] - (PITCH_BOTTOM_Y - row["y0"])) < 0.02,
                  dimples)
        check("WB4-44 pair: each top dimple follows its own cut end",
              tops[0] is not None and tops[0] != tops[1], tops)

    # A web or support whose centreline meets no chord keeps the FT-1 offsets.
    lone_web = _member(90, "WB90", "Web", (20000.0, 0.0), (20400.0, 300.0), 0.0, 0.0)
    lone_support = _member(91, "WB91", "Support", (21000.0, 0.0), (21000.0, 500.0), 0.0, 0.0)
    for lone, offset in ((lone_web, export.TRUSS_WEB_DIMPLE),
                         (lone_support, export.TRUSS_SUPPORT_DIMPLE)):
        joints_lone = export._truss_joints(records + [lone])
        check("{}: no chord crossing recorded".format(lone["label"]),
              joints_lone[lone["id"]] == [], joints_lone[lone["id"]])
        ops = export.build_truss_operations(lone, joints_lone[lone["id"]])
        dimples = sorted(s for n, s in ops if n == "DIMPLE")
        check("{}: falls back to {:.2f} and length - {:.2f}".format(lone["label"], offset, offset),
              len(dimples) == 2 and abs(dimples[0] - offset) < 1e-6
              and abs(dimples[1] - (lone["length"] - offset)) < 1e-6, dimples)
    ops = export.build_truss_operations(lone_web, [])
    check("empty joint list keeps the web END_TRUSS at both ends",
          sorted(s for n, s in ops if n == "END_TRUSS") == [0.0, lone_web["length"]], ops)
    swages = sorted(round(s, 2) for n, s in ops if n == "SWAGE")
    want_swages = sorted([export.TRUSS_WEB_SWAGE_A, export.TRUSS_WEB_SWAGE_B,
                          round(lone_web["length"] - export.TRUSS_WEB_SWAGE_B, 2),
                          round(lone_web["length"] - export.TRUSS_WEB_SWAGE_A, 2)])
    check("empty joint list keeps the web swages at the FT-1 offsets", swages == want_swages,
          (swages, want_swages))


def pitched_chord_web_lean():
    print("pitched top chord: lip notches follow the way the web leans along the chord")
    records = pitched_truss()
    joints = export._truss_joints(records)
    checked = 0
    for chord in records:
        if chord["role"] != "TopChord":
            continue
        ops = export.build_truss_operations(chord, joints[chord["id"]])
        for joint in joints[chord["id"]]:
            if joint["kind"] != "Web":
                continue
            checked += 1
            # Webs lean toward the ridge: with the chord on the falling
            # right-hand side that is against its left-to-right direction.
            want_lean = -1 if chord["label"] == "TC4-5" else 1
            check("{} web at {:.2f}: leans toward the ridge (lean {:+d})".format(
                chord["label"], joint["station"], want_lean),
                joint["lean"] == want_lean, joint)
            want = sorted([joint["station"] + want_lean * export.TRUSS_CHORD_LIP_NEAR,
                           joint["station"] + want_lean * export.TRUSS_CHORD_LIP_FAR])
            got = sorted(s for n, s in ops if n == "LIP NOTCH"
                         and min(want) - 0.01 <= s <= max(want) + 0.01)
            check("{} web at {:.2f}: lip notches keep the offsets on the lean side".format(
                chord["label"], joint["station"]),
                len(got) == 2 and all(abs(a - b) < 0.01 for a, b in zip(got, want)),
                (got, want))
    check("lean checked on both top chords", checked >= 6, checked)


def flat_ft1_truss_unchanged():
    print("flat FT-1 floor truss keeps its Vertex BD dimple stations")
    # Geometry of the Vertex BD FT-1 file (Example/FT-1_362S162-43(50)_Edited.csv).
    rows = [
        ("BC1-2", "BottomChord", 0.00, 22.21, 914.40, 22.21),
        ("TC3-4", "TopChord", 0.00, 285.86, 914.40, 285.86),
        ("WB3-5", "Web", 425.08, 16.55, 52.70, 291.52),
        ("WB4-5", "Web", 489.32, 16.55, 861.70, 291.52),
        ("WB1-3", "Support", 20.57, 4.37, 20.57, 303.70),
        ("WB2-4", "Support", 893.83, 4.37, 893.83, 303.70),
        ("WB5-6", "Support", 457.20, 4.37, 457.20, 303.70),
    ]
    records = []
    for number, (label, role, x0, y0, x1, y1) in enumerate(rows):
        records.append({"id": number, "label": label, "role": role, "orient": "NORMAL",
                        "section": "362S162-43(50)", "length": math.hypot(x1 - x0, y1 - y0),
                        "x0": x0, "y0": y0, "x1": x1, "y1": y1, "depth": 91.95,
                        "vertical": abs(y1 - y0) > abs(x1 - x0), "brace": False, "ops": []})
    joints = export._truss_joints(records)
    expect = {"WB3-5": [9.53, 453.37], "WB4-5": [9.53, 453.37],
              "WB1-3": [17.84, 281.49], "WB2-4": [17.84, 281.49],
              "WB5-6": [17.84, 281.49]}
    for rec in records:
        if rec["label"] not in expect:
            continue
        ops = export.build_truss_operations(rec, joints[rec["id"]])
        dimples = sorted(round(s, 2) for n, s in ops if n == "DIMPLE")
        check("FT-1 {}: dimples stay at {}".format(rec["label"], expect[rec["label"]]),
              dimples == expect[rec["label"]], dimples)


if __name__ == "__main__":
    noggin_ends_on_stud()
    free_member_no_end_swage()
    stud_ends_on_noggin()
    flat_straps()
    profile_tags()
    pitched_roof_truss_dimples()
    pitched_chord_web_lean()
    flat_ft1_truss_unchanged()
    print("")
    print("FAILURES: {}".format(len(FAILURES)))
    sys.exit(1 if FAILURES else 0)
