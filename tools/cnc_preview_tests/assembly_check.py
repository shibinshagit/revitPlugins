# -*- coding: utf-8 -*-
"""Build the assembly-station display from the fixtures and screenshot it.

    python assembly_check.py

Needs Microsoft Edge (headless). Screenshots land in out/asm_*.png.
"""
from __future__ import print_function

import io
import os
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "..", "Uniqube.extension", "lib"))

import uniqube_assembly_display as display  # noqa: E402

FIXTURES = os.path.join(HERE, "fixtures")
OUT = os.path.join(HERE, "out")
EDGE = [
    r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
    r"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
]
SHOTS = [
    ("asm_step1", "p=1&s=1"),
    ("asm_step6", "p=1&s=6"),
    ("asm_step13", "p=1&s=13"),
    ("asm_step16", "p=1&s=16"),
    ("asm_done", "p=1&s=end"),
    ("asm_gi12", "p=2&s=9"),
]


def main():
    items = []
    for name, fname in [("ILB18", "ILB18_362S162-54(50)_.csv"), ("GI12", "GI12_C92-38-1.5.csv")]:
        with io.open(os.path.join(FIXTURES, fname), encoding="utf-8") as handle:
            items.append({"unit": {"name": name}, "filename": fname,
                          "text": handle.read(), "error": None})
    items.append(dict(items[0]))
    if not os.path.isdir(OUT):
        os.makedirs(OUT)
    page = display.write_display(OUT, items)
    print("wrote", page)

    edge = next((p for p in EDGE if os.path.isfile(p)), None)
    if edge is None:
        print("Edge not found - open the page by hand")
        return
    url = "file:///" + page.replace("\\", "/").replace(" ", "%20")
    for name, hash_ in SHOTS:
        shot = os.path.join(OUT, name + ".png")
        subprocess.call([
            edge, "--headless=new", "--disable-gpu", "--hide-scrollbars",
            "--window-size=1920,1080", "--virtual-time-budget=3000",
            "--screenshot=" + shot, url + "#" + hash_ + "&still",
        ])
        print("shot", shot)


if __name__ == "__main__":
    main()
