# -*- coding: utf-8 -*-
"""Panel fabrication shop drawing planner (pure Python) and Revit builder.

Split cleanly into two layers:
  1. Pure-Python planning layer (no Revit imports): takes panel members and
     returns a deterministic drawing plan (overall dims, web-referenced stud
     dims, horizontal blocking dims, label-only tags, top-left schedule with
     member and total weights, sheet/view names, formatted Drawn-by text, and
     spacing warnings). Unit-tested on the box under Python 2.7 and Python 3.
  2. Thin Revit layer (Autodesk.Revit.DB imported lazily inside functions):
     turns the plan into a Revit elevation view, dimensions, tags, drafting
     schedule, and ViewSheet on the loaded UniQube / Eurocon title block
     inside a single TransactionGroup that rolls back completely on error.

IronPython 2.7 compatible for Revit 2025 and Revit 2026.
"""
from __future__ import print_function

import math
import re

import uniqube_cnc_preview as preview
from uniqube_text import as_unicode, exception_text

FT_TO_MM = 304.8
MM_TO_FT = 1.0 / 304.8
STEEL_DENSITY_KG_M3 = 7850.0

# ---------------------------------------------------------------------------
# Configurable settings
# ---------------------------------------------------------------------------

# Confirmed by Dinesh (Dec 31, 2026): how vertical studs are dimensioned from the
# panel start point.
#   "positions" -> cumulative distance from panel start (X = 0) to each stud web
#   "lengths"   -> each stud's own cut length
STUD_DIM_MODE = "positions"

# Confirmed by Dinesh (Dec 31, 2026): drop the panel prefix (e.g. "BD1-") from
# member tags so tags display "E1", "E2", "S1".."S6", "TBOT1", "TTOP1".
STRIP_PANEL_PREFIX = True

# Confirmed by Dinesh (Dec 31, 2026): cumulative from the start point.
# Stud position dimension style (only used when STUD_DIM_MODE = "positions").
#   "cumulative" -> one separate dimension per stud, each from the panel start
#                   point to that stud's web, so every printed value is the
#                   cumulative distance from the start (default).
#   "chain"      -> one continuous dimension string; each segment is the gap
#                   between neighbouring references, not the distance from start.
STUD_DIM_STYLE = "cumulative"

# Confirmed by Dinesh (Dec 31, 2026): which title-block / sheet parameter receives
# the panel name (e.g. "BD-1").
#   "Sheet Name"   -> sets Sheet Name; the panel name also appears in the
#                     Elevation view name and title (default)
#   "Project Name" -> legacy option; the project name is now controlled by
#                     PROJECT_NAME below
PANEL_NAME_FIELD = "Sheet Name"

# Confirmed by Dinesh (Dec 31, 2026): project name written to Project
# Information > Project Name. An existing different project name is kept.
PROJECT_NAME = "007"

# Assumption: Dinesh asked for sheet number 1 but did not say how further
# panels are numbered. Each new panel sheet takes the first free positive
# integer: "1", "2", "3", ...
SHEET_NUMBER_START = 1

# Assumption (awaiting Dinesh): minimum allowed centre-to-centre spacing (mm)
# between adjacent vertical studs / end studs.
MIN_STUD_SPACING_MM = preview.MIN_STUD_SPACING_MM  # 100.0 mm

# Loaded title block family name (never calls LoadFamily; stops if missing).
TITLE_BLOCK_FAMILY_NAME = "UniQube Eurocon Title Block"
TITLE_BLOCK_NAME_HINTS = ("UniQube", "Eurocon")

# "Drawn by" overflow fix: the narrow Drawn-by cell on the UniQube / Eurocon
# title block holds ~8 characters before overflowing into the drawing area
# and adjacent Project number cell (e.g. "dineshRKWM9").
MAX_DRAWN_BY_CHARS = 8
DRAWN_BY_MODE = "truncate"  # "truncate" or "wrap"

# Default elevation view scale (1:25 matches Dinesh's ILB-4 template sheet).
DEFAULT_VIEW_SCALE = 25
ELEVATION_CROP_MARGIN_MM = 350.0
STUD_DIM_FIRST_OFFSET_MM = 180.0
STUD_DIM_ROW_SPACING_MM = 120.0
STUD_DIM_REF_EXTENSION_MM = 40.0
VIEW_FIT_SCALES = (25, 30, 40, 50, 75, 100, 125, 150, 200, 250, 500, 1000, 2000)
VIEWPORT_TITLE_ALLOWANCE_MM = 15.0

# Overall dimension offset, measured from the panel edge, so the dimension
# clears the bottom-track and left-hand member tags.
OVERALL_DIM_OFFSET_MM = 340.0

# Estimated paper sizes used to stagger nearby member tags.
TAG_CHAR_WIDTH_PAPER_MM = 2.0
TAG_HEIGHT_PAPER_MM = 4.0
TAG_TIER_STEP_PAPER_MM = 5.0
# Three tiers first; dense clusters may use further tiers.
TAG_TIERS = (0, 1, -1, 2, -2, 3, -3, 4, -4, 5, -5)

# Annotation categories hidden in the new elevation view only.
HIDDEN_ELEVATION_CATEGORIES = (
    ("OST_Levels", "Levels"),
    ("OST_Grids", "Grids"),
    ("OST_Sections", "Sections"),
    ("OST_Callouts", "Callouts"),
    ("OST_Elevations", "Elevations"),
)

VERTICAL_STUD_ROLES = ("EV", "SV", "SW", "CR", "SD")
BLOCKING_ROLES = ("HB", "NOGGIN", "BLOCKING", "SBW", "HDW", "HDD")
TRACK_ROLES = ("TBOT", "TTOP", "BOTTOMCHORD", "TOPCHORD")

_SSMA_RE = re.compile(
    r"^\s*(\d{3,4})\s*([A-Za-z]+)\s*(\d{3})\s*-\s*(\d+(?:\.\d+)?)"
)
_METRIC_C_RE = re.compile(
    r"^\s*[CcUu]\s*(\d+(?:\.\d+)?)\s*[-xX]\s*(\d+(?:\.\d+)?)\s*[-xX]\s*(\d+(?:\.\d+)?)"
)
_STRAP_RE = re.compile(
    r"^\s*FS\s*(\d+(?:\.\d+)?)\s*[xX]\s*(\d+(?:\.\d+)?)"
)
_AUTODESK_SUFFIX_RE = re.compile(r"^([a-z][a-z._-]{1,})([A-Z0-9]{3,})$")


# ---------------------------------------------------------------------------
# Revit 2025 / 2026 compatibility helper
# ---------------------------------------------------------------------------
def elem_id_int(element_id):
    """Return an ElementId as an int on both Revit 2025 and Revit 2026.

    Revit 2026 removed ElementId.IntegerValue in favour of ElementId.Value.
    """
    if element_id is None:
        return -1
    if hasattr(element_id, "Value"):
        return int(element_id.Value)
    return int(element_id.IntegerValue)


# ---------------------------------------------------------------------------
# Layer A: Pure-Python planning layer (no Revit imports)
# ---------------------------------------------------------------------------
def format_drawn_by(raw_value, max_chars=None, mode=None):
    """Fit a drafter name cleanly inside the narrow title-block Drawn-by cell.

    Handles domain prefixes (e.g. "MH\\dinesh" -> "dinesh"), Autodesk account
    suffixes (e.g. "dineshRKWM9" -> "dinesh" in truncate mode), and general
    long strings via truncation or two-line wrapping.
    """
    limit = MAX_DRAWN_BY_CHARS if max_chars is None else int(max_chars)
    if limit < 1:
        limit = 1
    chosen_mode = (DRAWN_BY_MODE if mode is None else mode) or "truncate"
    chosen_mode = chosen_mode.strip().lower()

    text = u"" if raw_value is None else u"{}".format(raw_value)
    text = text.replace(u"\r\n", u" ").replace(u"\r", u" ").replace(u"\n", u" ").strip()
    if not text:
        return u""

    # Strip Windows domain prefix like "MH\rakesh".
    if u"\\\\" in text:
        text = text.split(u"\\\\")[-1].strip()
    if u"\\" in text:
        text = text.split(u"\\")[-1].strip()

    if len(text) <= limit:
        return text

    if chosen_mode == "wrap":
        first = text[:limit]
        second = text[limit:limit * 2]
        return first + u"\n" + second if second else first

    # Truncate mode: if it looks like an Autodesk username + alphanumeric suffix
    # (e.g. "dineshRKWM9"), keep the clean base handle when it fits.
    m = _AUTODESK_SUFFIX_RE.match(text)
    if m and len(m.group(1)) <= limit:
        return m.group(1)

    return text[:limit]


def _compact_token(text):
    return re.sub(r"[^A-Za-z0-9]+", "", as_unicode(text or u"")).upper()


def format_member_tag(label, panel_name="", strip_prefix=None):
    """Format a member label for drawing tags.

    When strip_prefix is True, removes leading panel prefixes such as
    "BD1-S1" -> "S1", "BD-1-E1" -> "E1", "BD1_TTOP1" -> "TTOP1".
    """
    raw = (u"" if label is None else u"{}".format(label)).strip()
    if not raw:
        return u""
    do_strip = STRIP_PANEL_PREFIX if strip_prefix is None else bool(strip_prefix)
    if not do_strip:
        return raw

    candidates = []
    if panel_name:
        clean_panel = u"{}".format(panel_name).strip()
        if clean_panel:
            candidates.append(clean_panel)
        compact = _compact_token(clean_panel)
        if compact and compact not in candidates:
            candidates.append(compact)

    upper_raw = raw.upper()
    for prefix in candidates:
        upper_pref = prefix.upper()
        for sep in (u"-", u"_", u" ", u":"):
            token = upper_pref + sep
            if upper_raw.startswith(token) and len(raw) > len(token):
                return raw[len(token):].strip()

    # Fallback: if no panel_name was given, strip a generic "<PANEL>-" prefix
    # when the remainder looks like a member label (starts with a letter).
    if not panel_name and u"-" in raw:
        head, tail = raw.split(u"-", 1)
        if head and tail and tail[0].isalpha():
            return tail.strip()

    return raw


def estimate_weight_per_m_kg(section, role=""):
    """Estimate linear steel weight (kg/m) from a CFS section designation.

    Supports SSMA stud/track designations (e.g. "362S162-54(50)",
    "600S162-54(50)", "362T125-54"), metric C sections ("C92-41-1.2"),
    and BIMSF flat straps ("FS100x1.5"). Returns (kg_per_m, recognized).
    """
    sec = (section or "").strip()
    if not sec:
        return 0.0, False

    m = _SSMA_RE.match(sec)
    if m:
        web_mm = int(m.group(1)) / 100.0 * 25.4
        kind = m.group(2).upper()
        flange_mm = int(m.group(3)) / 100.0 * 25.4
        mil = float(m.group(4))
        thickness_mm = mil / 1000.0 * 25.4
        # Tracks ("T") have no lip return; studs ("S") have standard 0.5 in lip.
        role_upper = (role or "").upper()
        has_lip = (kind != "T") and (role_upper not in ("TBOT", "TTOP"))
        lip_mm = 12.7 if has_lip else 0.0
        developed_mm = web_mm + 2.0 * flange_mm + 2.0 * lip_mm
        area_mm2 = developed_mm * thickness_mm
        return area_mm2 * 1e-6 * STEEL_DENSITY_KG_M3, True

    m = _METRIC_C_RE.match(sec)
    if m:
        web_mm = float(m.group(1))
        flange_mm = float(m.group(2))
        thickness_mm = float(m.group(3))
        lip_mm = 10.0 if sec[0].upper() == "C" else 0.0
        developed_mm = web_mm + 2.0 * flange_mm + 2.0 * lip_mm
        area_mm2 = developed_mm * thickness_mm
        return area_mm2 * 1e-6 * STEEL_DENSITY_KG_M3, True

    m = _STRAP_RE.match(sec)
    if m:
        width_mm = float(m.group(1))
        thickness_mm = float(m.group(2))
        area_mm2 = width_mm * thickness_mm
        return area_mm2 * 1e-6 * STEEL_DENSITY_KG_M3, True

    return 0.0, False


def _normalize_member(raw, index):
    """Normalize a member dict into a consistent internal record."""
    x0 = float(raw["x0"])
    y0 = float(raw["y0"])
    x1 = float(raw["x1"])
    y1 = float(raw["y1"])
    dx = x1 - x0
    dy = y1 - y0
    span = math.hypot(dx, dy)
    ux, uy = (dx / span, dy / span) if span > 1e-6 else (1.0, 0.0)
    length = float(raw["length"]) if raw.get("length") is not None else span

    section = (raw.get("section") or "").strip()
    role = (raw.get("role") or "").strip()
    orient = (raw.get("orient") or "NORMAL").strip().upper()
    if orient not in ("NORMAL", "INVERTED"):
        orient = "NORMAL"

    if raw.get("flange") is not None and float(raw["flange"]) > 0.0:
        flange = float(raw["flange"])
        flange_assumed = False
    else:
        flange, flange_assumed = preview.flange_width_mm(section)

    depth = float(raw.get("depth") or 0.0)
    label = (u"" if raw.get("label") is None else u"{}".format(raw.get("label"))).strip()
    if not label:
        label = u"M{}".format(index + 1)

    return {
        "index": index,
        "row": raw.get("row", index + 1),
        "id": raw.get("id"),
        "label": label,
        "section": section,
        "role": role,
        "orient": orient,
        "length": length,
        "span": span,
        "x0": x0,
        "y0": y0,
        "x1": x1,
        "y1": y1,
        "ux": ux,
        "uy": uy,
        "nx": -uy,
        "ny": ux,
        "open_sign": -1 if orient == "INVERTED" else 1,
        "flange": flange,
        "flange_assumed": flange_assumed,
        "depth": depth,
        "weight_kg": raw.get("weight_kg"),
        "weight_per_m_kg": raw.get("weight_per_m_kg"),
    }


def stud_web_x(member):
    """X coordinate (mm) of a vertical member's web (closed) face.

    Uses the exact same convention as uniqube_cnc_preview.web_edge():
      - Positive sideways offset is the lip (open) side.
      - Web side is at offset = -flange / 2.0.
    """
    p0, p1 = preview.web_edge(member)
    return 0.5 * (p0[0] + p1[0])


def _panel_bounds(members):
    """Outer panel extents (min_x, min_y, max_x, max_y) in mm."""
    if not members:
        return 0.0, 0.0, 0.0, 0.0
    xs = []
    ys = []
    for m in members:
        for px, py in preview.outline(m):
            xs.append(px)
            ys.append(py)
    return min(xs), min(ys), max(xs), max(ys)


def _is_vertical_stud(member):
    role = (member.get("role") or "").upper()
    if role not in VERTICAL_STUD_ROLES:
        return False
    if preview.is_flat_strap(member):
        return False
    return abs(member["ux"]) < 0.2 and abs(member["uy"]) > 0.8


def _is_horizontal_blocking(member):
    role = (member.get("role") or "").upper()
    if role in TRACK_ROLES:
        return False
    if preview.is_flat_strap(member):
        return False
    is_horiz = abs(member["uy"]) < 0.2 and abs(member["ux"]) > 0.8
    if not is_horiz:
        return False
    if role in BLOCKING_ROLES:
        return True
    # Any non-track horizontal infill framing member counts as blocking.
    return role not in VERTICAL_STUD_ROLES


def _member_weight_kg(member):
    """Return (weight_kg, estimated_flag, known_flag, warning_or_None).

    known_flag is False when neither Revit data nor the section name gives a
    weight; such members are shown as "n/a" on the sheet, never "0.00".
    """
    if member.get("weight_kg") is not None:
        return round(float(member["weight_kg"]), 3), False, True, None
    if member.get("weight_per_m_kg") is not None:
        w = float(member["weight_per_m_kg"]) * (member["length"] / 1000.0)
        return round(w, 3), False, True, None
    kg_m, ok = estimate_weight_per_m_kg(member.get("section"), member.get("role"))
    if ok:
        w = kg_m * (member["length"] / 1000.0)
        return round(w, 3), True, True, None
    return 0.0, False, False, u"{}: weight unknown for section '{}'".format(
        member["label"], member.get("section") or ""
    )


def format_weight_cell(weight_kg, estimated, known):
    """Schedule weight cell text: '12.34', '12.34 kg (est.)' or 'n/a'."""
    if not known:
        return u"n/a"
    if estimated:
        return u"{:.2f} kg (est.)".format(weight_kg)
    return u"{:.2f}".format(weight_kg)


def format_total_weight(total_kg, any_estimated, any_unknown, known_count):
    """Total weight text; says when it includes estimates or unknown members."""
    if known_count <= 0:
        return u"n/a"
    text = u"{:.2f} kg".format(total_kg)
    notes = []
    if any_estimated:
        notes.append(u"incl. est.")
    if any_unknown:
        notes.append(u"excl. n/a members")
    if notes:
        text += u" (" + u"; ".join(notes) + u")"
    return text


def plan_stud_dimension_runs(stud_dims, start_x, style):
    """Dimension runs for stud positions.

    cumulative: one run per stud, [start, stud web] -> value = distance from start.
    chain:      one run holding every reference in order -> segments between
                neighbouring references.
    """
    xs = []
    for sd in stud_dims:
        wx = sd["to_x"]
        if abs(wx - start_x) < 0.5:
            continue
        xs.append(wx)
    xs = sorted(set_unique(xs))
    if not xs:
        return []
    if style == "chain":
        refs = [round(start_x, 2)] + [round(x, 2) for x in xs]
        return [{
            "style": "chain",
            "refs": refs,
            "values_mm": [round(refs[i + 1] - refs[i], 2) for i in range(len(refs) - 1)],
        }]
    runs = []
    for x in xs:
        runs.append({
            "style": "cumulative",
            "refs": [round(start_x, 2), round(x, 2)],
            "values_mm": [round(x - start_x, 2)],
        })
    return runs


def set_unique(values):
    out = []
    for v in values:
        if not any(abs(v - o) < 0.5 for o in out):
            out.append(v)
    return out


def plan_blocking_span_dims(blocking_dims):
    """Horizontal span dimension for each blocking member (x0 -> x1)."""
    spans = []
    for bd in blocking_dims:
        if abs(bd["x1"] - bd["x0"]) < 0.5:
            continue
        spans.append({
            "member_id": bd["member_id"],
            "tag": bd["tag"],
            "x0": bd["x0"],
            "x1": bd["x1"],
            "y_mm": bd["y_mm"],
            "value_mm": round(bd["x1"] - bd["x0"], 2),
        })
    return spans


def cumulative_dim_offset(index):
    """Distance (mm) above the panel top of cumulative dimension row index."""
    return STUD_DIM_FIRST_OFFSET_MM + index * STUD_DIM_ROW_SPACING_MM


def plan_elevation_crop(min_x, min_y, max_x, max_y, stud_runs, margin=ELEVATION_CROP_MARGIN_MM,
                        tags=None, scale=DEFAULT_VIEW_SCALE):
    """Crop box containing the panel and every stacked cumulative dimension."""
    top = margin
    cumulative = [r for r in (stud_runs or []) if r.get("style") == "cumulative"]
    if cumulative:
        outermost = cumulative_dim_offset(len(cumulative) - 1) + STUD_DIM_REF_EXTENSION_MM
        top = max(margin, outermost + margin)
    overall = max(margin, OVERALL_DIM_OFFSET_MM + 150.0)
    left = overall
    bottom = overall
    right = margin
    for tag in tags or []:
        if not tag.get("tag"):
            continue
        w, h = tag_size_mm(tag["tag"], scale)
        left = max(left, min_x - tag["anchor_x"] + w / 2.0 + h)
        right = max(right, tag["anchor_x"] + w / 2.0 - max_x + h)
    return {
        "min_x": round(min_x - left, 2),
        "min_y": round(min_y - bottom, 2),
        "max_x": round(max_x + right, 2),
        "max_y": round(max_y + top, 2),
    }


def _clamp_center(center, low, high, size_low, size_high):
    if center - size_low < low:
        return low + size_low
    if center + size_high > high:
        return high - size_high
    return center


def sheet_drawing_area(sheet_w, sheet_h):
    """Usable drawing area (left, bottom, right, top) in sheet mm, relative
    to the sheet's lower-left corner. The right side is the title block."""
    return (0.04 * sheet_w, 0.04 * sheet_h, 0.79 * sheet_w, 0.96 * sheet_h)


def plan_viewport_fit(plan, sheet_w, sheet_h, actual_size=None, current_scale=None):
    """Choose a scale and centre (sheet mm, relative to sheet origin) so the
    elevation viewport stays inside the sheet's drawing area.

    actual_size, if given, is the measured viewport (width, height) on paper
    at current_scale.
    """
    crop = plan["crop_box"]
    model_w = crop["max_x"] - crop["min_x"]
    model_h = crop["max_y"] - crop["min_y"]
    start = int(current_scale or plan["settings"]["view_scale"])
    left, bottom, right, top = sheet_drawing_area(sheet_w, sheet_h)
    avail_w = max(0.0, right - left)
    avail_h = max(0.0, top - bottom - VIEWPORT_TITLE_ALLOWANCE_MM)
    pref_x = sheet_w * 0.78 * 0.56
    pref_y = sheet_h * 0.45

    def size_at(scale):
        w = model_w / float(scale)
        h = model_h / float(scale)
        if actual_size is not None:
            # Measured excess over the crop (annotation) is mostly paper size.
            extra_w = max(0.0, actual_size[0] - model_w / float(start))
            extra_h = max(0.0, actual_size[1] - model_h / float(start))
            w = max(w, model_w / float(scale) + extra_w)
            h = max(h, model_h / float(scale) + extra_h)
        return w, h

    def fits(scale):
        w, h = size_at(scale)
        return w <= avail_w + 1e-6 and h <= avail_h + 1e-6

    chosen = start
    if not fits(start):
        chosen = None
        for candidate in VIEW_FIT_SCALES:
            if candidate > start and fits(candidate):
                chosen = candidate
                break
    found = chosen is not None
    if not found:
        chosen = max([start] + list(VIEW_FIT_SCALES))

    w, h = size_at(chosen)
    cx = pref_x
    cy = pref_y
    if found:
        cx = _clamp_center(pref_x, left, right, w / 2.0, w / 2.0)
        cy = _clamp_center(pref_y, bottom + VIEWPORT_TITLE_ALLOWANCE_MM, top,
                           h / 2.0, h / 2.0)
    warning = None
    if not found:
        warning = ("Elevation viewport does not fit on the sheet even at 1:{}, "
                   "check the sheet layout.".format(chosen))
    elif chosen != int(plan["settings"]["view_scale"]) or chosen != start:
        warning = ("Elevation scale changed from 1:{} to 1:{} to fit the sheet."
                   .format(int(plan["settings"]["view_scale"]), chosen))
    return {
        "scale": chosen,
        "center": (cx, cy),
        "size": (w, h),
        "fits": found,
        "warning": warning,
    }


def plan_sheet_number(existing_numbers, preferred=None):
    """Return a unique plain integer sheet number and an optional warning.

    Starts at SHEET_NUMBER_START (or an explicit positive integer preferred
    number) and takes the first free integer. Existing sheets are never renamed.
    """
    used = set()
    for number in existing_numbers or []:
        if number is not None:
            used.add(as_unicode(number).strip())
    start = SHEET_NUMBER_START
    if preferred is not None:
        text = as_unicode(preferred).strip()
        if not re.match(r"^[1-9][0-9]*$", text):
            raise ValueError("Sheet number must be a positive integer: {}".format(text))
        start = int(text)
    number = start
    while as_unicode(u"{}".format(number)) in used:
        number += 1
    warning = None
    if number != start:
        warning = u"Sheet number {} is already used; new sheet uses {}.".format(
            start, number)
    return {"sheet_number": u"{}".format(number), "warning": warning}


def plan_project_name(current, desired=None):
    """Decide whether Project Information > Project Name may be written."""
    target = as_unicode(PROJECT_NAME if desired is None else desired).strip()
    current_text = as_unicode(current).strip()
    if not target:
        return {"write": False, "value": current_text, "warning": None}
    if not current_text or current_text == target:
        return {"write": True, "value": target, "warning": None}
    return {
        "write": False,
        "value": current_text,
        "warning": (u"Project Name is '{}'; left unchanged instead of writing '{}', "
                    u"because it appears on every sheet.".format(current_text, target)),
    }


def tag_size_mm(text, scale):
    """Estimated model size (width, height) of a horizontal member tag."""
    count = max(1, len(as_unicode(text)))
    return (count * TAG_CHAR_WIDTH_PAPER_MM * float(scale),
            TAG_HEIGHT_PAPER_MM * float(scale))


def _tag_overlap(a, b, scale):
    aw, ah = tag_size_mm(a["tag"], scale)
    bw, bh = tag_size_mm(b["tag"], scale)
    # Member tags are centred on their anchor.
    distance = abs(a["anchor_x"] - b["anchor_x"])
    horizontal = distance < (aw + bw) / 2.0
    vertical = abs(a["anchor_y"] - b["anchor_y"]) < (ah + bh) / 2.0
    return vertical and horizontal


def plan_tag_positions(tags, scale, bounds=None):
    """Stagger colliding tags vertically. Keeps input order.

    When bounds are given, tags at the panel's left and right edges are moved
    inward so they do not run into the outer dimension lines.
    """
    result = [dict(t) for t in tags]
    step = TAG_TIER_STEP_PAPER_MM * float(scale)
    order = sorted(range(len(result)),
                   key=lambda i: (result[i]["anchor_x"], -result[i]["anchor_y"], i))
    placed = []
    unresolved = []
    for i in order:
        tag = result[i]
        tag["tier"] = 0
        if not tag.get("tag"):
            continue
        original_x = tag.get("base_x", tag["anchor_x"])
        original_y = tag.get("base_y", tag["anchor_y"])
        tag["base_x"] = original_x
        tag["base_y"] = original_y
        tag["anchor_x"] = original_x
        if bounds is not None:
            w, h = tag_size_mm(tag["tag"], scale)
            lo = bounds[0] + w / 2.0 + h / 2.0
            hi = bounds[1] - w / 2.0 - h / 2.0
            if lo <= hi:
                tag["anchor_x"] = round(min(max(original_x, lo), hi), 2)
        best = None
        for tier in TAG_TIERS:
            candidate = dict(tag)
            candidate["anchor_y"] = round(original_y + tier * step, 2)
            candidate["tier"] = tier
            hits = sum(1 for other in placed if _tag_overlap(candidate, other, scale))
            if best is None or hits < best[0]:
                best = (hits, candidate)
            if hits == 0:
                break
        result[i] = best[1]
        placed.append(best[1])
        if best[0]:
            unresolved.append(best[1]["tag"])
    return result, unresolved


def plan_panel_drawing(
    panel_name,
    members,
    job_name="",
    drawn_by="",
    project_number="",
    sheet_number=None,
    stud_dim_mode=None,
    stud_dim_style=None,
    strip_panel_prefix=None,
    panel_name_field=None,
    min_stud_spacing_mm=None,
    view_scale=None,
    crop_margin_mm=None,
    drawn_by_max_chars=None,
    drawn_by_mode=None,
    existing_sheet_numbers=None,
):
    """Build a complete, Revit-independent fabrication shop drawing plan.

    Parameters
    ----------
    panel_name : str
        Panel identifier, e.g. "BD-1".
    members : list of dict
        Member records (from uniqube_cnc_export.build_member_records,
        uniqube_cnc_preview.parse_program, or synthetic test dicts).
    """
    clean_panel = (u"" if panel_name is None else u"{}".format(panel_name)).strip() or u"PANEL"
    dim_mode = (STUD_DIM_MODE if stud_dim_mode is None else stud_dim_mode).strip().lower()
    if dim_mode not in ("positions", "lengths"):
        raise ValueError("Unsupported STUD_DIM_MODE: {}".format(dim_mode))

    dim_style = (STUD_DIM_STYLE if stud_dim_style is None else stud_dim_style).strip().lower()
    if dim_style not in ("cumulative", "chain"):
        raise ValueError("Unsupported STUD_DIM_STYLE: {}".format(dim_style))
    do_strip = STRIP_PANEL_PREFIX if strip_panel_prefix is None else bool(strip_panel_prefix)
    name_field = PANEL_NAME_FIELD if panel_name_field is None else panel_name_field
    min_spacing = (
        MIN_STUD_SPACING_MM if min_stud_spacing_mm is None else float(min_stud_spacing_mm)
    )
    scale = DEFAULT_VIEW_SCALE if view_scale is None else int(view_scale)
    margin = (
        ELEVATION_CROP_MARGIN_MM if crop_margin_mm is None else float(crop_margin_mm)
    )
    db_max = MAX_DRAWN_BY_CHARS if drawn_by_max_chars is None else int(drawn_by_max_chars)
    db_mode = DRAWN_BY_MODE if drawn_by_mode is None else drawn_by_mode

    norm = [_normalize_member(m, idx) for idx, m in enumerate(members or [])]
    if not norm:
        raise ValueError("Panel '{}' has no members to draw".format(clean_panel))

    min_x, min_y, max_x, max_y = _panel_bounds(norm)
    width_mm = round(max_x - min_x, 2)
    height_mm = round(max_y - min_y, 2)

    # 1. Overall panel length and height dimensions
    overall_dims = [
        {
            "kind": "overall_length",
            "start": (round(min_x, 2), round(min_y, 2)),
            "end": (round(max_x, 2), round(min_y, 2)),
            "value_mm": width_mm,
            "label": preview.fmt_overall(width_mm),
        },
        {
            "kind": "overall_height",
            "start": (round(min_x, 2), round(min_y, 2)),
            "end": (round(min_x, 2), round(max_y, 2)),
            "value_mm": height_mm,
            "label": preview.fmt_overall(height_mm),
        },
    ]

    # 2. Vertical stud dimensions — referenced to the stud WEB face only
    studs = [m for m in norm if _is_vertical_stud(m)]
    studs.sort(key=lambda m: (stud_web_x(m), m["row"]))
    stud_dims = []
    for m in studs:
        wx = stud_web_x(m)
        tag = format_member_tag(m["label"], clean_panel, strip_prefix=do_strip)
        pos_from_start = round(wx - min_x, 2)
        if abs(pos_from_start) < 0.05:
            pos_from_start = 0.0
        if dim_mode == "positions":
            stud_dims.append({
                "kind": "stud_position",
                "mode": "positions",
                "reference": "web",
                "member_id": m["id"],
                "label": m["label"],
                "tag": tag,
                "from_x": round(min_x, 2),
                "to_x": round(wx, 2),
                "value_mm": pos_from_start,
            })
        else:
            stud_dims.append({
                "kind": "stud_length",
                "mode": "lengths",
                "reference": "web",
                "member_id": m["id"],
                "label": m["label"],
                "tag": tag,
                "x": round(wx, 2),
                "y0": round(min(m["y0"], m["y1"]), 2),
                "y1": round(max(m["y0"], m["y1"]), 2),
                "value_mm": round(m["length"], 2),
            })

    # 3. Horizontal blocking dimensions (height from panel bottom + span)
    blockings = [m for m in norm if _is_horizontal_blocking(m)]
    blockings.sort(key=lambda m: (0.5 * (m["y0"] + m["y1"]), min(m["x0"], m["x1"])))
    blocking_dims = []
    for m in blockings:
        yc = 0.5 * (m["y0"] + m["y1"])
        x_lo = min(m["x0"], m["x1"])
        x_hi = max(m["x0"], m["x1"])
        tag = format_member_tag(m["label"], clean_panel, strip_prefix=do_strip)
        blocking_dims.append({
            "kind": "blocking",
            "member_id": m["id"],
            "label": m["label"],
            "tag": tag,
            "y_mm": round(yc, 2),
            "height_from_bottom_mm": round(yc - min_y, 2),
            "x0": round(x_lo, 2),
            "x1": round(x_hi, 2),
            "length_mm": round(m["length"], 2),
        })

    stud_dimension_runs = []
    if dim_mode == "positions":
        stud_dimension_runs = plan_stud_dimension_runs(stud_dims, min_x, dim_style)
    blocking_span_dims = plan_blocking_span_dims(blocking_dims)

    # 4. Member tags (label only when STRIP_PANEL_PREFIX is True)
    tags = []
    for m in norm:
        tag = format_member_tag(m["label"], clean_panel, strip_prefix=do_strip)
        mx = 0.5 * (m["x0"] + m["x1"])
        my = 0.5 * (m["y0"] + m["y1"])
        angle_deg = round(math.degrees(math.atan2(m["uy"], m["ux"])), 1)
        tags.append({
            "member_id": m["id"],
            "label": m["label"],
            "tag": tag,
            "role": m["role"],
            "anchor_x": round(mx, 2),
            "anchor_y": round(my, 2),
            "angle_deg": angle_deg,
        })

    # 5. Member schedule (top-left of sheet): label, length, weight, total weight
    schedule_rows = []
    warnings = []
    tags, unresolved_tags = plan_tag_positions(tags, scale, (min_x, max_x))
    if unresolved_tags:
        warnings.append(u"Member tags may still overlap after staggering: {}".format(
            u", ".join(unresolved_tags)))
    total_length_mm = 0.0
    total_weight_kg = 0.0
    any_estimated = False
    any_unknown = False
    known_count = 0
    for m in norm:
        tag = format_member_tag(m["label"], clean_panel, strip_prefix=do_strip)
        wt_kg, estimated, known, wt_warn = _member_weight_kg(m)
        if estimated:
            any_estimated = True
        if known:
            known_count += 1
        else:
            any_unknown = True
        if wt_warn:
            warnings.append(wt_warn)
        length_r = round(m["length"], 2)
        total_length_mm += length_r
        total_weight_kg += wt_kg
        schedule_rows.append({
            "member_id": m["id"],
            "label": m["label"],
            "tag": tag,
            "role": m["role"],
            "section": m["section"],
            "length_mm": length_r,
            "weight_kg": round(wt_kg, 2),
            "weight_estimated": estimated,
            "weight_known": known,
            "weight_text": format_weight_cell(round(wt_kg, 2), estimated, known),
        })

    schedule = {
        "placement": "top_left",
        "columns": ["Label", "Length (mm)", "Weight (kg)"],
        "rows": schedule_rows,
        "total_length_mm": round(total_length_mm, 2),
        "total_weight_kg": round(total_weight_kg, 2),
        "any_weight_estimated": any_estimated,
        "any_weight_unknown": any_unknown,
        "total_weight_text": format_total_weight(
            round(total_weight_kg, 2), any_estimated, any_unknown, known_count
        ),
    }

    # 6. Minimum stud-spacing check (reusing uniqube_cnc_preview logic)
    for prob in preview.check_stud_spacing(norm, min_spacing=min_spacing):
        warnings.append(prob["text"])

    # 7. Sheet, view, and title-block metadata (with Drawn-by overflow fix)
    numbering = plan_sheet_number(
        existing_sheet_numbers,
        preferred=None if sheet_number is None else sheet_number,
    )
    resolved_sheet_number = numbering["sheet_number"]
    if numbering["warning"]:
        warnings.append(numbering["warning"])
    resolved_sheet_name = clean_panel
    resolved_view_name = u"Elevation - {}".format(clean_panel)
    formatted_drawn_by = format_drawn_by(drawn_by, max_chars=db_max, mode=db_mode)

    tb_params = {
        "Drawn By": formatted_drawn_by,
        name_field: clean_panel,
    }
    if name_field != "Project Name" and job_name:
        tb_params["Project Name"] = u"{}".format(job_name).strip()
    if project_number:
        tb_params["Project Number"] = u"{}".format(project_number).strip()

    return {
        "panel_name": clean_panel,
        "sheet_number": resolved_sheet_number,
        "sheet_name": resolved_sheet_name,
        "view_name": resolved_view_name,
        "title_block_params": tb_params,
        "drawn_by": formatted_drawn_by,
        "extents": {
            "min_x": round(min_x, 2),
            "min_y": round(min_y, 2),
            "max_x": round(max_x, 2),
            "max_y": round(max_y, 2),
            "width_mm": width_mm,
            "height_mm": height_mm,
        },
        "crop_box": plan_elevation_crop(min_x, min_y, max_x, max_y,
                                        stud_dimension_runs, margin, tags, scale),
        "overall_dims": overall_dims,
        "stud_dims": stud_dims,
        "blocking_dims": blocking_dims,
        "stud_dimension_runs": stud_dimension_runs,
        "blocking_span_dims": blocking_span_dims,
        "tags": tags,
        "schedule": schedule,
        "warnings": warnings,
        "settings": {
            "stud_dim_mode": dim_mode,
            "stud_dim_style": dim_style,
            "strip_panel_prefix": do_strip,
            "panel_name_field": name_field,
            "min_stud_spacing_mm": min_spacing,
            "view_scale": scale,
            "drawn_by_max_chars": db_max,
            "drawn_by_mode": db_mode,
        },
    }


# ---------------------------------------------------------------------------
# Layer B: Thin Revit API layer (lazy Revit imports; never saves/closes doc)
# ---------------------------------------------------------------------------
def _symbol_display_name(symbol):
    fam = ""
    typ = ""
    try:
        fam = (symbol.FamilyName or "").strip()
    except Exception:
        pass
    try:
        from Autodesk.Revit.DB import BuiltInParameter

        p = symbol.get_Parameter(BuiltInParameter.SYMBOL_NAME_PARAM)
        if p and p.HasValue:
            typ = (p.AsString() or "").strip()
        else:
            typ = (getattr(symbol, "Name", None) or "").strip()
    except Exception:
        pass
    if fam and typ:
        return u"{} : {}".format(fam, typ)
    return fam or typ or u"(unnamed)"


def list_loaded_title_blocks(doc):
    """Return display names of all loaded title block FamilySymbols."""
    from Autodesk.Revit.DB import BuiltInCategory, FilteredElementCollector

    symbols = (
        FilteredElementCollector(doc)
        .OfCategory(BuiltInCategory.OST_TitleBlocks)
        .WhereElementIsElementType()
        .ToElements()
    )
    return sorted(_symbol_display_name(s) for s in symbols)


def find_title_block_type(doc, family_name=None, hints=None):
    """Locate a loaded title block FamilySymbol by name. Never loads families."""
    from Autodesk.Revit.DB import BuiltInCategory, FilteredElementCollector

    target = (TITLE_BLOCK_FAMILY_NAME if family_name is None else family_name) or ""
    target_lower = target.strip().lower()
    hint_list = TITLE_BLOCK_NAME_HINTS if hints is None else hints

    symbols = list(
        FilteredElementCollector(doc)
        .OfCategory(BuiltInCategory.OST_TitleBlocks)
        .WhereElementIsElementType()
        .ToElements()
    )
    if not symbols:
        return None

    # 1. Exact match on FamilyName or full "Family : Type" display name.
    for sym in symbols:
        fam = (getattr(sym, "FamilyName", None) or "").strip().lower()
        disp = _symbol_display_name(sym).lower()
        if target_lower and (fam == target_lower or disp == target_lower):
            return sym

    # 2. Substring match on target name.
    if target_lower:
        for sym in symbols:
            disp = _symbol_display_name(sym).lower()
            if target_lower in disp:
                return sym

    # 3. Hint match (e.g. "UniQube", "Eurocon").
    for hint in (hint_list or ()):
        h = (hint or "").strip().lower()
        if not h:
            continue
        for sym in symbols:
            disp = _symbol_display_name(sym).lower()
            if h in disp:
                return sym

    return None


WEIGHT_PARAM_NAME = "Weight"

# Built-in parameters that can carry a structural member's weight. The data
# type decides whether the value is per metre or a total.
BUILTIN_WEIGHT_PARAMS = (
    "STRUCTURAL_SECTION_NOMINAL_WEIGHT",
    "STRUCTURAL_WEIGHT",
    "FABRICATION_PART_WEIGHT",
)


def kg_per_m_from_param(param, is_double=None, data_type=None, is_valid_unit=None,
                        convert_from_internal=None, units=None):
    """Weight per metre (kg/m) from a Revit 'Weight' parameter, else 0.0.

    Same unit conversion as Master Panel List (_kg_per_m): the value is only
    used when its data type is a weight-per-length (kgf/m) or mass-per-length
    (kg/m) spec, and it is converted from Revit internal units. The optional
    callables let this run without Revit in tests.
    """
    if param is None or not getattr(param, "HasValue", False):
        return 0.0
    if is_double is None:
        from Autodesk.Revit.DB import StorageType

        is_double = lambda p: p.StorageType == StorageType.Double
    if not is_double(param):
        return 0.0
    value = param.AsDouble()
    if value <= 0:
        return 0.0
    if (data_type is None or is_valid_unit is None
            or convert_from_internal is None or units is None):
        from Autodesk.Revit.DB import UnitTypeId, UnitUtils

        data_type = lambda p: p.Definition.GetDataType()
        is_valid_unit = UnitUtils.IsValidUnit
        convert_from_internal = UnitUtils.ConvertFromInternalUnits
        units = (UnitTypeId.KilogramsForcePerMeter, UnitTypeId.KilogramsPerMeter)
    try:
        spec = data_type(param)
    except Exception:
        return 0.0
    for unit in units:
        try:
            if is_valid_unit(spec, unit):
                return convert_from_internal(value, unit)
        except Exception:
            pass
    return 0.0


def weight_kg_from_param(param, length_mm, **conv):
    """Member weight in kg from a per-metre or total-mass parameter, else None.

    kg/m and kgf/m are multiplied by length. kg and kgf are already totals.
    Other data types are ignored. Text is accepted only with an explicit unit.
    """
    if param is None or not getattr(param, "HasValue", False):
        return None
    try:
        storage = param.StorageType.ToString()
    except Exception:
        storage = ""
    if storage == "String":
        try:
            text = as_unicode(param.AsString()).strip().lower()
        except Exception:
            return None
        text = text.replace(u" ", u"")
        m = re.match(r"^([0-9]+(?:\.[0-9]+)?)(kgf/m|kg/m|kgf|kg)$", text)
        if not m:
            return None
        value = float(m.group(1))
        if value <= 0:
            return None
        if m.group(2).endswith("/m"):
            return value * float(length_mm) / 1000.0
        return value

    per_m = kg_per_m_from_param(param, **conv)
    if per_m > 0:
        return per_m * float(length_mm) / 1000.0

    total_conv = dict(conv)
    if not conv:
        from Autodesk.Revit.DB import UnitTypeId, UnitUtils

        total_units = (UnitTypeId.Kilograms,
                       getattr(UnitTypeId, "KilogramsForce", UnitTypeId.Kilograms))
        total_conv = dict(
            data_type=lambda p: p.Definition.GetDataType(),
            is_valid_unit=UnitUtils.IsValidUnit,
            convert_from_internal=UnitUtils.ConvertFromInternalUnits,
            units=total_units,
        )
    else:
        total_conv["units"] = total_conv.pop("total_units", ())
        if not total_conv["units"]:
            return None
    total = kg_per_m_from_param(param, **total_conv)
    return total if total > 0 else None


def weight_kg_from_weight_params(instance_param, type_param, length_mm, **conv):
    """Member weight (kg): instance 'Weight' first, then the type's 'Weight'.

    Returns (weight_kg, source) with source 'instance' / 'type', or (None, None).
    """
    weight = weight_kg_from_param(instance_param, length_mm, **conv)
    if weight is not None:
        return weight, "instance"
    weight = weight_kg_from_param(type_param, length_mm, **conv)
    if weight is not None:
        return weight, "type"
    return None, None


def _weight_param_candidates(element, builtin_only=False, builtin=None):
    """Named Weight parameters (including duplicates), or built-in ones."""
    out = []
    if element is None:
        return out
    if not builtin_only:
        try:
            p = element.LookupParameter(WEIGHT_PARAM_NAME)
            if p is not None:
                out.append(p)
        except Exception:
            pass
        try:
            for p in element.GetParameters(WEIGHT_PARAM_NAME):
                if p is not None:
                    out.append(p)
        except Exception:
            pass
        return out
    if builtin is None:
        from Autodesk.Revit.DB import BuiltInParameter
        builtin = BuiltInParameter
    for name in BUILTIN_WEIGHT_PARAMS:
        bip = getattr(builtin, name, None)
        if bip is None:
            continue
        try:
            p = element.get_Parameter(bip)
            if p is not None:
                out.append(p)
        except Exception:
            pass
    return out


def _extract_revit_member_weight_kg(doc, element, length_mm):
    """Member weight (kg) from Revit 'Weight' (instance, then type), else None.

    Named Weight parameters take priority over built-in weight parameters.
    None makes the planner estimate the weight and label it '(est.)'.
    The ambiguous type parameter 'W' is not used.
    """
    try:
        owners = [element]
        et = doc.GetElement(element.GetTypeId())
        if et is None:
            et = getattr(element, "Symbol", None)
        if et is not None:
            owners.append(et)
        for builtin_only in (False, True):
            for owner in owners:
                for p in _weight_param_candidates(owner, builtin_only=builtin_only):
                    try:
                        weight = weight_kg_from_param(p, length_mm)
                    except Exception:
                        weight = None
                    if weight is not None and weight > 0:
                        return weight
    except Exception:
        pass
    return None


def _unique_view_name(doc, base_name):
    from Autodesk.Revit.DB import FilteredElementCollector, View

    existing = set()
    for v in FilteredElementCollector(doc).OfClass(View):
        try:
            existing.add(v.Name)
        except Exception:
            pass
    if base_name not in existing:
        return base_name
    suffix = 2
    while u"{} ({})".format(base_name, suffix) in existing:
        suffix += 1
    return u"{} ({})".format(base_name, suffix)


def _existing_sheet_numbers(doc):
    from Autodesk.Revit.DB import FilteredElementCollector, ViewSheet

    existing = []
    for sheet in FilteredElementCollector(doc).OfClass(ViewSheet):
        existing.append(sheet.SheetNumber)
    return existing


def _local_to_world_xyz(origin, ux, uy, z0_mm, lx_mm, ly_mm, depth_offset_mm=0.0):
    from Autodesk.Revit.DB import XYZ

    ox_ft, oy_ft = origin
    # Out-of-plane normal (right-hand perpendicular to panel X axis in XY plane)
    nx, ny = -uy, ux
    wx = ox_ft + (lx_mm * ux + depth_offset_mm * nx) * MM_TO_FT
    wy = oy_ft + (lx_mm * uy + depth_offset_mm * ny) * MM_TO_FT
    wz = (z0_mm + ly_mm) * MM_TO_FT
    return XYZ(wx, wy, wz)


def _find_view_family_type_id(doc, view_family):
    from Autodesk.Revit.DB import FilteredElementCollector, ViewFamilyType

    for vft in FilteredElementCollector(doc).OfClass(ViewFamilyType):
        try:
            if vft.ViewFamily == view_family:
                return vft.Id
        except Exception:
            pass
    return None


def _default_text_note_type_id(doc):
    from Autodesk.Revit.DB import FilteredElementCollector, TextNoteType

    types = list(FilteredElementCollector(doc).OfClass(TextNoteType))
    if not types:
        raise RuntimeError("No TextNoteType found in the active document.")
    return types[0].Id


def _warn(warnings, text):
    if warnings is not None and text not in warnings:
        warnings.append(text)


def _set_param_if_writable(element, param_name, value, warnings=None):
    """Write a text parameter when it exists. A missing parameter is not a
    failure (parameters are only filled where they exist); an existing
    parameter that is read-only, not text, or rejects the value is reported
    in warnings."""
    if element is None or not param_name or value is None:
        return False
    try:
        p = element.LookupParameter(param_name)
    except Exception as ex:
        _warn(warnings, u"Could not read parameter '{}': {}".format(
            param_name, exception_text(ex)))
        return False
    if p is None:
        return False
    try:
        if p.IsReadOnly:
            _warn(warnings, u"Parameter '{}' is read-only; not written".format(param_name))
            return False
        if p.StorageType.ToString() != "String":
            _warn(warnings, u"Parameter '{}' is not a text parameter; not written".format(
                param_name))
            return False
        result = p.Set(u"{}".format(value))
        if result is not None and not result:
            _warn(warnings, u"Could not write parameter '{}': Revit returned false".format(
                param_name))
            return False
        return True
    except Exception as ex:
        _warn(warnings, u"Could not write parameter '{}': {}".format(
            param_name, exception_text(ex)))
        return False


def _create_elevation_view(doc, plan, origin, ux, uy, z0_mm, max_depth_mm):
    from Autodesk.Revit.DB import (
        BoundingBoxXYZ,
        Transform,
        ViewDetailLevel,
        ViewFamily,
        ViewSection,
        XYZ,
    )

    sec_type_id = _find_view_family_type_id(doc, ViewFamily.Section)
    if sec_type_id is None:
        raise RuntimeError("No Section ViewFamilyType found in the active document.")

    crop = plan["crop_box"]
    mid_x = 0.5 * (crop["min_x"] + crop["max_x"])
    mid_y = 0.5 * (crop["min_y"] + crop["max_y"])
    half_w = 0.5 * (crop["max_x"] - crop["min_x"]) * MM_TO_FT
    half_h = 0.5 * (crop["max_y"] - crop["min_y"]) * MM_TO_FT
    half_d = max(300.0, max_depth_mm * 1.5) * MM_TO_FT

    t = Transform.Identity
    t.Origin = _local_to_world_xyz(origin, ux, uy, z0_mm, mid_x, mid_y, 0.0)
    t.BasisX = XYZ(ux, uy, 0.0)
    t.BasisY = XYZ(0.0, 0.0, 1.0)
    t.BasisZ = XYZ(uy, -ux, 0.0)  # View direction looks at the panel face

    bbox = BoundingBoxXYZ()
    bbox.Transform = t
    bbox.Min = XYZ(-half_w, -half_h, -half_d)
    bbox.Max = XYZ(half_w, half_h, half_d)

    view = ViewSection.CreateSection(doc, sec_type_id, bbox)
    view.Name = _unique_view_name(doc, plan["view_name"])
    view.Scale = plan["settings"]["view_scale"]
    try:
        view.DetailLevel = ViewDetailLevel.Fine
    except Exception:
        pass
    try:
        view.CropBoxActive = True
        view.CropBoxVisible = False
    except Exception:
        pass
    return view


def hide_annotation_categories(doc, view, categories=None, warnings=None):
    """Hide datum and view-marker categories in this new view only."""
    if categories is None:
        from Autodesk.Revit.DB import BuiltInCategory
        categories = BuiltInCategory
    for name, label in HIDDEN_ELEVATION_CATEGORIES:
        try:
            bic = getattr(categories, name)
            cid = None
            try:
                cat = doc.Settings.Categories.get_Item(bic)
                if cat is not None:
                    cid = cat.Id
            except Exception:
                cid = None
            if cid is None:
                from Autodesk.Revit.DB import ElementId
                cid = ElementId(bic)
            if not view.CanCategoryBeHidden(cid):
                _warn(warnings, u"{} cannot be hidden in the new elevation view.".format(label))
                continue
            view.SetCategoryHidden(cid, True)
        except Exception as ex:
            _warn(warnings, u"Could not hide {} in the new elevation view: {}".format(
                label, exception_text(ex)))


def _project_name_parameter(doc):
    info = doc.ProjectInformation
    p = None
    try:
        from Autodesk.Revit.DB import BuiltInParameter
        p = info.get_Parameter(BuiltInParameter.PROJECT_NAME)
    except Exception:
        p = None
    if p is None and info is not None:
        p = info.LookupParameter("Project Name")
    return p


def apply_project_name(param, warnings):
    """Apply PROJECT_NAME to the project-name parameter inside an open
    transaction. Returns the effective project name."""
    if param is None:
        _warn(warnings, u"Project Information has no Project Name parameter; not written.")
        return u""
    try:
        current = param.AsString() if param.HasValue else u""
        decision = plan_project_name(current)
        if not decision["write"]:
            if decision["warning"]:
                _warn(warnings, decision["warning"])
            return decision["value"]
        if param.IsReadOnly:
            _warn(warnings, u"Project Name is read-only; not written.")
            return as_unicode(current)
        result = param.Set(decision["value"])
        if result is None or not result:
            _warn(warnings, u"Could not write Project Name: Revit returned false.")
            return as_unicode(current)
        return decision["value"]
    except Exception as ex:
        _warn(warnings, u"Could not write Project Name: {}".format(exception_text(ex)))
        return u""


def _sync_sheet_project_name(element, planned, effective, warnings):
    """Fill a separate sheet/title-block Project Name parameter only when it
    exists, without overwriting another project name."""
    try:
        p = element.LookupParameter("Project Name")
    except Exception as ex:
        _warn(warnings, u"Could not read parameter 'Project Name': {}".format(
            exception_text(ex)))
        return False
    if p is None:
        return False
    value = effective or planned
    if not value:
        return False
    try:
        current = as_unicode(p.AsString()).strip() if p.HasValue else u""
        if current == value:
            return True
    except Exception:
        pass
    if p.IsReadOnly:
        # A read-only copy linked to Project Information is expected.
        return False
    try:
        current = as_unicode(p.AsString()).strip() if p.HasValue else u""
    except Exception as ex:
        _warn(warnings, u"Could not read parameter 'Project Name': {}".format(
            exception_text(ex)))
        return False
    if current and current != value:
        _warn(warnings, u"Sheet or title-block Project Name is '{}'; left unchanged.".format(current))
        return False
    return _set_param_if_writable(element, "Project Name", value, warnings)


def _add_detail_line_dim(doc, view, ref_segments, dim_p0, dim_p1, warnings=None,
                        label=u"dimension"):
    """Create detail-line reference curves and a linear dimension between them.

    Using detail lines placed at the exact planned coordinates (e.g. stud web
    faces) guarantees valid Reference objects across all Revit 2025/2026
    framing families, even when family geometry faces are not directly
    referenceable in section views.
    """
    from Autodesk.Revit.DB import Line, ReferenceArray

    refs = ReferenceArray()
    for p0, p1 in ref_segments:
        if p0.DistanceTo(p1) < 1e-4:
            continue
        dc = doc.Create.NewDetailCurve(view, Line.CreateBound(p0, p1))
        refs.Append(dc.GeometryCurve.Reference)

    if refs.Size < 2:
        _warn(warnings, u"{} not created: fewer than two usable references".format(label))
        return None
    if dim_p0.DistanceTo(dim_p1) < 1e-4:
        _warn(warnings, u"{} not created: zero-length dimension line".format(label))
        return None
    try:
        dim = doc.Create.NewDimension(view, Line.CreateBound(dim_p0, dim_p1), refs)
    except Exception as ex:
        raise RuntimeError(u"{} not created: {}".format(label, exception_text(ex)))
    if dim is None:
        raise RuntimeError(u"{} not created: Revit returned no dimension".format(label))
    return dim


def _annotate_elevation_view(doc, view, plan, origin, ux, uy, z0_mm, tag_notes=None):
    """Draw dimensions and tags. Returns a list of warning strings."""
    from Autodesk.Revit.DB import HorizontalTextAlignment, TextNote, TextNoteOptions

    warnings = []
    ext = plan["extents"]
    min_x, min_y = ext["min_x"], ext["min_y"]
    max_x, max_y = ext["max_x"], ext["max_y"]

    def pt(lx, ly):
        return _local_to_world_xyz(origin, ux, uy, z0_mm, lx, ly, 0.0)

    def vrefs(xs, y_a, y_b):
        return [(pt(x, y_a), pt(x, y_b)) for x in xs]

    def hrefs(ys, x_a, x_b):
        return [(pt(x_a, y), pt(x_b, y)) for y in ys]

    # 1. Overall length dimension (below bottom track, clear of its tag)
    off = OVERALL_DIM_OFFSET_MM
    _add_detail_line_dim(
        doc, view,
        vrefs([min_x, max_x], min_y - 40.0, min_y - off - 40.0),
        pt(min_x, min_y - off), pt(max_x, min_y - off),
        warnings, u"Overall length dimension",
    )

    # 2. Overall height dimension (left of left end stud, clear of its tags)
    _add_detail_line_dim(
        doc, view,
        hrefs([min_y, max_y], min_x - 40.0, min_x - off - 40.0),
        pt(min_x - off, min_y), pt(min_x - off, max_y),
        warnings, u"Overall height dimension",
    )

    # 3. Stud dimensions - referenced to stud webs only
    stud_dims = plan["stud_dims"]
    if plan["settings"]["stud_dim_mode"] == "positions":
        runs = plan.get("stud_dimension_runs") or []
        if plan["settings"].get("stud_dim_style", "cumulative") == "chain":
            for run in runs:
                _add_detail_line_dim(
                    doc, view,
                    vrefs(run["refs"], max_y + 40.0, max_y + 220.0),
                    pt(min_x, max_y + 180.0), pt(max_x, max_y + 180.0),
                    warnings, u"Stud chain dimension",
                )
        else:
            # One separate dimension per stud, each starting at the panel
            # start, stacked upward so every value reads from the start.
            for idx, run in enumerate(runs):
                base = max_y + cumulative_dim_offset(idx)
                _add_detail_line_dim(
                    doc, view,
                    vrefs(run["refs"], base - 140.0, base + STUD_DIM_REF_EXTENSION_MM),
                    pt(run["refs"][0], base), pt(run["refs"][-1], base),
                    warnings, u"Stud dimension from start to {} mm".format(
                        run["refs"][-1]),
                )
    else:
        # Individual stud length dimensions
        for sd in stud_dims:
            wx = sd["x"]
            _add_detail_line_dim(
                doc, view,
                [(pt(wx - 20.0, sd["y0"]), pt(wx + 20.0, sd["y0"])),
                 (pt(wx - 20.0, sd["y1"]), pt(wx + 20.0, sd["y1"]))],
                pt(wx + 35.0, sd["y0"]), pt(wx + 35.0, sd["y1"]),
                warnings, u"Stud length dimension {}".format(sd["tag"]),
            )

    # 4a. Horizontal blocking heights (from panel bottom, right side)
    blocking_ys = []
    for bd in plan["blocking_dims"]:
        if not any(abs(bd["y_mm"] - y) < 1.0 for y in blocking_ys):
            blocking_ys.append(bd["y_mm"])
    if blocking_ys:
        ys = [min_y] + sorted(blocking_ys) + [max_y]
        _add_detail_line_dim(
            doc, view,
            hrefs(ys, max_x + 40.0, max_x + 220.0),
            pt(max_x + 180.0, min_y), pt(max_x + 180.0, max_y),
            warnings, u"Blocking height dimension",
        )

    # 4b. Horizontal blocking spans (x0 -> x1 of each blocking member)
    for span in plan.get("blocking_span_dims") or []:
        y = span["y_mm"]
        _add_detail_line_dim(
            doc, view,
            vrefs([span["x0"], span["x1"]], y + 30.0, y + 150.0),
            pt(span["x0"], y + 110.0), pt(span["x1"], y + 110.0),
            warnings, u"Blocking span dimension {}".format(span["tag"]),
        )

    # 5. Label-only member tags (TextNote fallback guarantees exact short labels)
    note_type_id = _default_text_note_type_id(doc)
    opts = TextNoteOptions(note_type_id)
    opts.HorizontalAlignment = HorizontalTextAlignment.Center
    plan["tags_scale"] = plan["settings"]["view_scale"]
    for idx, tag in enumerate(plan["tags"]):
        if not tag["tag"]:
            continue
        note = TextNote.Create(
            doc,
            view.Id,
            pt(tag["anchor_x"], tag["anchor_y"]),
            tag["tag"],
            opts,
        )
        if tag_notes is not None:
            tag_notes.append((idx, note))
    return warnings


def _relayout_tag_notes(plan, view, tag_notes, origin, ux, uy, z0_mm, warnings):
    """Restagger tags if fitting the sheet changed the elevation scale."""
    scale = int(view.Scale)
    if not tag_notes or scale == int(plan.get("tags_scale", scale)):
        return
    ext = plan["extents"]
    tags, unresolved = plan_tag_positions(
        plan["tags"], scale, (ext["min_x"], ext["max_x"]))
    for idx, note in tag_notes:
        tag = tags[idx]
        note.Coord = _local_to_world_xyz(
            origin, ux, uy, z0_mm, tag["anchor_x"], tag["anchor_y"])
    plan["tags"] = tags
    plan["tags_scale"] = scale
    prefix = u"Member tags may still overlap after staggering:"
    plan["warnings"] = [w for w in plan["warnings"] if not w.startswith(prefix)]
    if unresolved:
        _warn(plan["warnings"], u"{} {}".format(prefix, u", ".join(unresolved)))


def _create_schedule_drafting_view(doc, plan):
    """Build a top-left member schedule as a DraftingView table.

    A DraftingView table is used instead of a Revit ViewSchedule because
    Revit ViewSchedules cannot display stripped short labels (e.g. "E1",
    "S1") or calculated CFS section weights when the framing family does
    not carry a Weight shared parameter.
    """
    from Autodesk.Revit.DB import (
        Line,
        TextNote,
        TextNoteOptions,
        ViewDrafting,
        ViewFamily,
        XYZ,
    )

    draft_type_id = _find_view_family_type_id(doc, ViewFamily.Drafting)
    if draft_type_id is None:
        raise RuntimeError("No Drafting ViewFamilyType found in the active document.")

    sched_view = ViewDrafting.Create(doc, draft_type_id)
    sched_view.Name = _unique_view_name(
        doc, u"Schedule - {}".format(plan["panel_name"])
    )
    sched_view.Scale = 1

    note_type_id = _default_text_note_type_id(doc)
    opts = TextNoteOptions(note_type_id)

    # Column widths and row height on sheet (mm, converted to ft at 1:1 scale)
    col_x = [0.0, 28.0, 60.0, 118.0]  # Label | Length (mm) | Weight (kg)
    row_h = 6.0

    rows = plan["schedule"]["rows"]
    total_rows = len(rows) + 2  # header + members + total
    table_h = total_rows * row_h

    def spt(x_mm, y_mm):
        return XYZ(x_mm * MM_TO_FT, y_mm * MM_TO_FT, 0.0)

    # Horizontal grid lines
    for r in range(total_rows + 1):
        y = table_h - r * row_h
        doc.Create.NewDetailCurve(
            sched_view, Line.CreateBound(spt(col_x[0], y), spt(col_x[-1], y))
        )

    # Vertical grid lines
    for x in col_x:
        doc.Create.NewDetailCurve(
            sched_view, Line.CreateBound(spt(x, 0.0), spt(x, table_h))
        )

    # Header row
    headers = plan["schedule"]["columns"]
    header_y = table_h - 1.5
    for idx, title in enumerate(headers):
        TextNote.Create(doc, sched_view.Id, spt(col_x[idx] + 1.5, header_y), title, opts)

    # Member rows
    for idx, row in enumerate(rows):
        y = table_h - (idx + 1) * row_h - 1.5
        vals = [
            row["tag"],
            u"{:.2f}".format(row["length_mm"]),
            row.get("weight_text") or format_weight_cell(
                row["weight_kg"], row.get("weight_estimated"),
                row.get("weight_known", True)
            ),
        ]
        for c_idx, val in enumerate(vals):
            TextNote.Create(doc, sched_view.Id, spt(col_x[c_idx] + 1.5, y), val, opts)

    # Total weight row
    total_y = row_h - 1.5
    total_vals = [
        u"TOTAL",
        u"{:.2f}".format(plan["schedule"]["total_length_mm"]),
        plan["schedule"].get("total_weight_text") or u"n/a",
    ]
    for c_idx, val in enumerate(total_vals):
        TextNote.Create(doc, sched_view.Id, spt(col_x[c_idx] + 1.5, total_y), val, opts)

    return sched_view


def _sheet_placement_points(sheet):
    """Return (schedule_top_left_xyz, elevation_center_xyz) inside sheet bounds."""
    from Autodesk.Revit.DB import XYZ

    try:
        outline = sheet.Outline
        min_u, min_v = outline.Min.U, outline.Min.V
        max_u, max_v = outline.Max.U, outline.Max.V
    except Exception:
        # Fallback to A3-ish landscape sheet in feet (~420 x 297 mm)
        min_u, min_v = 0.0, 0.0
        max_u, max_v = 420.0 * MM_TO_FT, 297.0 * MM_TO_FT

    w = max_u - min_u
    h = max_v - min_v
    # Right ~20% is the UniQube / Eurocon title block column; drawing area is left ~80%.
    draw_w = w * 0.78
    sched_pt = XYZ(min_u + draw_w * 0.16, max_v - h * 0.22, 0.0)
    elev_pt = XYZ(min_u + draw_w * 0.56, min_v + h * 0.45, 0.0)
    return sched_pt, elev_pt


def _sheet_bounds_ft(sheet):
    try:
        outline = sheet.Outline
        return outline.Min.U, outline.Min.V, outline.Max.U, outline.Max.V
    except Exception:
        return 0.0, 0.0, 420.0 * MM_TO_FT, 297.0 * MM_TO_FT


def _fit_elevation_on_sheet(doc, sheet, view, plan, warnings):
    """Scale the elevation to the sheet before placing it. Returns its centre."""
    from Autodesk.Revit.DB import XYZ

    min_u, min_v, max_u, max_v = _sheet_bounds_ft(sheet)
    fit = plan_viewport_fit(plan, (max_u - min_u) * FT_TO_MM, (max_v - min_v) * FT_TO_MM)
    try:
        if int(view.Scale) != fit["scale"]:
            view.Scale = fit["scale"]
            doc.Regenerate()
    except Exception as ex:
        _warn(warnings, u"Could not change elevation scale to 1:{}: {}".format(
            fit["scale"], exception_text(ex)))
        return _sheet_placement_points(sheet)[1]
    _warn(warnings, fit["warning"]) if fit["warning"] else None
    plan["settings"]["view_scale"] = fit["scale"]
    return XYZ(min_u + fit["center"][0] * MM_TO_FT,
               min_v + fit["center"][1] * MM_TO_FT, 0.0)


def _check_placed_viewport(doc, sheet, viewport, view, plan, warnings):
    """Check the placed viewport's actual extent and rescale or warn."""
    from Autodesk.Revit.DB import XYZ

    requested = plan["settings"]["view_scale"]
    try:
        min_u, min_v, max_u, max_v = _sheet_bounds_ft(sheet)
        sheet_w = (max_u - min_u) * FT_TO_MM
        sheet_h = (max_v - min_v) * FT_TO_MM
        left, bottom, right, top = sheet_drawing_area(sheet_w, sheet_h)
        for attempt in range(3):
            doc.Regenerate()
            box = viewport.GetBoxOutline()
            x0 = (box.MinimumPoint.X - min_u) * FT_TO_MM
            y0 = (box.MinimumPoint.Y - min_v) * FT_TO_MM
            x1 = (box.MaximumPoint.X - min_u) * FT_TO_MM
            y1 = (box.MaximumPoint.Y - min_v) * FT_TO_MM
            try:
                label = viewport.GetLabelOutline()
                if label is not None:
                    x0 = min(x0, (label.MinimumPoint.X - min_u) * FT_TO_MM)
                    y0 = min(y0, (label.MinimumPoint.Y - min_v) * FT_TO_MM)
                    x1 = max(x1, (label.MaximumPoint.X - min_u) * FT_TO_MM)
                    y1 = max(y1, (label.MaximumPoint.Y - min_v) * FT_TO_MM)
            except Exception:
                pass
            tol = 0.5
            if (x0 >= left - tol and y0 >= bottom - tol
                    and x1 <= right + tol and y1 <= top + tol):
                return
            w = (box.MaximumPoint.X - box.MinimumPoint.X) * FT_TO_MM
            h = (box.MaximumPoint.Y - box.MinimumPoint.Y) * FT_TO_MM
            fit = plan_viewport_fit(plan, sheet_w, sheet_h, actual_size=(w, h),
                                    current_scale=int(view.Scale))
            if not fit["fits"]:
                _warn(warnings, fit["warning"])
                return
            if int(view.Scale) != fit["scale"]:
                view.Scale = fit["scale"]
                plan["settings"]["view_scale"] = fit["scale"]
                _warn(warnings, u"Elevation scale changed from 1:{} to 1:{} to fit the sheet."
                      .format(requested, fit["scale"]))
            viewport.SetBoxCenter(XYZ(min_u + fit["center"][0] * MM_TO_FT,
                                      min_v + fit["center"][1] * MM_TO_FT, 0.0))
        doc.Regenerate()
        box = viewport.GetBoxOutline()
        x0 = (box.MinimumPoint.X - min_u) * FT_TO_MM
        y0 = (box.MinimumPoint.Y - min_v) * FT_TO_MM
        x1 = (box.MaximumPoint.X - min_u) * FT_TO_MM
        y1 = (box.MaximumPoint.Y - min_v) * FT_TO_MM
        if x0 < left - 0.5 or y0 < bottom - 0.5 or x1 > right + 0.5 or y1 > top + 0.5:
            _warn(warnings, u"Elevation viewport extends outside the sheet drawing area; check the sheet layout.")
        else:
            _warn(warnings, u"Elevation viewport or its title may extend outside the sheet drawing area; check the sheet layout.")
    except Exception as ex:
        _warn(warnings, u"Could not verify elevation viewport fit: {}".format(
            exception_text(ex)))


def status_is_committed(status, committed=None):
    """True when a Transaction / TransactionGroup status means committed.

    committed is TransactionStatus.Committed in Revit; tests pass a fake.
    """
    if status is None:
        return False
    if committed is not None and status == committed:
        return True
    text = as_unicode(status)
    return text == u"Committed" or text.endswith(u".Committed")


def require_committed(status, what, committed=None):
    if not status_is_committed(status, committed):
        raise RuntimeError(u"{} did not commit (status: {})".format(
            what, as_unicode(status)))
    return status


def _transaction_open(tx):
    try:
        return bool(tx.HasStarted()) and not bool(tx.HasEnded())
    except Exception:
        try:
            return bool(tx.HasStarted())
        except Exception:
            return False


def warning_key(warning):
    """Identity of a Revit warning: failure definition id + element ids."""
    try:
        fid = warning.GetFailureDefinitionId()
        fid_text = as_unicode(getattr(fid, "Guid", fid))
    except Exception:
        fid_text = u""
    ids = []
    for getter in ("GetFailingElements", "GetAdditionalElements"):
        try:
            for eid in getattr(warning, getter)():
                ids.append(elem_id_int(eid))
        except Exception:
            pass
    try:
        desc = as_unicode(warning.GetDescriptionText())
    except Exception:
        desc = u""
    return (fid_text, tuple(sorted(ids)), desc if not fid_text else u"")


def new_warning_messages(before, after):
    """Descriptions of warnings in after whose identity is not in before."""
    seen = set(warning_key(w) for w in before)
    out = []
    for w in after:
        key = warning_key(w)
        if key in seen:
            continue
        seen.add(key)
        try:
            out.append(as_unicode(w.GetDescriptionText()))
        except Exception:
            pass
    return out


def create_panel_shop_drawing(
    doc,
    unit,
    job_name="",
    drawn_by="",
    project_number="",
    title_block_name=None,
    stud_dim_mode=None,
    strip_panel_prefix=None,
    panel_name_field=None,
    min_stud_spacing_mm=None,
):
    """Create elevation view, annotations, schedule, and sheet for one panel.

    All document modifications run inside a single TransactionGroup that rolls
    back completely on any error. Never saves or closes the document.
    """
    from Autodesk.Revit.DB import (
        BuiltInCategory,
        BuiltInParameter,
        FilteredElementCollector,
        Transaction,
        TransactionGroup,
        ViewSheet,
        Viewport,
    )
    import uniqube_cnc_export as cnc

    tb_symbol = find_title_block_type(doc, family_name=title_block_name)
    if tb_symbol is None:
        raise RuntimeError(
            "Title block '{}' is not loaded in this document. "
            "No changes were made.".format(
                title_block_name or TITLE_BLOCK_FAMILY_NAME
            )
        )

    members = unit.get("members") or []
    records = cnc.build_member_records(doc, members)
    if not records:
        raise ValueError(
            "No exportable structural framing found in panel '{}'.".format(
                unit.get("name")
            )
        )

    origin, ux, uy, z0_mm = cnc._build_local_frame(doc, members)

    # Enrich records with Revit weights where available (pure-Python fallback otherwise)
    max_depth_mm = 152.4
    for rec in records:
        el = rec.get("element")
        if el is not None:
            wt = _extract_revit_member_weight_kg(doc, el, rec["length"])
            if wt is not None:
                rec["weight_kg"] = wt
        if rec.get("depth") and rec["depth"] > max_depth_mm:
            max_depth_mm = rec["depth"]

    plan = plan_panel_drawing(
        panel_name=unit.get("name") or "Panel",
        members=records,
        job_name=job_name,
        drawn_by=drawn_by,
        project_number=project_number,
        stud_dim_mode=stud_dim_mode,
        strip_panel_prefix=strip_panel_prefix,
        panel_name_field=panel_name_field,
        min_stud_spacing_mm=min_stud_spacing_mm,
    )

    warnings_before = list(doc.GetWarnings())
    op_warnings = []

    from Autodesk.Revit.DB import TransactionStatus

    committed_status = TransactionStatus.Committed
    tg = TransactionGroup(
        doc, u"UNIQUBE: Panel Shop Drawing - {}".format(plan["panel_name"])
    )
    tg.Start()
    group_done = False
    try:
        # Transaction 1: elevation view + dimensions + tags + drafting schedule
        t1 = Transaction(doc, u"Create panel elevation and schedule")
        t1.Start()
        t1_done = False
        try:
            elev_view = _create_elevation_view(
                doc, plan, origin, ux, uy, z0_mm, max_depth_mm
            )
            tag_notes = []
            op_warnings.extend(
                _annotate_elevation_view(doc, elev_view, plan, origin, ux, uy, z0_mm,
                                         tag_notes=tag_notes) or []
            )
            hide_annotation_categories(doc, elev_view, warnings=op_warnings)
            sched_view = _create_schedule_drafting_view(doc, plan)
            require_committed(
                t1.Commit(), u"Create panel elevation and schedule", committed_status
            )
            t1_done = True
        finally:
            if not t1_done and _transaction_open(t1):
                t1.RollBack()

        # Transaction 2: sheet + title block parameters + viewports
        t2 = Transaction(doc, u"Create panel shop drawing sheet")
        t2.Start()
        t2_done = False
        try:
            # Read existing numbers before creating the sheet: Revit gives a
            # newly created sheet a temporary number of its own.
            numbering = plan_sheet_number(_existing_sheet_numbers(doc))
            plan["sheet_number"] = numbering["sheet_number"]
            existing_warning = numbering["warning"]
            if existing_warning and existing_warning not in plan["warnings"]:
                _warn(op_warnings, existing_warning)
            sheet = ViewSheet.Create(doc, tb_symbol.Id)
            sheet.SheetNumber = numbering["sheet_number"]
            sheet.Name = plan["sheet_name"]

            effective_project = apply_project_name(_project_name_parameter(doc), op_warnings)

            # Apply formatted Drawn By via BuiltInParameter (prevents overflow)
            try:
                p_drawn = sheet.get_Parameter(BuiltInParameter.SHEET_DRAWN_BY)
                if p_drawn is not None:
                    if p_drawn.IsReadOnly:
                        _warn(op_warnings, u"'Drawn By' is read-only; not written")
                    else:
                        result = p_drawn.Set(plan["drawn_by"])
                        if result is not None and not result:
                            _warn(op_warnings, u"Could not write 'Drawn By': Revit returned false")
            except Exception as ex:
                _warn(op_warnings, u"Could not write 'Drawn By': {}".format(
                    exception_text(ex)))

            # Populate sheet parameters only where they exist and are writable
            sheet_params = dict(plan["title_block_params"])
            sheet_params["Project Name"] = effective_project
            for param_name, val in sheet_params.items():
                if param_name == "Sheet Name":
                    sheet.Name = u"{}".format(val)
                elif param_name == "Project Name":
                    _sync_sheet_project_name(sheet, val, effective_project, op_warnings)
                else:
                    _set_param_if_writable(sheet, param_name, val, op_warnings)

            # Also apply to placed TitleBlock instance if it exposes those params
            tb_instances = (
                FilteredElementCollector(doc, sheet.Id)
                .OfCategory(BuiltInCategory.OST_TitleBlocks)
                .WhereElementIsNotElementType()
                .ToElements()
            )
            for tb_inst in tb_instances:
                for param_name, val in sheet_params.items():
                    if param_name == "Project Name":
                        _sync_sheet_project_name(tb_inst, val, effective_project, op_warnings)
                    elif param_name != "Sheet Name":
                        _set_param_if_writable(tb_inst, param_name, val, op_warnings)

            doc.Regenerate()

            sched_pt, elev_pt = _sheet_placement_points(sheet)
            Viewport.Create(doc, sheet.Id, sched_view.Id, sched_pt)
            elev_pt = _fit_elevation_on_sheet(doc, sheet, elev_view, plan, op_warnings)
            elev_viewport = Viewport.Create(doc, sheet.Id, elev_view.Id, elev_pt)
            _check_placed_viewport(doc, sheet, elev_viewport, elev_view, plan, op_warnings)
            _relayout_tag_notes(plan, elev_view, tag_notes, origin, ux, uy, z0_mm,
                                op_warnings)
            require_committed(
                t2.Commit(), u"Create panel shop drawing sheet", committed_status
            )
            t2_done = True
        finally:
            if not t2_done and _transaction_open(t2):
                t2.RollBack()

        # New Revit warnings, matched by identity rather than list position
        revit_warnings = new_warning_messages(warnings_before, list(doc.GetWarnings()))

        require_committed(
            tg.Assimilate(), u"Panel shop drawing transaction group", committed_status
        )
        group_done = True
    finally:
        if not group_done and _transaction_open(tg):
            tg.RollBack()

    return {
        "sheet_id": elem_id_int(sheet.Id),
        "sheet_number": sheet.SheetNumber,
        "sheet_name": sheet.Name,
        "view_id": elem_id_int(elev_view.Id),
        "view_name": elev_view.Name,
        "schedule_view_id": elem_id_int(sched_view.Id),
        "schedule_view_name": sched_view.Name,
        "plan": plan,
        "revit_warnings": revit_warnings,
        "warnings": op_warnings,
    }
