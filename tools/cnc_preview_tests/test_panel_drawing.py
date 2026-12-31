# -*- coding: utf-8 -*-
"""Checks for uniqube_panel_drawing, stud-spacing check, and Drawn-by fix.

    python tools/cnc_preview_tests/test_panel_drawing.py

Plain Python, no Revit: runs under IronPython / Python 2.7 and Python 3.
"""
from __future__ import print_function

import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(os.path.dirname(HERE))
sys.path.insert(0, os.path.join(REPO, "Uniqube.extension", "lib"))

import uniqube_cnc_preview as preview  # noqa: E402
import uniqube_panel_drawing as pd  # noqa: E402

FAILURES = []


def check(label, condition, detail=""):
    print("  {}  {}".format("ok  " if condition else "FAIL", label))
    if not condition:
        FAILURES.append(label)
        if detail != "":
            print("        -> {}".format(detail))


def _bd1_members():
    """BD-1 panel (3500 x 2500 mm, 12 members) from Dinesh's screenshot."""
    sec = "362S162-54(50)"
    return [
        {"id": 1, "label": "BD1-E1", "role": "EV", "section": sec, "orient": "INVERTED",
         "length": 2495.56, "x0": 20.57, "y0": 1.44, "x1": 20.57, "y1": 2497.00, "depth": 91.95},
        {"id": 2, "label": "BD1-E2", "role": "EV", "section": sec, "orient": "NORMAL",
         "length": 2495.56, "x0": 3479.43, "y0": 1.44, "x1": 3479.43, "y1": 2497.00, "depth": 91.95},
        {"id": 3, "label": "BD1-S1", "role": "SV", "section": sec, "orient": "INVERTED",
         "length": 2495.56, "x0": 406.00, "y0": 1.44, "x1": 406.00, "y1": 2497.00, "depth": 91.95},
        {"id": 4, "label": "BD1-S2", "role": "SV", "section": sec, "orient": "INVERTED",
         "length": 2495.56, "x0": 1006.00, "y0": 1.44, "x1": 1006.00, "y1": 2497.00, "depth": 91.95},
        {"id": 5, "label": "BD1-S3", "role": "SV", "section": sec, "orient": "INVERTED",
         "length": 2495.56, "x0": 1606.00, "y0": 1.44, "x1": 1606.00, "y1": 2497.00, "depth": 91.95},
        {"id": 6, "label": "BD1-S4", "role": "SV", "section": sec, "orient": "INVERTED",
         "length": 2495.56, "x0": 2206.00, "y0": 1.44, "x1": 2206.00, "y1": 2497.00, "depth": 91.95},
        {"id": 7, "label": "BD1-S5", "role": "SV", "section": sec, "orient": "INVERTED",
         "length": 2495.56, "x0": 2806.00, "y0": 1.44, "x1": 2806.00, "y1": 2497.00, "depth": 91.95},
        {"id": 8, "label": "BD1-S6", "role": "SV", "section": sec, "orient": "INVERTED",
         "length": 2495.56, "x0": 3406.00, "y0": 1.44, "x1": 3406.00, "y1": 2497.00, "depth": 91.95},
        {"id": 9, "label": "BD1-TBOT1", "role": "TBOT", "section": sec, "orient": "NORMAL",
         "length": 3500.00, "x0": 0.00, "y0": 20.57, "x1": 3500.00, "y1": 20.57, "depth": 91.95},
        {"id": 10, "label": "BD1-TTOP1", "role": "TTOP", "section": sec, "orient": "INVERTED",
         "length": 3500.00, "x0": 0.00, "y0": 2479.43, "x1": 3500.00, "y1": 2479.43, "depth": 91.95},
        {"id": 11, "label": "BD1-HB1", "role": "HB", "section": sec, "orient": "NORMAL",
         "length": 1600.00, "x0": 20.57, "y0": 1250.00, "x1": 1620.57, "y1": 1250.00, "depth": 91.95},
        {"id": 12, "label": "BD1-HB2", "role": "HB", "section": sec, "orient": "NORMAL",
         "length": 1858.86, "x0": 1620.57, "y0": 1250.00, "x1": 3479.43, "y1": 1250.00, "depth": 91.95},
    ]


def test_bd1_plan():
    print("BD-1 shop drawing plan")
    plan = pd.plan_panel_drawing(
        panel_name="BD-1",
        members=_bd1_members(),
        job_name="ZUHA-STAFF OFFICE BUILDING",
        drawn_by="dineshRKWM9",
        project_number="0001",
    )

    ext = plan["extents"]
    check("overall width is 3500.0 mm", abs(ext["width_mm"] - 3500.0) < 0.1, ext)
    check("overall height is 2500.0 mm", abs(ext["height_mm"] - 2500.0) < 0.1, ext)

    overall = dict((d["kind"], d) for d in plan["overall_dims"])
    check("overall length dim matches 3500.0", overall["overall_length"]["label"] == "3500.0", overall)
    check("overall height dim matches 2500.0", overall["overall_height"]["label"] == "2500.0", overall)

    # Stud dimensions: default positions mode, web-referenced, cumulative from start
    studs = plan["stud_dims"]
    check("8 vertical studs dimensioned (E1, S1..S6, E2)", len(studs) == 8, len(studs))
    check("all stud dims reference web", all(s["reference"] == "web" for s in studs))
    check("default mode is positions", all(s["mode"] == "positions" for s in studs))
    by_tag = dict((s["tag"], s) for s in studs)
    check("E1 web at 0.0 mm from start", abs(by_tag["E1"]["value_mm"] - 0.0) < 0.1, by_tag["E1"])
    check("S1 web at 385.43 mm from start (406 - half flange)",
          abs(by_tag["S1"]["value_mm"] - 385.43) < 0.1, by_tag["S1"])
    check("S6 web at 3385.43 mm from start",
          abs(by_tag["S6"]["value_mm"] - 3385.43) < 0.1, by_tag["S6"])
    check("E2 web at 3500.0 mm (right outer face)",
          abs(by_tag["E2"]["value_mm"] - 3500.0) < 0.1, by_tag["E2"])

    # Blocking dimensions
    blockings = plan["blocking_dims"]
    check("2 horizontal blocking members dimensioned", len(blockings) == 2, blockings)
    check("blocking height from bottom is 1250.0 mm",
          all(abs(b["height_from_bottom_mm"] - 1250.0) < 0.1 for b in blockings), blockings)

    # Tags (prefix stripped by default)
    tags = [t["tag"] for t in plan["tags"]]
    check("all 12 members tagged", len(tags) == 12, len(tags))
    check("label-only tags strip BD1- prefix",
          "E1" in tags and "E2" in tags and "S1" in tags and "S6" in tags
          and "TBOT1" in tags and "TTOP1" in tags and "HB1" in tags,
          tags)

    # Schedule at top-left
    sched = plan["schedule"]
    check("schedule placed at top_left", sched["placement"] == "top_left")
    check("schedule columns are Label, Length (mm), Weight (kg)",
          sched["columns"] == ["Label", "Length (mm)", "Weight (kg)"], sched["columns"])
    check("schedule has 12 rows", len(sched["rows"]) == 12)
    row_sum = round(sum(r["weight_kg"] for r in sched["rows"]), 2)
    check("total weight > 0 and matches row sum",
          sched["total_weight_kg"] > 50.0 and abs(sched["total_weight_kg"] - row_sum) < 0.2,
          (sched["total_weight_kg"], row_sum))

    # Sheet & view naming + Drawn-by fix
    check("sheet number derived from panel", plan["sheet_number"] == "BD-1")
    check("sheet name derived from panel", plan["sheet_name"] == "BD-1")
    check("view name derived from panel", plan["view_name"] == "Elevation - BD-1")
    check("default PANEL_NAME_FIELD keeps Project Name",
          plan["title_block_params"]["Project Name"] == "ZUHA-STAFF OFFICE BUILDING",
          plan["title_block_params"])
    check("Drawn by fixed from dineshRKWM9 to dinesh",
          plan["drawn_by"] == "dinesh" and len(plan["drawn_by"]) <= pd.MAX_DRAWN_BY_CHARS,
          plan["drawn_by"])

    # Spacing warning on BD1-S6 / BD1-E2 (73.43 mm < 100.0 mm)
    check("BD-1 plan flags 73.43 mm spacing warning for BD1-S6 and BD1-E2",
          any("BD1-S6" in w and "BD1-E2" in w and "73.43" in w for w in plan["warnings"]),
          plan["warnings"])


def test_open_point_options():
    print("open-point settings (awaiting Dinesh)")
    members = _bd1_members()

    # Open point 1: stud_dim_mode = "lengths"
    p_len = pd.plan_panel_drawing("BD-1", members, stud_dim_mode="lengths")
    check("lengths mode gives each stud cut length (2495.56 mm)",
          all(s["mode"] == "lengths" and abs(s["value_mm"] - 2495.56) < 0.01
              for s in p_len["stud_dims"]))

    # Open point 2: strip_panel_prefix = False
    p_full = pd.plan_panel_drawing("BD-1", members, strip_panel_prefix=False)
    full_tags = [t["tag"] for t in p_full["tags"]]
    check("strip_panel_prefix=False preserves BD1- prefix",
          "BD1-E1" in full_tags and "BD1-S1" in full_tags and "BD1-TTOP1" in full_tags,
          full_tags)

    # Open point 3: panel_name_field = "Project Name"
    p_proj = pd.plan_panel_drawing(
        "BD-1", members, job_name="ZUHA-STAFF OFFICE BUILDING", panel_name_field="Project Name"
    )
    check("panel_name_field='Project Name' writes BD-1 to Project Name",
          p_proj["title_block_params"]["Project Name"] == "BD-1",
          p_proj["title_block_params"])

    # Explicit weight override
    custom = [dict(m) for m in members]
    custom[0]["weight_kg"] = 5.5
    custom[1]["weight_per_m_kg"] = 2.0
    p_wt = pd.plan_panel_drawing("BD-1", custom)
    check("explicit weight_kg used directly",
          p_wt["schedule"]["rows"][0]["weight_kg"] == 5.5
          and not p_wt["schedule"]["rows"][0]["weight_estimated"])
    check("explicit weight_per_m_kg multiplied by length",
          abs(p_wt["schedule"]["rows"][1]["weight_kg"] - 4.99) < 0.02
          and not p_wt["schedule"]["rows"][1]["weight_estimated"])


def test_spacing_check():
    print("minimum stud-spacing check (uniqube_cnc_preview)")
    check("MIN_STUD_SPACING_MM defaults to 100.0", preview.MIN_STUD_SPACING_MM == 100.0)

    # CSV with BD1-S6 (3406.00) and BD1-E2 (3479.43) -> 73.43 mm apart
    csv_close = "\r\n".join([
        "DETAILS,,MULK Test",
        "COMPONENT,BD1-S5,362S162-54(50),SV,INVERTED,1,2495.56,2806.00,1.44,2806.00,2497.00,91.95",
        "COMPONENT,BD1-S6,362S162-54(50),SV,INVERTED,1,2495.56,3406.00,1.44,3406.00,2497.00,91.95",
        "COMPONENT,BD1-E2,362S162-54(50),EV,NORMAL,1,2495.56,3479.43,1.44,3479.43,2497.00,91.95",
    ]) + "\r\n"
    prog = preview.parse_program(csv_close)
    warns = [p["text"] for p in prog["problems"] if p["level"] == preview.WARNING]
    errs = [p["text"] for p in prog["problems"] if p["level"] == preview.ERROR]
    check("73.43 mm spacing raises 1 warning and 0 errors",
          len(warns) == 1 and len(errs) == 0, (warns, errs))
    check("warning names BD1-S6, BD1-E2, 73.43 and 100.00",
          "BD1-S6" in warns[0] and "BD1-E2" in warns[0] and "73.43" in warns[0] and "100.00" in warns[0],
          warns[0])

    # Boundary: exactly 100.00 mm passes cleanly
    csv_ok = "\r\n".join([
        "DETAILS,,MULK Test",
        "COMPONENT,BD1-S6,362S162-54(50),SV,INVERTED,1,2495.56,3379.43,1.44,3379.43,2497.00,91.95",
        "COMPONENT,BD1-E2,362S162-54(50),EV,NORMAL,1,2495.56,3479.43,1.44,3479.43,2497.00,91.95",
    ]) + "\r\n"
    prog_ok = preview.parse_program(csv_ok)
    check("100.00 mm spacing raises 0 warnings",
          [p for p in prog_ok["problems"] if p["level"] == preview.WARNING] == [])

    # Stacked cripple studs (same X, non-overlapping Y) must not warn
    csv_cripples = "\r\n".join([
        "DETAILS,,MULK Test",
        "COMPONENT,P1-C1,362S162-54(50),CR,INVERTED,1,600.00,1000.00,20.00,1000.00,620.00,91.95",
        "COMPONENT,P1-C2,362S162-54(50),CR,INVERTED,1,400.00,1000.00,2000.00,1000.00,2400.00,91.95",
    ]) + "\r\n"
    prog_cr = preview.parse_program(csv_cripples)
    check("stacked cripples above/below opening raise 0 warnings",
          [p for p in prog_cr["problems"] if p["level"] == preview.WARNING] == [])


def test_drawn_by_and_compat():
    print("Drawn-by overflow fix and Revit 2025/2026 compat")
    check("dineshRKWM9 -> dinesh (truncate)", pd.format_drawn_by("dineshRKWM9") == "dinesh")
    check("MH\\rakesh -> rakesh", pd.format_drawn_by("MH\\rakesh") == "rakesh")
    check("long name truncated to MAX_DRAWN_BY_CHARS",
          pd.format_drawn_by("VeryLongDrafterName") == "VeryLong")
    check("wrap mode wraps dineshRKWM9 into <=8 char lines",
          pd.format_drawn_by("dineshRKWM9", mode="wrap") == "dineshRK\nWM9")
    check("short name unchanged", pd.format_drawn_by("Dinesh") == "Dinesh")

    class _Id2025(object):
        def __init__(self, v):
            self.IntegerValue = v

    class _Id2026(object):
        def __init__(self, v):
            self.Value = v

    check("elem_id_int handles Revit 2025 IntegerValue", pd.elem_id_int(_Id2025(42)) == 42)
    check("elem_id_int handles Revit 2026 Value", pd.elem_id_int(_Id2026(9001)) == 9001)
    check("elem_id_int handles None", pd.elem_id_int(None) == -1)



def test_qa1_fixes():
    print("QA1 fixes")
    members = _bd1_members()

    # Weight conversion: per metre x length, instance then type, no W.
    class FakeParam(object):
        def __init__(self, value, spec, has=True, double=True):
            self._value = value
            self.spec = spec
            self.HasValue = has
            self._double = double

        def AsDouble(self):
            return self._value

    conv = dict(
        is_double=lambda p: p._double,
        data_type=lambda p: p.spec,
        is_valid_unit=lambda spec, unit: spec == unit,
        convert_from_internal=lambda value, unit: value * 10.0,
        units=("kgf/m", "kg/m"),
    )
    inst = FakeParam(0.2, "kg/m")
    typ = FakeParam(0.3, "kgf/m")
    w, src = pd.weight_kg_from_weight_params(inst, typ, 2000.0, **conv)
    check("instance Weight converted from internal units and x length",
          src == "instance" and abs(w - 4.0) < 1e-9, (w, src))
    w, src = pd.weight_kg_from_weight_params(None, typ, 2000.0, **conv)
    check("type-level Weight used when instance Weight is missing",
          src == "type" and abs(w - 6.0) < 1e-9, (w, src))
    bad = FakeParam(5.0, "length")
    w, src = pd.weight_kg_from_weight_params(bad, None, 2000.0, **conv)
    check("a Weight value that is not per metre is ignored", w is None and src is None, (w, src))
    import inspect
    src_text = inspect.getsource(pd._extract_revit_member_weight_kg)
    check("ambiguous type parameter W is not looked up",
          'LookupParameter("W")' not in src_text and "LookupParameter('W')" not in src_text,
          src_text)

    # est. / n/a labels
    plan = pd.plan_panel_drawing("BD-1", members)
    texts = [r["weight_text"] for r in plan["schedule"]["rows"]]
    check("estimated weights are labelled (est.)",
          all(t.endswith(" kg (est.)") for t in texts), texts)
    check("total says it includes estimates",
          "incl. est." in plan["schedule"]["total_weight_text"],
          plan["schedule"]["total_weight_text"])

    unknown = [dict(m) for m in members]
    unknown[0]["section"] = "UNKNOWN-SECTION"
    unknown[0]["weight_kg"] = None
    p_unk = pd.plan_panel_drawing("BD-1", unknown)
    row0 = p_unk["schedule"]["rows"][0]
    check("unknown weight is n/a, not 0.00",
          row0["weight_text"] == "n/a" and not row0["weight_known"], row0)
    check("total says unknown members are excluded",
          "excl. n/a members" in p_unk["schedule"]["total_weight_text"],
          p_unk["schedule"]["total_weight_text"])

    all_unknown = []
    for m in members:
        c = dict(m)
        c["section"] = "UNKNOWN-SECTION"
        all_unknown.append(c)
    p_all = pd.plan_panel_drawing("BD-1", all_unknown)
    check("total is n/a when every weight is unknown",
          p_all["schedule"]["total_weight_text"] == "n/a",
          p_all["schedule"]["total_weight_text"])

    known = [dict(m) for m in members]
    for m in known:
        m["weight_kg"] = 1.25
    p_known = pd.plan_panel_drawing("BD-1", known)
    check("known weights are plain numbers",
          p_known["schedule"]["rows"][0]["weight_text"] == "1.25",
          p_known["schedule"]["rows"][0])
    check("known total has no estimate note",
          p_known["schedule"]["total_weight_text"] == "15.00 kg",
          p_known["schedule"]["total_weight_text"])

    # cumulative vs chain, blocking spans
    check("default stud dimension style is cumulative", pd.STUD_DIM_STYLE == "cumulative")
    runs = plan["stud_dimension_runs"]
    check("cumulative style draws one dimension per stud from the start",
          len(runs) >= 6 and all(r["style"] == "cumulative" and len(r["refs"]) == 2
                                 and abs(r["refs"][0] - plan["extents"]["min_x"]) < 0.01
                                 for r in runs),
          runs)
    cum_vals = [r["values_mm"][0] for r in runs]
    check("cumulative values increase from the start",
          cum_vals == sorted(cum_vals) and cum_vals[-1] > cum_vals[0], cum_vals)
    chain = pd.plan_panel_drawing("BD-1", members, stud_dim_style="chain")
    cruns = chain["stud_dimension_runs"]
    check("chain style is one run with segment values",
          len(cruns) == 1 and cruns[0]["style"] == "chain" and len(cruns[0]["refs"]) > 2,
          cruns)
    spans = plan["blocking_span_dims"]
    check("blocking spans are planned for each blocking member",
          len(spans) == len(plan["blocking_dims"]) and len(spans) == 2, spans)
    check("blocking span values match member ends",
          all(abs(s["value_mm"] - abs(s["x1"] - s["x0"])) < 0.01 for s in spans), spans)

    # transaction status helper
    class FakeStatus(object):
        def __init__(self, name):
            self.name = name
        def __str__(self):
            return self.name
    committed = FakeStatus("Committed")
    check("fake Committed status is accepted",
          pd.status_is_committed(committed, committed))
    check("fake RolledBack status is rejected",
          not pd.status_is_committed(FakeStatus("RolledBack"), committed))
    raised = False
    try:
        pd.require_committed(FakeStatus("RolledBack"), "test", committed)
    except RuntimeError:
        raised = True
    check("require_committed raises unless committed", raised)

    # warning identity
    class FakeId(object):
        def __init__(self, v):
            self.Value = v
    class FakeWarn(object):
        def __init__(self, fid, ids, text):
            self.fid = fid
            self.ids = ids
            self.text = text
        def GetFailureDefinitionId(self):
            return self.fid
        def GetFailingElements(self):
            return [FakeId(i) for i in self.ids]
        def GetAdditionalElements(self):
            return []
        def GetDescriptionText(self):
            return self.text
    before = [FakeWarn("A", [1], "old"), FakeWarn("B", [2], "keep")]
    after = [FakeWarn("B", [2], "keep"), FakeWarn("A", [1], "old"), FakeWarn("C", [3], "new")]
    msgs = pd.new_warning_messages(before, after)
    check("new warnings detected by identity, not list position",
          msgs == ["new"], msgs)
    same = pd.new_warning_messages(before, list(reversed(before)))
    check("reordered existing warnings are not reported as new", same == [], same)

    # spacing precision
    csv_close = "\r\n".join([
        "DETAILS,,MULK Test",
        "COMPONENT,BD1-S6,362S162-54(50),SV,INVERTED,1,2495.56,3406.00,1.44,3406.00,2497.00,91.95",
        "COMPONENT,BD1-E2,362S162-54(50),EV,NORMAL,1,2495.56,3479.43,1.44,3479.43,2497.00,91.95",
    ]) + "\r\n"
    prog = preview.parse_program(csv_close)
    warns = [p["text"] for p in prog["problems"] if p["level"] == preview.WARNING]
    check("spacing message keeps 73.43 mm to two decimals",
          len(warns) == 1 and "73.43" in warns[0] and "73.4 " not in warns[0], warns)
    check("fmt_spacing keeps hundredths", preview.fmt_spacing(73.43) == "73.43")


def test_qa2_fixes():
    print("QA2 fixes")
    class NetError(Exception):
        def __init__(self, message):
            Exception.__init__(self, message)
            self.Message = message
    import types
    members = _bd1_members()
    plan = pd.plan_panel_drawing("BD-1", members)
    ext = plan["extents"]
    crop = plan["crop_box"]
    runs = plan["stud_dimension_runs"]
    check("BD-1 has 7 cumulative dimension rows", len(runs) == 7, len(runs))
    tops = [ext["max_y"] + pd.cumulative_dim_offset(i) + pd.STUD_DIM_REF_EXTENSION_MM
            for i in range(len(runs))]
    check("BD-1 crop contains all 7 cumulative dimensions and reference ends",
          all(t < crop["max_y"] for t in tops), (tops, crop))
    check("last BD-1 dimension has the full crop margin above it",
          abs((crop["max_y"] - tops[-1]) - pd.ELEVATION_CROP_MARGIN_MM) < 0.02,
          (tops, crop))
    check("BD-1 side and bottom crop margins are unchanged",
          abs(ext["min_x"] - crop["min_x"] - 350.0) < 0.02
          and abs(crop["max_x"] - ext["max_x"] - 350.0) < 0.02
          and abs(ext["min_y"] - crop["min_y"] - 350.0) < 0.02, crop)

    chain = pd.plan_panel_drawing("BD-1", members, stud_dim_style="chain")
    lengths = pd.plan_panel_drawing("BD-1", members, stud_dim_mode="lengths")
    check("chain and length modes keep the original top margin",
          abs(chain["crop_box"]["max_y"] - chain["extents"]["max_y"] - 350.0) < 0.02
          and abs(lengths["crop_box"]["max_y"] - lengths["extents"]["max_y"] - 350.0) < 0.02)

    more = [dict(m) for m in members]
    for i in range(10):
        m = dict(members[2])
        x = 450.0 + i * 50.0
        m.update({"id": 100 + i, "label": "BD1-S{}".format(20 + i), "x0": x, "x1": x})
        more.append(m)
    big = pd.plan_panel_drawing("BD-1", more)
    n = len(big["stud_dimension_runs"])
    check("crop grows with additional dimension rows",
          n > 7 and big["crop_box"]["max_y"] > crop["max_y"]
          and big["crop_box"]["max_y"] > big["extents"]["max_y"] + pd.cumulative_dim_offset(n - 1),
          (n, big["crop_box"]))

    fit = pd.plan_viewport_fit(plan, 594.0, 420.0)
    left, bottom, right, top = pd.sheet_drawing_area(594.0, 420.0)
    cx, cy = fit["center"]
    w, h = fit["size"]
    check("BD-1 stays at 1:25 and fits an A2 sheet",
          fit["fits"] and fit["scale"] == 25 and fit["warning"] is None
          and cx - w / 2.0 >= left - 0.01 and cx + w / 2.0 <= right + 0.01
          and cy - h / 2.0 >= bottom - 0.01 and cy + h / 2.0 <= top + 0.01, fit)

    small = pd.plan_viewport_fit(plan, 260.0, 160.0)
    check("viewport is scaled down on a smaller sheet and warns",
          small["fits"] and small["scale"] > 25 and "scale changed" in (small["warning"] or ""),
          small)
    left, bottom, right, top = pd.sheet_drawing_area(260.0, 160.0)
    cx, cy = small["center"]
    w, h = small["size"]
    check("rescaled viewport is inside the smaller sheet drawing area",
          cx - w / 2.0 >= left - 0.01 and cx + w / 2.0 <= right + 0.01
          and cy - h / 2.0 >= bottom - 0.01 and cy + h / 2.0 <= top + 0.01, small)
    tiny = pd.plan_viewport_fit(plan, 20.0, 10.0)
    check("viewport that cannot fit warns",
          not tiny["fits"] and "does not fit" in (tiny["warning"] or ""), tiny)

    class Storage(object):
        def ToString(self):
            return "String"

    class Param(object):
        IsReadOnly = False
        StorageType = Storage()
        def __init__(self, result):
            self.result = result
        def Set(self, value):
            if isinstance(self.result, Exception):
                raise self.result
            return self.result

    class Elem(object):
        def __init__(self, p):
            self.p = p
        def LookupParameter(self, name):
            return self.p

    warns = []
    ok = pd._set_param_if_writable(Elem(Param(False)), "Project Number", "0001", warns)
    check("Parameter.Set returning false warns",
          not ok and len(warns) == 1 and "returned false" in warns[0], warns)
    warns = []
    ok = pd._set_param_if_writable(Elem(Param(True)), "Project Number", "0001", warns)
    check("successful parameter write has no warning", ok and warns == [], warns)
    warns = []
    pd._set_param_if_writable(Elem(Param(NetError("write failed"))), "Project Number", "0001", warns)
    check("parameter write exception text is reported",
          len(warns) == 1 and "write failed" in warns[0], warns)

    class P(object):
        def DistanceTo(self, other):
            return 1.0

    class Curve(object):
        Reference = None

    class Refs(object):
        Size = 0
        def Append(self, ref):
            self.Size += 1

    class Line(object):
        @staticmethod
        def CreateBound(a, b):
            return object()

    class Create(object):
        def NewDetailCurve(self, view, line):
            dc = types_namespace()
            dc.GeometryCurve = Curve()
            return dc
        def NewDimension(self, view, line, refs):
            raise NetError("Revit dimension error")

    def types_namespace():
        return type("NS", (object,), {})()

    db = types.ModuleType("Autodesk.Revit.DB")
    db.Line = Line
    db.ReferenceArray = Refs
    names = ("Autodesk", "Autodesk.Revit", "Autodesk.Revit.DB")
    saved = dict((name, sys.modules.get(name)) for name in names)
    try:
        sys.modules["Autodesk"] = types.ModuleType("Autodesk")
        sys.modules["Autodesk.Revit"] = types.ModuleType("Autodesk.Revit")
        sys.modules["Autodesk.Revit.DB"] = db
        doc = types_namespace()
        doc.Create = Create()
        raised = ""
        try:
            pd._add_detail_line_dim(doc, object(), [(P(), P()), (P(), P())], P(), P(),
                                    [], "Overall length dimension")
        except RuntimeError as ex:
            raised = str(ex)
        check("NewDimension exception raises an error instead of skipping the dimension",
              "Overall length dimension not created" in raised and "Revit dimension error" in raised,
              raised)
    finally:
        for name in names:
            if saved[name] is None:
                sys.modules.pop(name, None)
            else:
                sys.modules[name] = saved[name]


if __name__ == "__main__":
    test_bd1_plan()
    test_open_point_options()
    test_spacing_check()
    test_drawn_by_and_compat()
    test_qa1_fixes()
    test_qa2_fixes()
    print("\nFAILURES: {}".format(len(FAILURES)))
    sys.exit(1 if FAILURES else 0)
