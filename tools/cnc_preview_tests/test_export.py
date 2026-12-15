# -*- coding: utf-8 -*-
"""Checks for the joint rules in uniqube_cnc_export, run on member geometry
taken from CNC files (no Revit needed).

    python tools/cnc_preview_tests/test_export.py
"""
from __future__ import print_function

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


if __name__ == "__main__":
    noggin_ends_on_stud()
    free_member_no_end_swage()
    stud_ends_on_noggin()
    flat_straps()
    profile_tags()
    print("")
    print("FAILURES: {}".format(len(FAILURES)))
    sys.exit(1 if FAILURES else 0)
