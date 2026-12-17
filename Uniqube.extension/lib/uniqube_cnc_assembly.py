# -*- coding: utf-8 -*-
"""Assembly sequence: the order the frame is put together on the table.

Works on the components of ``uniqube_cnc_preview.parse_program``. The same
sequence drives the Revit assembly dialog and the shop-floor display.

How the order is chosen
  * A member is ready once every member its ends land on is in place:
    studs land on the bottom track, noggins on the studs, cripples on the
    header or sill above / below the opening, truss webs on the chords.
  * The top track (top chord) goes on last, capping the frame, so studs
    and noggins can still be slotted in between the members before it.
  * Of the ready members the next is the one earliest in the trade order
    (bottom track, end studs, studs, opening framing, noggins, top track,
    bracing, straps), nearest the jig datum (the bottom-left corner).
  * Studs fixed back to back (built-up and corner packs) follow each other.
  * When members only hold each other up (a track and its end studs) the
    trade order breaks the tie, so the bottom track goes in the jig first.
  * Flat straps go last; a second strap on the same line is on the other
    face, fixed after the frame is turned.

Pure Python: no Revit, no window.
"""
from __future__ import print_function

import math

import uniqube_cnc_preview as preview

# Trade order: rank, then sub-rank inside it.
TRACKS, VERTICALS, HORIZONTALS, TOP, DIAGONALS, STRAPS = 0, 1, 2, 3, 4, 5

STAGES = (
    ("tracks", "Bottom track in the jig"),
    ("end", "End studs and packs"),
    ("studs", "Studs"),
    ("openings", "Opening framing"),
    ("noggins", "Noggins"),
    ("top", "Top track"),
    ("webs", "Webs and bracing"),
    ("straps", "Flat straps"),
)
TOP_ROLES = ("TTOP", "TOPCHORD")
STAGE_NAMES = dict(STAGES)

ROLE_NAMES = {
    "TBOT": "Bottom track", "TTOP": "Top track", "EV": "End stud", "SV": "Stud",
    "SW": "Window stud", "SD": "Door stud", "CR": "Cripple stud", "HB": "Noggin",
    "SBW": "Window sill", "HDW": "Window header", "HDD": "Door header",
    "BOTTOMCHORD": "Bottom chord", "TOPCHORD": "Top chord", "WEB": "Web",
    "SUPPORT": "Support", "CB": "Brace", "USER": "Member",
}
ROLE_ALIASES = {
    "BOTTOMTRACK": "TBOT", "TOPTRACK": "TTOP", "STUD": "SV", "ENDSTUD": "EV",
    "NOGGIN": "HB", "CRIPPLE": "CR", "HEADER": "HDW", "SILL": "SBW",
}
OPENING_ROLES = ("SBW", "HDW", "HDD")
LEVEL_DEG, PLUMB_DEG = 11.0, 79.0
LAND_TOL_MM = 4.0
PACK_GAP_MM = 3.0


def _role(comp):
    role = (comp.get("role") or "").replace(" ", "").upper()
    return ROLE_ALIASES.get(role, role)


def _angle(comp):
    return math.degrees(math.atan2(abs(comp["uy"]), abs(comp["ux"])))


def _middle(comp):
    return preview.point_at(comp, comp["span"] / 2.0)


def classify(comp, box=None):
    """(rank, stage, name) of a member. With the frame's ``box`` a stud
    standing on its left or right edge counts as an end stud."""
    role = _role(comp)
    name = ROLE_NAMES.get(role)
    angle = _angle(comp)
    if preview.is_flat_strap(comp):
        return STRAPS, "straps", "Flat strap"
    if role in TOP_ROLES:
        return TOP, "top", name
    if role in ("TBOT", "BOTTOMCHORD"):
        return TRACKS, "tracks", name
    if role == "EV":
        return VERTICALS, "end", name
    if role == "WEB":
        return HORIZONTALS, "webs", name        # truss webs: in before the top chord
    if LEVEL_DEG <= angle <= PLUMB_DEG:
        return DIAGONALS, "webs", name or "Brace"
    if angle > PLUMB_DEG:
        if box is not None and role in ("SV", "") and _on_end(comp, box):
            return VERTICALS, "end", "End stud"
        return VERTICALS, "studs", name or "Stud"
    if role in OPENING_ROLES:
        return HORIZONTALS, "openings", name
    return HORIZONTALS, "noggins", name or "Noggin"


def _on_end(comp, box):
    xs = [p[0] for p in preview.outline(comp)]
    return min(xs) <= box[0] + 2.0 or max(xs) >= box[2] - 2.0


def _distance_to(comp, px, py):
    along = (px - comp["x0"]) * comp["ux"] + (py - comp["y0"]) * comp["uy"]
    along = max(0.0, min(comp["span"], along))
    qx, qy = preview.point_at(comp, along)
    return math.hypot(px - qx, py - qy)


def _parallel(a, b):
    return abs(a["ux"] * b["uy"] - a["uy"] * b["ux"]) < 0.17


def _lands_on(comp, other):
    """True when an end of ``comp`` sits on ``other``. Nothing waits for the
    top track: it caps the frame last."""
    if other is comp or _parallel(comp, other) or preview.is_flat_strap(other):
        return False
    if _role(other) in TOP_ROLES:
        return False
    reach = (comp["flange"] + other["flange"]) / 2.0 + LAND_TOL_MM
    for station in (0.0, comp["span"]):
        px, py = preview.point_at(comp, station)
        if _distance_to(other, px, py) <= reach:
            return True
    return False


def _packed(a, b):
    """Studs fixed back to back: parallel, touching, overlapping."""
    if not _parallel(a, b) or preview.is_flat_strap(a) or preview.is_flat_strap(b):
        return False
    ax, ay = _middle(a)
    gap = abs((ax - b["x0"]) * b["nx"] + (ay - b["y0"]) * b["ny"])
    if gap > (a["flange"] + b["flange"]) / 2.0 + PACK_GAP_MM:
        return False
    s0 = (a["x0"] - b["x0"]) * b["ux"] + (a["y0"] - b["y0"]) * b["uy"]
    s1 = (a["x1"] - b["x0"]) * b["ux"] + (a["y1"] - b["y0"]) * b["uy"]
    return max(s0, s1) > 0.0 and min(s0, s1) < b["span"]


def bounds(components):
    """(min x, min y, max x, max y) of the frame, straps left out."""
    frame = [c for c in components if not preview.is_flat_strap(c)] or list(components)
    xs, ys = [], []
    for comp in frame:
        for x, y in preview.outline(comp):
            xs.append(x)
            ys.append(y)
    return min(xs), min(ys), max(xs), max(ys)


def _strap_faces(components):
    faces = {}
    seen = set()
    for comp in components:
        if not preview.is_flat_strap(comp):
            continue
        ends = [(round(comp["x0"]), round(comp["y0"])), (round(comp["x1"]), round(comp["y1"]))]
        key = tuple(sorted(ends))
        faces[comp["index"]] = 1 if key in seen else 0
        seen.add(key)
    return faces


def _open_side(comp, box):
    """Where the open (lip) side of the C faces, in words."""
    side = comp["open_sign"]
    lx, ly = comp["nx"] * side, comp["ny"] * side
    rank = classify(comp)[0]
    if rank in (TRACKS, TOP):
        mx, my = _middle(comp)
        cx, cy = (box[0] + box[2]) / 2.0, (box[1] + box[3]) / 2.0
        inward = (cx - mx) * lx + (cy - my) * ly > 0.0
        return "into the panel" if inward else "out of the panel"
    if abs(lx) >= abs(ly):
        return "right" if lx > 0 else "left"
    return "towards the top" if ly > 0 else "towards the bottom"


def _mm(value):
    return u"{:,} mm".format(int(round(value)))


def _position(comp, stage, box):
    mx, my = _middle(comp)
    if stage in ("tracks", "top"):
        return "Top edge" if my > (box[1] + box[3]) / 2.0 else "Bottom edge"
    if stage in ("webs", "straps"):
        return "Diagonal"
    if _angle(comp) > PLUMB_DEG:
        return u"{} from the left edge".format(_mm(mx - box[0]))
    return u"{} from the bottom edge".format(_mm(my - box[1]))


def _instruction(comp, stage, name, box, face):
    """Plain words; **text** is shown bold."""
    label = comp["label"]
    open_side = _open_side(comp, box)
    mx, my = _middle(comp)
    lower = name.lower()
    if stage == "tracks":
        edge = "top" if my > (box[1] + box[3]) / 2.0 else "bottom"
        return (u"Lay {} **{}** in the jig along the {} edge. Open side faces {}."
                .format(lower, label, edge, open_side))
    if stage == "top":
        return (u"Cap the frame with {} **{}** along the top edge, over the ends of every "
                u"stud. Open side faces {}.".format(lower, label, open_side))
    if stage == "end":
        end = "left" if mx < (box[0] + box[2]) / 2.0 else "right"
        return (u"Stand end stud **{}** in the bottom track at the {} end. Open side faces **{}**."
                .format(label, end, open_side))
    if stage == "studs":
        return (u"Stand {} **{}** in the bottom track, centre **{}** from the left edge. "
                u"Open side faces **{}**.".format(lower, label, _mm(mx - box[0]), open_side))
    if stage in ("openings", "noggins"):
        return (u"Slot {} **{}** in between the studs, centre **{}** from the bottom edge. "
                u"Open side faces **{}**.".format(lower, label, _mm(my - box[1]), open_side))
    if stage == "straps":
        where = "the other face (face B), after turning the frame" if face else "the top face (face A)"
        return u"Fix flat strap **{}** corner to corner on **{}**.".format(label, where)
    return u"Fit {} **{}** between the chords as shown.".format(lower, label)


def _fix_points(comp, placed):
    """Dimple stations of ``comp`` where it meets members already placed."""
    strap = preview.is_flat_strap(comp)
    points = []
    for op in comp["ops"]:
        if op["name"] != "DIMPLE":
            continue
        px, py = preview.point_at(comp, op["station"])
        for other in placed:
            if preview.is_flat_strap(other) and not strap:
                continue
            if _distance_to(other, px, py) <= other["flange"] / 2.0 + 3.0:
                if all(math.hypot(px - q[0], py - q[1]) > 25.0 for q in points):
                    points.append((px, py))
                break
    return points


def sequence(components):
    """The assembly steps of a panel.

    Returns {"steps": [step], "bounds": (x0, y0, x1, y1), "stages": [(key, name, first, last)]}
    with each step {"number", "comp", "index", "rank", "stage", "stage_name",
    "name", "face", "lands_on": [labels], "open_side", "position",
    "instruction", "fixes": [(x, y)]}.
    """
    comps = [c for c in components if c.get("span", 0.0) > 1e-6]
    if not comps:
        return {"steps": [], "bounds": (0.0, 0.0, 0.0, 0.0), "stages": []}
    box = bounds(comps)
    faces = _strap_faces(comps)
    info = {}
    for comp in comps:
        rank, stage, name = classify(comp, box)
        sub = [key for key, _n in STAGES].index(stage)
        mx, my = _middle(comp)
        info[comp["index"]] = {
            "rank": rank, "stage": stage, "name": name, "face": faces.get(comp["index"], 0),
            "key": (rank, sub, faces.get(comp["index"], 0),
                    round(my - box[1]) if rank in (TRACKS, HORIZONTALS) else round(mx - box[0]),
                    round(mx - box[0]) if rank in (TRACKS, HORIZONTALS) else round(my - box[1]),
                    comp["index"]),
            "needs": [o for o in comps if o is not comp and _lands_on(comp, o)],
        }

    for comp in comps:
        meta = info[comp["index"]]
        if meta["stage"] == "studs" and any(
                info[o["index"]]["stage"] == "openings" for o in meta["needs"]):
            meta["stage"] = "openings"      # cripples are part of framing the opening

    placed, placed_ids, order = [], set(), []
    remaining = list(comps)
    last = None
    while remaining:
        ready = [c for c in remaining
                 if all(o["index"] in placed_ids for o in info[c["index"]]["needs"])]
        pool = ready or remaining          # only members holding each other up: trade order
        pick = None
        if last is not None:
            mates = [c for c in pool if info[c["index"]]["rank"] == info[last["index"]]["rank"]
                     and info[c["index"]]["rank"] == VERTICALS and _packed(c, last)]
            if mates:
                pick = min(mates, key=lambda c: info[c["index"]]["key"][3:])
                if info[last["index"]]["stage"] == "end":
                    info[pick["index"]]["stage"] = "end"     # part of the end pack
        if pick is None:
            pick = min(pool, key=lambda c: info[c["index"]]["key"])
        order.append(pick)
        remaining.remove(pick)
        placed.append(pick)
        placed_ids.add(pick["index"])
        last = pick

    steps = []
    for number, comp in enumerate(order, 1):
        meta = info[comp["index"]]
        before = order[:number - 1]
        steps.append({
            "number": number,
            "comp": comp,
            "index": comp["index"],
            "rank": meta["rank"],
            "stage": meta["stage"],
            "stage_name": STAGE_NAMES[meta["stage"]],
            "name": meta["name"],
            "face": meta["face"],
            "lands_on": [o["label"] for o in meta["needs"] if o in before],
            "open_side": _open_side(comp, box),
            "position": _position(comp, meta["stage"], box),
            "instruction": _instruction(comp, meta["stage"], meta["name"], box, meta["face"]),
            "fixes": _fix_points(comp, before),
        })

    stages = []
    for step in steps:
        if stages and stages[-1][0] == step["stage"]:
            stages[-1][3] = step["number"]
        else:
            stages.append([step["stage"], step["stage_name"], step["number"], step["number"]])
    return {"steps": steps, "bounds": box, "stages": [tuple(s) for s in stages]}


def plain(text):
    """An instruction without the bold markers."""
    return text.replace("**", "")


def runs(text):
    """An instruction as [(text, bold)]."""
    parts = text.split("**")
    return [(part, index % 2 == 1) for index, part in enumerate(parts) if part]
