# -*- coding: utf-8 -*-
"""The Wi-Fi share of the assembly display: python test_share.py"""
from __future__ import print_function

import os
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "..", "Uniqube.extension", "lib"))

import uniqube_station_share as share  # noqa: E402

try:
    from urllib.request import urlopen
    from urllib.error import HTTPError
except ImportError:  # Python 2
    from urllib2 import urlopen, HTTPError

FAILURES = []


def check(name, ok, detail=""):
    print(("  ok    " if ok else "  FAIL  ") + name + ("" if ok else "   {}".format(detail)))
    if not ok:
        FAILURES.append(name)


def fetch(url):
    try:
        response = urlopen(url, timeout=5)
        return response.getcode(), response.read().decode("utf-8")
    except HTTPError as ex:
        return ex.code, ""


folder = tempfile.mkdtemp()
page = os.path.join(folder, "ASSEMBLY_DISPLAY.html")
with open(page, "wb") as handle:
    handle.write(u"<html><body>first export \u2713</body></html>".encode("utf-8"))

print("sharing")
links = share.share(page, port=18765)
check("it gives a network link, not localhost", links and links[0].startswith("http://")
      and "127.0.0.1" not in links[0], links)
port = links[0].rstrip("/").rsplit(":", 1)[1]
code, body = fetch(links[0])
check("the link serves the page", code == 200 and "first export" in body, (code, body))
code, body = fetch("http://127.0.0.1:{}/display".format(port))
check("on this PC too", code == 200 and u"\u2713" in body, (code, body))

with open(page, "wb") as handle:
    handle.write(b"<html><body>second export</body></html>")
code, body = fetch(links[0])
check("a new export shows on refresh", "second export" in body, body)

other = os.path.join(folder, "OTHER.html")
with open(other, "wb") as handle:
    handle.write(b"<html>other job</html>")
again = share.share(other, port=18765)
check("sharing again swaps the page on the same link", again == links, (again, links))
check("and serves the new one", "other job" in fetch(links[0])[1])

check("other paths are not served", fetch("http://127.0.0.1:{}/secret.csv".format(port))[0] == 404)

os.remove(other)
check("a missing page says so", fetch(links[0])[0] == 503)

share.stop()
check("stop ends sharing", not share.is_running())

print("\nFAILURES: {}".format(len(FAILURES)))
sys.exit(1 if FAILURES else 0)
