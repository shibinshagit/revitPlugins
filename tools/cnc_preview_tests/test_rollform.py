# -*- coding: utf-8 -*-
"""Checks for uniqube_cnc_rollform, the roll forming view's geometry.

    python tools/cnc_preview_tests/test_rollform.py
"""
from __future__ import print_function

import math
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)

import test_preview as base  # noqa: E402
import uniqube_cnc_preview as preview  # noqa: E402
import uniqube_cnc_rollform as rollform  # noqa: E402

check, read, FAILURES = base.check, base.read, base.FAILURES


def members(path):
    return dict((c["label"], c) for c in preview.parse_program(read(path))["components"])


def profiles():
    print("profiles")
    big5 = members(base.BIG5)["BIG5-E1"]
    prof = rollform.profile(big5)
    check("92 profile: web and flange from the section",
          abs(prof["web"] - 91.948) < 0.01 and abs(prof["flange"] - 41.148) < 0.01, prof)
    old = rollform.profile(members(os.path.join(HERE, "fixtures", "GI12_C92-38-1.5.csv"))["GI12-A"])
    check("a depth field of 38 (the flange) does not become the web",
          old["web"] == 92.0 and old["thickness"] == 1.5, old)
    check("54 mil steel is 1.37 mm", abs(prof["thickness"] - 1.3716) < 0.001, prof)
    elb = rollform.profile(members(base.ELB)["ELB1-E1"])
    check("152 profile", abs(elb["web"] - 152.4) < 0.01, elb)
    metric = rollform.profile({"section": "C152-38-1.2", "depth": None,
                               "flange": preview.DEFAULT_FLANGE_MM, "flange_assumed": True})
    check("metric section names give web and thickness, flange stays 41",
          metric["web"] == 152.0 and abs(metric["flange"] - 41.15) < 0.01
          and metric["thickness"] == 1.2, metric)
    check("the strip fits the uncoiler (500 mm)", elb["strip"] <= 500.0, elb["strip"])


def forming():
    print("forming")
    prof = rollform.profile(members(base.BIG5)["BIG5-E1"])
    half = prof["strip"] / 2.0
    flat = rollform.section_point(half, prof, 0.0, 0.0)
    check("flat strip edge lies at half the strip width", abs(flat[0] - half) < 1e-9
          and abs(flat[1]) < 1e-9, flat)
    right = math.pi / 2.0
    tip = rollform.section_point(half, prof, right, right)
    check("formed lip tip turns in over the web at flange height",
          abs(tip[0] - (prof["web"] / 2.0 - prof["lip"])) < 1e-6
          and abs(tip[1] - prof["flange"]) < 1e-6, tip)
    check("flat before the stands, formed after",
          rollform.progress_at(rollform.PRESS_X) == 0.0
          and rollform.progress_at(rollform.SHEAR_X) == 1.0)
    check("stand k forms k/12",
          all(abs(rollform.progress_at(rollform.stand_x(k)) - k / 12.0) < 1e-9
              for k in range(1, 13)))
    angles = [rollform.bend_angles(k / 12.0) for k in range(13)]
    check("every stand bends a little more", all(b[0] >= a[0] and b[1] >= a[1]
                                                 for a, b in zip(angles, angles[1:])))
    check("and the last one finishes the C", angles[-1] == (right, right), angles[-1])


def timing():
    print("timeline")
    comp = members(base.BIG5)["BIG5-E1"]
    line = rollform.timeline(comp)
    stations = [g["s"] for g in line["groups"]]
    check("strokes follow the strip into the press", stations == sorted(stations), stations)
    check("a lip notch and its dimple are one stroke",
          any(len(g["ops"]) == 2 for g in line["groups"] if abs(g["s"] - 584.16) < 0.01))
    check("every operation is punched once",
          sorted(i for g in line["groups"] for i in g["ops"]) == list(range(len(comp["ops"]))))
    heads = [rollform.state_at(line, line["duration"] * k / 200.0)["head"] for k in range(201)]
    check("the strip only moves forward", all(b >= a - 1e-9 for a, b in zip(heads, heads[1:])))
    for group in line["groups"]:
        during = rollform.state_at(line, group["hit"])
        if not (abs(during["head"] - group["s"]) < 1e-6 and during["press"] > 0.99):
            check("each stroke lands with its station under the press", False, group)
            break
    else:
        check("each stroke lands with its station under the press", True)
    end = rollform.state_at(line, line["duration"])
    check("cut with the trailing end at the shear",
          abs(end["head"] - (rollform.SHEAR_X + comp["length"])) < 1e-6 and end["cut"]
          and end["punched"] == len(line["groups"]), end)
    check("the first stroke is not punched before it lands",
          rollform.state_at(line, line["groups"][0]["hit"] - 0.01)["punched"] == 0)


def area(quads):
    """Area of flat rectangular quads."""
    total = 0.0
    for q in quads:
        a, b, c = q[0], q[1], q[2]
        u = [b[i] - a[i] for i in range(3)]
        v = [c[i] - b[i] for i in range(3)]
        total += math.sqrt(sum(x * x for x in u)) * math.sqrt(sum(x * x for x in v))
    return total


def geometry():
    print("geometry")
    comp = members(base.BIG5)["BIG5-E1"]
    prof = rollform.profile(comp)
    strip = rollform.plan(comp, prof)
    line = rollform.timeline(comp)
    head = rollform.SHEAR_X + comp["length"]
    plain = rollform.member_quads(strip, head, set())
    whole = sum(area(q) for q in plain.values())
    check("unpunched member: the whole strip, all steel",
          list(plain) == [rollform.STEEL]
          and abs(whole - prof["strip"] * comp["length"]) < 0.5, (list(plain), whole))
    done = rollform.member_quads(strip, head, set(range(len(comp["ops"]))))
    steel = area(done[rollform.STEEL]) + sum(area(q) for k, q in done.items() if k != rollform.STEEL)
    check("punching takes material out", steel < whole - 1000.0, (steel, whole))
    flange_top = [p for q in done[rollform.STEEL] for p in q]
    check("formed member sits inside the C: web on Z = 0, up to the flange",
          all(-1e-6 <= p[2] <= prof["flange"] + 1e-6
              and abs(p[1]) <= prof["web"] / 2.0 + 1e-6 for p in flange_top))

    def lips_at(quads, station):
        x = head - station
        tip = prof["web"] / 2.0 - prof["lip"] / 2.0
        return [q for q in quads if min(p[0] for p in q) - 1e-6 <= x <= max(p[0] for p in q) + 1e-6
                and all(p[2] > prof["flange"] - 1e-6 for p in q)
                and any(abs(abs(p[1]) - tip) < prof["lip"] for p in q)]

    check("before the press the lip is whole at the notch", lips_at(plain[rollform.STEEL], 584.16))
    check("after it, the lip notch has cut the lips away",
          not lips_at(done[rollform.STEEL], 584.16))
    check("the dimple is pressed into the flange", "mark:DIMPLE" in done)
    lip_cuts = [r for r in rollform.features(comp, prof)
                if r["kind"] == "cut" and comp["ops"][r["op"]]["name"] == "LIP NOTCH"]
    flat_flange = prof["web"] / 2.0 + prof["flange"]
    check("the lip notch cuts the lips only, not the flange",
          lip_cuts and all(min(abs(r["u0"]), abs(r["u1"])) >= flat_flange - 1e-6
                           for r in lip_cuts),
          [(r["u0"], r["u1"]) for r in lip_cuts])
    early = rollform.state_at(line, 0.0)
    quads = rollform.frame_quads(strip, line, early)
    xs = [p[0] for qs in quads.values() for q in qs for p in q]
    check("at the start the strip runs from the uncoiler to the press",
          abs(max(xs) - rollform.PRESS_X) < 1e-6 and abs(min(xs) - rollform.ENTRY_X) < 1e-6,
          (min(xs), max(xs)))
    final = rollform.frame_quads(strip, line, rollform.state_at(line, line["duration"]))
    xs = [p[0] for k, qs in final.items() if k != "stock" for q in qs for p in q]
    check("once cut the member is on the run-out table past the shear",
          min(xs) > rollform.SHEAR_X, min(xs))
    parts = rollform.machine(prof, comp["length"])
    check("the machine has its parts",
          all(parts["static"][k] for k in ("frame", "roller", "bed", "table", "coil"))
          and parts["press"] and parts["shear"])
    # GI12: an old production CNC with a through noggin and anchor holes.
    gi12 = members(os.path.join(HERE, "fixtures", "GI12_C92-38-1.5.csv"))
    noggin = gi12["GI12-D"]
    prof = rollform.profile(noggin)
    done = rollform.member_quads(rollform.plan(noggin, prof), 5000.0,
                                 set(range(len(noggin["ops"]))))
    x = 5000.0 - 90.5

    def at(material, test):
        return [q for q in done.get(material, [])
                if min(p[0] for p in q) < x < max(p[0] for p in q) and all(test(p) for p in q)]

    check("a web notch opens the whole web for the stud to pass through",
          not at(rollform.STEEL, lambda p: abs(p[2]) < 1e-6))
    check("and keeps the flanges", at(rollform.STEEL, lambda p: p[2] > 1.0))
    track = gi12["GI12-C"]
    holes = [r for r in rollform.features(track, rollform.profile(track))
             if track["ops"][r["op"]]["name"] == "WEB HOLE"]
    check("anchor web holes are cut in the track web at 78 and 244",
          sorted(set(round(track["ops"][r["op"]]["station"], 2) for r in holes)) == [78.0, 244.0]
          and all(abs(r["u0"]) <= rollform.WEB_HOLE_MM / 2.0 + 1e-6 for r in holes))

    elb = members(base.ELB)
    for comp in elb.values():
        line = rollform.timeline(comp)
        strip = rollform.plan(comp)
        for k in range(0, 41):
            state = rollform.state_at(line, line["duration"] * k / 40.0)
            rollform.frame_quads(strip, line, state)
            rollform.describe(comp, line, state)
            rollform.operation_labels(comp, strip, line, state)
    check("every ELB member plays start to end", True)

    comp = elb["ELB1-E1"]
    line, strip = rollform.timeline(comp), rollform.plan(comp)
    groups = line["groups"]
    between = rollform.state_at(line, (groups[2]["hit"] + groups[3]["hit"]) / 2.0)
    labels = rollform.operation_labels(comp, strip, line, between)
    kinds = [label["kind"] for label in labels]
    check("labels: punched strokes are done, the next one leads",
          kinds[0] == "next" and kinds.count("done") == 3, kinds)
    check("labels sit on the member at their station",
          all(abs(label["point"][0] - (between["head"] - g["s"])) < 1e-6
              for label, g in zip([l for l in labels if l["kind"] == "done"], groups[:3])))
    under = rollform.state_at(line, groups[3]["hit"])
    check("labels: the stroke under the press is current",
          rollform.operation_labels(comp, strip, line, under)[0]["kind"] == "current")
    end = rollform.state_at(line, line["duration"])
    labels = rollform.operation_labels(comp, strip, line, end)
    check("labels: the cut member shows its length",
          any(l["kind"] == "length" and comp["text"]["length"] in l["text"] for l in labels))
    ilb = preview.parse_program(read(os.path.join(HERE, "fixtures", "ILB18_362S162-54(50)_.csv")))
    ilb = ilb["components"]
    scene = rollform.panel_scene(ilb)
    check("whole panel: every member placed", len(scene) == len(ilb))
    _cx, _cy, width, height = rollform.panel_centre(ilb)
    points = [p for m in scene for q in m["quads"].values() for quad in q for p in quad]
    check("whole panel: centred, within its outline (plus a flange)",
          max(abs(p[0]) for p in points) <= width / 2.0 + 60.0
          and max(abs(p[2]) for p in points) <= height / 2.0 + 60.0)
    check("whole panel: all members share the wall thickness",
          max(abs(p[1]) for p in points) <= 91.95 / 2.0 + rollform.STRAP_THICKNESS_MM + 1e-6)
    strap = [m for m in scene if preview.is_flat_strap(m["comp"])][0]
    check("whole panel: a strap is a flat bar on the face", list(strap["quads"]) == ["strap"])
    tbot = [m for m in scene if m["comp"]["label"] == "ILB18-TBOT1"][0]
    check("pulling apart moves the bottom track down, not at 0",
          rollform.explode_offset(tbot, 1.0)[2] < -100.0
          and rollform.explode_offset(tbot, 0.0) == (0.0, 0.0, 0.0))

    names = [text for text, _ in rollform.machine_labels(strip["profile"], comp["length"])]
    check("machine labels name the press, all stands and the shear",
          "Pre-punch press" in names and "Post-cut shear" in names
          and "Stand {}".format(rollform.STANDS) in names)


if __name__ == "__main__":
    profiles()
    forming()
    timing()
    geometry()
    print()
    print("FAILURES: {}".format(len(FAILURES)))
    for label in FAILURES:
        print("  " + label)
    sys.exit(1 if FAILURES else 0)
