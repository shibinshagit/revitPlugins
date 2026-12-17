# -*- coding: utf-8 -*-
"""Share the assembly display on the workshop Wi-Fi.

A small web server inside Revit that hands the assembly display page to any
device on the same network: the laptop at the assembly station opens
``http://<this PC>:8765`` in a browser and gets every panel of the last
export, with the same step-by-step simulation.

The page is read from disk on every request, so a new export is picked up
by refreshing the browser. The server runs on background threads until
Revit closes or ``stop()`` is called.

Plain sockets and threads only, so it runs in IronPython 2.7 (pyRevit) and
CPython alike.
"""
from __future__ import print_function

import io
import os
import socket
import threading

DEFAULT_PORT = 8765
PORT_TRIES = 10
FIREWALL_RULE = "UniQube assembly display"

_state = {"server": None, "port": None, "path": None, "thread": None}
_lock = threading.Lock()


def lan_addresses():
    """IPv4 addresses other devices on the network can reach, best first."""
    found = []
    probe = None
    try:
        # No packet is sent: connecting a UDP socket only picks the route.
        probe = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        probe.connect(("10.255.255.255", 1))
        found.append(probe.getsockname()[0])
    except Exception:
        pass
    finally:
        if probe is not None:
            probe.close()
    try:
        for address in socket.gethostbyname_ex(socket.gethostname())[2]:
            if address not in found:
                found.append(address)
    except Exception:
        pass
    usable = [a for a in found if not a.startswith("127.") and not a.startswith("169.254.")]
    private = [a for a in usable if _private(a)]
    return private + [a for a in usable if a not in private]


def _private(address):
    parts = address.split(".")
    if len(parts) != 4:
        return False
    first, second = int(parts[0]), int(parts[1])
    return first == 10 or (first == 192 and second == 168) or (first == 172 and 16 <= second <= 31)


def links():
    """The links to open on the assembly laptop, best first."""
    if _state["server"] is None:
        return []
    return [u"http://{}:{}/".format(a, _state["port"]) for a in lan_addresses()] or \
        [u"http://{}:{}/".format(socket.gethostname(), _state["port"])]


def is_running():
    return _state["server"] is not None


def shared_path():
    return _state["path"]


def share(path, port=DEFAULT_PORT):
    """Serve ``path`` (the assembly display page) on the network and return
    the links. Called again with a new export, it swaps the page in place."""
    if not os.path.isfile(path):
        raise IOError(u"No assembly display at {}".format(path))
    with _lock:
        _state["path"] = path
        if _state["server"] is None:
            server, bound = _bind(port)
            _state["server"], _state["port"] = server, bound
            thread = threading.Thread(target=_serve, args=(server,))
            thread.daemon = True
            thread.start()
            _state["thread"] = thread
    return links()


def firewall_arguments():
    """netsh arguments for the one-time inbound rule, run as administrator.
    Windows blocks incoming connections on domain and private networks
    unless a rule lets them in; public networks stay closed."""
    return (u'advfirewall firewall add rule name="{}" dir=in action=allow protocol=TCP '
            u'localport={}-{} profile=domain,private'
            .format(FIREWALL_RULE, DEFAULT_PORT, DEFAULT_PORT + PORT_TRIES - 1))


def stop():
    with _lock:
        server = _state["server"]
        _state["server"] = None
    if server is not None:
        try:
            server.close()
        except Exception:
            pass


def _bind(port):
    last = None
    for candidate in range(port, port + PORT_TRIES):
        server = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        try:
            server.bind(("0.0.0.0", candidate))
            server.listen(16)
            return server, candidate
        except Exception as ex:
            last = ex
            server.close()
    raise IOError(u"No free port from {} to {}: {}".format(port, port + PORT_TRIES - 1, last))


def _serve(server):
    while _state["server"] is server:
        try:
            client, _address = server.accept()
        except Exception:
            break
        worker = threading.Thread(target=_answer, args=(client,))
        worker.daemon = True
        worker.start()


def _answer(client):
    try:
        client.settimeout(10.0)
        request = b""
        while b"\r\n\r\n" not in request and len(request) < 16384:
            chunk = client.recv(4096)
            if not chunk:
                break
            request += chunk
        line = request.split(b"\r\n", 1)[0].decode("latin-1")
        parts = line.split(" ")
        method = parts[0] if parts else ""
        target = parts[1].split("?", 1)[0] if len(parts) > 1 else "/"
        status, kind, body = _page(method, target)
        head = (u"HTTP/1.1 {}\r\nContent-Type: {}\r\nContent-Length: {}\r\n"
                u"Cache-Control: no-store\r\nConnection: close\r\n\r\n").format(status, kind, len(body))
        client.sendall(head.encode("latin-1") + (body if method != "HEAD" else b""))
    except Exception:
        pass
    finally:
        try:
            client.close()
        except Exception:
            pass


def _page(method, target):
    if method not in ("GET", "HEAD"):
        return "405 Method Not Allowed", "text/plain; charset=utf-8", b"Only GET"
    if target in ("/", "/index.html", "/display", "/ASSEMBLY_DISPLAY.html"):
        path = _state["path"]
        try:
            with io.open(path, "rb") as handle:
                return "200 OK", "text/html; charset=utf-8", handle.read()
        except Exception:
            return ("503 Service Unavailable", "text/plain; charset=utf-8",
                    b"The assembly display is not available. Export the panels again in Revit.")
    if target == "/favicon.ico":
        return "204 No Content", "image/x-icon", b""
    return "404 Not Found", "text/plain; charset=utf-8", b"Not found. Open / for the assembly display."
