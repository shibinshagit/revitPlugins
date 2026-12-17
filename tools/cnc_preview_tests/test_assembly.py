# -*- coding: utf-8 -*-
"""Assembly sequence: order, stages, fixing points and the display data.

    python test_assembly.py
"""
from __future__ import print_function

import io
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "..", "Uniqube.extension", "lib"))

import uniqube_assembly_display as display  # noqa: E402
import uniqube_cnc_assembly as assembly  # noqa: E402
import uniqube_cnc_preview as preview  # noqa: E402

FIXTURES = os.path.join(HERE, "fixtures")
FAILURES = []


def check(name, ok, detail=None):
    print("  {}  {}".format("ok  " if ok else "FAIL", name) + ("" if ok else "  -> {}".format(detail)))
    if not ok:
        FAILURES.append(name)


def read(name):
    with io.open(os.path.join(FIXTURES, name), encoding="utf-8") as handle:
        return handle.read()


def order(text):
    seq = assembly.sequence(preview.parse_program(text)["components"])
    return seq, [s["comp"]["label"].split("-", 1)[1] for s in seq["steps"]]


def row(label, role, orient, x0, y0, x1, y1, ops=()):
    import math
    length = math.hypot(x1 - x0, y1 - y0)
    cells = ["COMPONENT", "W1-" + label, "362S162-54(50)", role, orient, "1",
             "{:.2f}".format(length), "{:.2f}".format(x0), "{:.2f}".format(y0),
             "{:.2f}".format(x1), "{:.2f}".format(y1), "91.95"]
    for name, station in ops:
        cells += [name, "{:.2f}".format(station)]
    return ",".join(cells)


def window_wall():
    """2400 x 3000 wall with a window: king studs, sill, header, cripples."""
    h = 20.57
    rows = [
        "DETAILS,,TEST",
        row("E1", "EV", "INVERTED", h, 1.44, h, 2998.56),
        row("E2", "EV", "NORMAL", 2400 - h, 1.44, 2400 - h, 2998.56),
        row("SW1", "SW", "INVERTED", 800, 1.44, 800, 2998.56),
        row("SW2", "SW", "NORMAL", 1600, 1.44, 1600, 2998.56),
        row("CR1", "CR", "INVERTED", 1200, 41.14, 1200, 879.43),
        row("CR2", "CR", "INVERTED", 1200, 2020.57, 1200, 2958.86),
        row("TBOT1", "TBOT", "NORMAL", 0, h, 2400, h),
        row("TTOP1", "TTOP", "INVERTED", 0, 3000 - h, 2400, 3000 - h),
        row("HB1", "HB", "INVERTED", 41.14, 1500, 779.43, 1500),
        row("SBW1", "SBW", "NORMAL", 820.57, 900, 1579.43, 900),
        row("HDW1", "HDW", "INVERTED", 820.57, 2000, 1579.43, 2000),
    ]
    return "\r\n".join(rows) + "\r\n"


def main():
    print("fixture order")
    seq, labels = order(read("ILB18_362S162-54(50)_.csv"))
    check("the bottom track goes in the jig first", labels[0] == "TBOT1", labels)
    check("each end stud brings its back-to-back pack",
          labels[1:7] == ["E1", "S5", "S6", "E2", "S7", "S8"], labels)
    check("then the studs from the datum outward", labels[7:11] == ["S1", "S2", "S3", "S4"], labels)
    check("noggins slot in between the studs", labels[11:13] == ["HB1", "HB2"], labels)
    check("the top track caps the frame last", labels[13] == "TTOP1", labels)
    check("flat straps after the frame", labels[14:] == ["CB1", "CB2", "CB3", "CB4"], labels)
    check("stages are grouped, never interleaved",
          [s[0] for s in seq["stages"]] == ["tracks", "end", "studs", "noggins", "top", "straps"],
          seq["stages"])
    steps = seq["steps"]
    check("the second strap on a line is on the other face",
          [s["face"] for s in steps[14:]] == [0, 0, 1, 1])
    check("the first member has nothing to screw to", steps[0]["fixes"] == [])
    check("a stud screws to the bottom track only", len(steps[1]["fixes"]) == 1, steps[1]["fixes"])
    check("a noggin screws at every stud it crosses", len(steps[11]["fixes"]) == 10,
          len(steps[11]["fixes"]))
    check("the top track screws onto every stud end", len(steps[13]["fixes"]) == 10,
          len(steps[13]["fixes"]))
    check("a stud sits on the bottom track", steps[7]["lands_on"] == ["ILB18-TBOT1"],
          steps[7]["lands_on"])
    check("positions are measured from the frame, not the straps",
          steps[11]["position"] == "1,200 mm from the bottom edge", steps[11]["position"])
    check("instructions say where the open side faces",
          "Open side faces **towards the bottom**" in steps[11]["instruction"], steps[11]["instruction"])
    check("the top track is told to cap the studs", steps[13]["instruction"].startswith("Cap the frame"))
    check("bold markers split into runs",
          assembly.runs("Fit **A** now") == [("Fit ", False), ("A", True), (" now", False)])

    print("production roles")
    _seq, labels = order(read("GI12_C92-38-1.5.csv"))
    check("word roles are understood and edge studs are end studs",
          labels == ["C", "A", "F", "B", "D", "D", "E"], labels)

    print("window opening")
    seq, labels = order(window_wall())
    check("bottom track, end studs, then king studs", labels[:5] == ["TBOT1", "E1", "E2", "SW1", "SW2"],
          labels)
    check("each cripple follows the sill or header it stands on",
          labels[5:9] == ["SBW1", "CR1", "HDW1", "CR2"], labels)
    check("noggins after the opening, top track last", labels[9:] == ["HB1", "TTOP1"], labels)
    stages = [s[0] for s in seq["stages"]]
    check("opening framing (with its cripples) is one stage",
          stages == ["tracks", "end", "studs", "openings", "noggins", "top"], stages)

    print("display data")
    text = read("ILB18_362S162-54(50)_.csv")
    page = display.build_html(display.panels_from_items(
        [{"unit": {"name": "ILB18"}, "filename": "x.csv", "text": text, "error": None}]))
    start = page.index("const EMBEDDED = ") + len("const EMBEDDED = ")
    end = page.index(";\n", start)
    data = json.loads(page[start:end].replace("<\\/", "</"))
    embedded = data["panels"][0]["steps"]
    check("the page carries the same sequence",
          [s["label"].split("-", 1)[1] for s in embedded] == order(text)[1])
    check("steps point at their CSV rows", all(
        preview.parse_program(text)["components"][s["i"]]["label"] == s["label"] for s in embedded))

    print("\nFAILURES: {}".format(len(FAILURES)))
    return 1 if FAILURES else 0


if __name__ == "__main__":
    sys.exit(main())
