# -*- coding: utf-8 -*-
"""The assembly-station display: one offline HTML page for the shop floor.

The page plays each exported panel member by member on the manual assembly
table, with previous / next panel buttons. Everything it needs is embedded,
so it opens on any PC with a browser - no Revit, no network.

Pure Python: no Revit, no window.
"""
from __future__ import print_function

import io
import json
import os

import uniqube_cnc_assembly as assembly
import uniqube_cnc_preview as preview

DISPLAY_NAME = "ASSEMBLY_DISPLAY.html"
_MARKER = "/*UNIQUBE_DATA*/null/*END_UNIQUBE_DATA*/"
_TEMPLATE = os.path.join(os.path.dirname(os.path.abspath(__file__)), "ui", "assembly_display.html")


def _job_name(text):
    for line in text.splitlines():
        cells = line.split(",")
        if cells[0] == "DETAILS" and len(cells) > 2:
            return cells[2].strip()
    return ""


def steps_for(text):
    """The assembly sequence of a program, as the page reads it. Members
    are referred to by their position among the COMPONENT rows."""
    program = preview.parse_program(text)
    out = []
    for step in assembly.sequence(program["components"])["steps"]:
        out.append({
            "i": step["index"],
            "label": step["comp"]["label"],
            "stage": step["stage"],
            "stage_name": step["stage_name"],
            "name": step["name"],
            "face": step["face"],
            "text": step["instruction"],
            "position": step["position"],
            "open_side": step["open_side"],
            "lands_on": step["lands_on"],
            "fixes": [[round(x, 1), round(y, 1)] for x, y in step["fixes"]],
        })
    return out


def panels_from_items(items):
    """Exported items as display panels, identical panels counted once.

    Uses the preview text, so flat straps the roll former never sees are
    still shown to the people assembling the frame.
    """
    panels = []
    by_text = {}
    for item in items:
        if item.get("error") or not item.get("text"):
            continue
        text = item["text"]
        if text in by_text:
            by_text[text]["quantity"] += 1
            continue
        unit = item.get("unit") or {}
        panel = {
            "name": unit.get("name") or os.path.splitext(item.get("filename") or "Panel")[0],
            "file": item.get("filename") or "",
            "profile": unit.get("profile") or "",
            "quantity": 1,
            "text": text,
            "steps": steps_for(text),
        }
        by_text[text] = panel
        panels.append(panel)
    return panels


def build_html(panels, job_name="", template_path=None):
    with io.open(template_path or _TEMPLATE, "r", encoding="utf-8") as handle:
        template = handle.read()
    if not job_name and panels:
        job_name = _job_name(panels[0]["text"])
    data = json.dumps({"job": job_name, "panels": panels}, ensure_ascii=False)
    # A "</script>" inside the data would end the page's script early.
    data = data.replace("</", "<\\/")
    return template.replace(_MARKER, data, 1)


def write_display(out_dir, items, template_path=None):
    """Write ASSEMBLY_DISPLAY.html into out_dir; returns its path, or None."""
    panels = panels_from_items(items)
    if not panels:
        return None
    path = os.path.join(out_dir, DISPLAY_NAME)
    html = build_html(panels, template_path=template_path)
    with io.open(path, "w", encoding="utf-8") as handle:
        handle.write(html)
    return path
