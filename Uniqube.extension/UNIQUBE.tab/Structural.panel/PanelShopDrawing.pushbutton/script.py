# -*- coding: utf-8 -*-
"""Create a complete fabrication shop drawing sheet for a BIMSF CNC panel.

Produces:
  - Elevation view of the panel (1:25) cropped with margin
  - Overall panel length and height dimensions
  - Vertical stud dimensions referenced to stud webs
  - Horizontal blocking height / span dimensions
  - Label-only member tags (e.g. E1, E2, S1..S6, TBOT1, TTOP1)
  - Top-left member schedule (label, length, weight, total weight)
  - Placed on the loaded UniQube / Eurocon title block with Drawn-by overflow fix

IronPython 2.7 compatible for Revit 2025 and Revit 2026.
"""
from __future__ import print_function

import os

from pyrevit import HOST_APP, revit, forms, script

import uniqube_cnc_export as cnc
import uniqube_panel_drawing as panel_drawing
from uniqube_text import as_unicode

doc = revit.doc
logger = script.get_logger()


def _project_info_param(name, default=""):
    try:
        pi = doc.ProjectInformation
        p = pi.LookupParameter(name)
        if p and p.HasValue:
            val = (p.AsString() or "").strip()
            if val and val.lower() != name.lower():
                return val
    except Exception:
        pass
    return default


def _current_drafter():
    for candidate in (
        getattr(HOST_APP, "username", None),
        os.environ.get("USERNAME"),
        os.environ.get("USER"),
    ):
        if candidate and as_unicode(candidate).strip():
            return as_unicode(candidate).strip()
    return ""


def _preselected_names():
    try:
        elements = [doc.GetElement(eid) for eid in revit.get_selection().element_ids]
    except Exception:
        return set()
    return cnc.unit_names_for_elements(doc, elements)


def main():
    with forms.ProgressBar(title="Scanning BIMSF panels...", indeterminate=True):
        units = cnc.collect_cnc_units(doc)

    if not units:
        forms.alert(
            "No CNC panels found.\n\n"
            "Each panel needs structural framing with BIMSF_Container plus a top "
            "and bottom track (BIMSF_Description = TTOP / TBOT).",
            title="UNIQUBE - Panel Shop Drawing",
        )
        return

    by_name = dict((u["name"], u) for u in units)
    names = [u["name"] for u in units]

    pre = _preselected_names()
    if len(pre) == 1 and list(pre)[0] in by_name:
        chosen_names = [list(pre)[0]]
    elif len(names) == 1:
        chosen_names = [names[0]]
    else:
        chosen = forms.SelectFromList.show(
            names,
            title="UNIQUBE - Select Panel(s) for Shop Drawing",
            button_name="Create Shop Drawing",
            multiselect=True,
        )
        if not chosen:
            return
        chosen_names = list(chosen)

    tb_symbol = panel_drawing.find_title_block_type(doc)
    if tb_symbol is None:
        loaded = panel_drawing.list_loaded_title_blocks(doc)
        loaded_text = "\n".join("  - " + name for name in loaded) if loaded else "  (none loaded)"
        forms.alert(
            "Title block '{}' not found in this project.\n\n"
            "No sheets or views were created. Load the UniQube / Eurocon title "
            "block family into the project first, or update TITLE_BLOCK_FAMILY_NAME "
            "in uniqube_panel_drawing.py.\n\n"
            "Loaded title blocks:\n{}".format(
                panel_drawing.TITLE_BLOCK_FAMILY_NAME,
                loaded_text,
            ),
            title="UNIQUBE - Panel Shop Drawing",
        )
        return

    job_name = _project_info_param("Project Name", "")
    project_number = _project_info_param("Project Number", "")
    drafter = _current_drafter()

    results = []
    errors = []
    for name in chosen_names:
        unit = by_name[name]
        try:
            res = panel_drawing.create_panel_shop_drawing(
                doc,
                unit,
                job_name=job_name,
                drawn_by=drafter,
                project_number=project_number,
            )
            results.append(res)
        except Exception as ex:
            logger.error("Panel shop drawing failed for %s: %s", name, ex)
            errors.append("{}: {}".format(name, ex))

    lines = []
    for res in results:
        plan = res["plan"]
        lines.append(
            "{} -> Sheet {} ({}), View '{}', {} members, total weight {}".format(
                plan["panel_name"],
                res["sheet_number"],
                res["sheet_name"],
                res["view_name"],
                len(plan["schedule"]["rows"]),
                plan["schedule"].get("total_weight_text") or u"n/a",
            )
        )
        for w in plan["warnings"]:
            lines.append("  [WARNING] " + w)
        for ow in res.get("warnings") or []:
            lines.append("  [WARNING] " + ow)
        for rw in res.get("revit_warnings") or []:
            lines.append("  [REVIT WARNING] " + rw)

    if errors:
        lines.append("")
        lines.append("Errors (rolled back cleanly):")
        for err in errors:
            lines.append("  - " + err)

    forms.alert(
        "\n".join(lines) if lines else "Nothing created.",
        title="UNIQUBE - Panel Shop Drawing",
    )


if __name__ == "__main__":
    main()
