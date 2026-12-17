"""进图库：解码、命名、去重、各个 import 入口。"""

import base64
import io
import ipaddress
import json
import os
import socket
import threading
from datetime import datetime
from http.server import BaseHTTPRequestHandler, HTTPServer

import pytest
from PIL import Image

from conftest import make_image


# ---- to_png ----

def test_to_png_keeps_png_bytes_unchanged(helper, sample_png):
    assert helper.to_png(sample_png) == sample_png


def test_to_png_converts_jpeg(helper, sample_jpeg):
    out = helper.to_png(sample_jpeg)
    with Image.open(io.BytesIO(out)) as im:
        assert im.format == "PNG"
        assert im.size == (8, 6)


def test_to_png_converts_cmyk_to_rgba(helper):
    out = helper.to_png(make_image("JPEG", mode="CMYK"))
    with Image.open(io.BytesIO(out)) as im:
        assert im.format == "PNG"
        assert im.mode == "RGBA"


def test_to_png_rejects_truncated_png(helper):
    big = make_image("PNG", size=(64, 64), color=(1, 2, 3))
    with pytest.raises(helper.ImageDecodeError):
        helper.to_png(big[: len(big) // 2])


def test_to_png_rejects_garbage(helper):
    with pytest.raises(helper.ImageDecodeError):
        helper.to_png(b"not an image")


# ---- 命名 ----

WHEN = datetime(2026, 3, 4, 5, 6, 7)


def test_unique_named_counts_from_two(helper, tmp_path):
    d = tmp_path / "2026-03"
    first = helper.unique_named(d, "截图", WHEN)
    assert first.name == "截图_20260304_050607.png"
    first.write_bytes(b"x")
    second = helper.unique_named(d, "截图", WHEN)
    assert second.name == "截图_20260304_050607_2.png"
    second.write_bytes(b"x")
    assert helper.unique_named(d, "截图", WHEN).name == "截图_20260304_050607_3.png"


def test_unique_path_uses_month_folder(helper, tmp_path):
    p = helper.unique_path(tmp_path, "文件", WHEN)
    assert p.parent == tmp_path / "2026-03"


@pytest.mark.parametrize("name, ok", [
    ("截图_20260304_050607.png", True),
    ("剪贴板_20260304_050607_12.PNG", True),
    ("其他_20260304_050607.png", True),
    ("截图_2026034_050607.png", False),
    ("random.png", False),
    ("截图_20260304_050607.jpg", False),
])
def test_name_pattern(helper, name, ok):
    assert (helper.NAME_PATTERN.match(name) is not None) == ok


def test_is_owned(helper, library):
    (library / "2026-03").mkdir()
    (library / "收藏").mkdir()
    (library / "misc").mkdir()
    assert helper.is_owned(library / "2026-03" / "截图_20260304_050607.png")
    assert helper.is_owned(library / "收藏" / "截图_20260304_050607.png")
    assert not helper.is_owned(library / "misc" / "截图_20260304_050607.png")
    assert not helper.is_owned(library / "2026-03" / "holiday.png")
    assert not helper.is_owned(library / "截图_20260304_050607.png")
    assert not helper.is_owned(library.parent / "2026-03" / "截图_20260304_050607.png")


# ---- import_bytes ----

def test_import_bytes_writes_png_into_month_folder(helper, library, sample_png):
    p = helper.import_bytes(sample_png, "截图", WHEN)
    assert p == library / "2026-03" / "截图_20260304_050607.png"
    assert p.read_bytes() == sample_png
    assert not p.with_suffix(".tmp").exists()


def test_import_bytes_dedupes_same_content(helper, library, sample_png):
    first = helper.import_bytes(sample_png, "截图", WHEN)
    second = helper.import_bytes(sample_png, "剪贴板", datetime(2026, 5, 1))
    assert second == first
    assert len(list(helper.owned_files(library))) == 1


def test_import_bytes_dedupes_after_jpeg_conversion(helper, library, sample_jpeg):
    first = helper.import_bytes(sample_jpeg, "拖入", WHEN)
    assert helper.import_bytes(sample_jpeg, "拖入", WHEN) == first


def test_import_bytes_different_content_gets_suffix(helper, library):
    a = helper.import_bytes(make_image(color=(1, 1, 1)), "截图", WHEN)
    b = helper.import_bytes(make_image(color=(2, 2, 2)), "截图", WHEN)
    assert a.name == "截图_20260304_050607.png"
    assert b.name == "截图_20260304_050607_2.png"


def test_import_bytes_unknown_label_becomes_other(helper, library, sample_png):
    p = helper.import_bytes(sample_png, "whatever", WHEN)
    assert p.name.startswith("其他_")


def test_import_bytes_bad_data_returns_none(helper, library):
    assert helper.import_bytes(b"\x89PNG\r\n\x1a\nbroken", "截图", WHEN) is None
    assert list(library.rglob("*")) == []


def test_hash_cache_is_written_and_reused(helper, library, sample_png, monkeypatch):
    helper.import_bytes(sample_png, "截图", WHEN)
    other = make_image(color=(9, 9, 9))
    helper.import_bytes(other, "截图", WHEN)
    helper.find_by_hash(library, "0" * 64)   # 刚写进去的那张这时才进缓存
    assert len(json.loads(helper.HASH_CACHE.read_text(encoding="utf-8"))) == 2
    # 缓存命中后不该再读文件内容
    calls = []
    real = helper.sha256_bytes
    monkeypatch.setattr(helper, "sha256_bytes", lambda d: calls.append(len(d)) or real(d))
    helper.find_by_hash(library, real(sample_png))
    assert calls == []


# ---- 命令入口 ----

def test_cmd_import_uses_file_mtime(helper, library, tmp_path, sample_png, capsys):
    src = tmp_path / "shot.png"
    src.write_bytes(sample_png)
    stamp = WHEN.timestamp()
    os.utime(src, (stamp, stamp))
    assert helper.cmd_import(str(src), "截图") == 0
    out = capsys.readouterr().out.strip()
    assert out == str(library / "2026-03" / "截图_20260304_050607.png")


def test_cmd_import_owned_file_returns_itself(helper, library, sample_png, capsys):
    p = helper.import_bytes(sample_png, "截图", WHEN)
    capsys.readouterr()
    assert helper.cmd_import(str(p), "文件") == 0
    assert capsys.readouterr().out.strip() == str(p.resolve())


def test_cmd_import_bad_file_fails(helper, library, tmp_path, capsys):
    src = tmp_path / "bad.png"
    src.write_bytes(b"nope")
    assert helper.cmd_import(str(src), "文件") == 1
    assert "解不开" in capsys.readouterr().err


def test_cmd_import_b64(helper, library, sample_png, monkeypatch, capsys):
    monkeypatch.setattr("sys.stdin", io.TextIOWrapper(io.BytesIO(base64.b64encode(sample_png))))
    assert helper.cmd_import_b64("拖入") == 0
    out = capsys.readouterr().out.strip()
    assert os.path.basename(out).startswith("拖入_")


def test_cmd_import_b64_empty(helper, library, monkeypatch, capsys):
    monkeypatch.setattr("sys.stdin", io.TextIOWrapper(io.BytesIO(b"")))
    assert helper.cmd_import_b64("拖入") == 1


# ---- fetch ----

@pytest.mark.parametrize("url", ["file:///etc/passwd", "ftp://example.com/a.png", "http://", "a.png"])
def test_fetch_rejects_non_http(helper, url, capsys):
    assert helper.cmd_fetch(url) == 1
    assert "http(s)" in capsys.readouterr().err


@pytest.fixture
def image_server(helper, sample_png, monkeypatch):
    for var in ("http_proxy", "HTTP_PROXY", "https_proxy", "HTTPS_PROXY", "all_proxy", "ALL_PROXY"):
        monkeypatch.delenv(var, raising=False)
    real_is_public = helper._is_public_ip

    def _allow_loopback(addr):
        try:
            ip = ipaddress.ip_address(addr)
            if getattr(ip, "ipv4_mapped", None) is not None:
                ip = ip.ipv4_mapped
            if ip.is_loopback:
                return True
        except ValueError:
            pass
        return real_is_public(addr)

    monkeypatch.setattr(helper, "_is_public_ip", _allow_loopback)
    routes = {
        "/a.png": ("image/png", sample_png),
        "/page.html": ("text/html", b"<html></html>"),
    }

    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            if self.path == "/to-file":
                self.send_response(302)
                self.send_header("Location", "file:///etc/passwd")
                self.end_headers()
                return
            if self.path.startswith("/loop/"):
                n = int(self.path.rsplit("/", 1)[1])
                self.send_response(302)
                self.send_header("Location", f"/loop/{n + 1}")
                self.end_headers()
                return
            ctype, body = routes.get(self.path, ("text/plain", b""))
            self.send_response(200 if self.path in routes else 404)
            self.send_header("Content-Type", ctype)
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

        def log_message(self, *args):
            pass

    server = HTTPServer(("127.0.0.1", 0), Handler)
    t = threading.Thread(target=server.serve_forever, daemon=True)
    t.start()
    yield f"http://127.0.0.1:{server.server_port}"
    server.shutdown()


def test_fetch_downloads_into_library(helper, library, image_server, sample_png, capsys):
    assert helper.cmd_fetch(image_server + "/a.png") == 0
    out = capsys.readouterr().out.strip()
    assert os.path.basename(out).startswith("拖入_")
    with open(out, "rb") as f:
        assert f.read() == sample_png
    assert list((helper.DATA / "fetch-tmp").iterdir()) == []


def test_fetch_rejects_non_image(helper, library, image_server, capsys):
    assert helper.cmd_fetch(image_server + "/page.html") == 1
    assert "不是图片" in capsys.readouterr().err


def test_fetch_refuses_redirect_to_file(helper, library, image_server, capsys):
    assert helper.cmd_fetch(image_server + "/to-file") == 1
    assert list(library.rglob("*.png")) == []


def test_fetch_rejects_oversized(helper, library, image_server, monkeypatch, capsys):
    monkeypatch.setattr(helper, "FETCH_MAX", 10)
    assert helper.cmd_fetch(image_server + "/a.png") == 1
    assert "30 MB" in capsys.readouterr().err


def test_fetch_caps_redirect_count(helper, library, image_server, capsys):
    assert helper.cmd_fetch(image_server + "/loop/0") == 1
    assert list(library.rglob("*.png")) == []


# ---- SSRF 防护 ----

@pytest.mark.parametrize("url, resolved_ips", [
    ("http://127.0.0.1/a.png", ["127.0.0.1"]),
    ("http://localhost/a.png", ["127.0.0.1"]),
    ("http://[::1]/a.png", ["::1"]),
    ("http://169.254.169.254/latest/meta-data/", ["169.254.169.254"]),
    ("http://10.0.0.1/a.png", ["10.0.0.1"]),
    ("http://172.16.0.1/a.png", ["172.16.0.1"]),
    ("http://192.168.1.1/a.png", ["192.168.1.1"]),
    ("http://[::ffff:127.0.0.1]/a.png", ["::ffff:127.0.0.1"]),
    ("http://224.0.0.1/a.png", ["224.0.0.1"]),
    ("http://0.0.0.0/a.png", ["0.0.0.0"]),
    ("http://dual.example.com/a.png", ["93.184.216.34", "127.0.0.1"]),
    ("http://dual-private.example.com/a.png", ["93.184.216.34", "10.0.0.1"]),
])
def test_fetch_blocks_non_global_ips(helper, library, monkeypatch, capsys, url, resolved_ips):
    def fake_getaddrinfo(host, port, *args, **kwargs):
        out = []
        for ip in resolved_ips:
            if ":" in ip:
                out.append((socket.AF_INET6, socket.SOCK_STREAM, 6, "", (ip, port, 0, 0)))
            else:
                out.append((socket.AF_INET, socket.SOCK_STREAM, 6, "", (ip, port)))
        return out

    connect_called = []

    class FailSocket:
        def __init__(self, *args, **kwargs):
            connect_called.append((args, kwargs))
            raise AssertionError("should not open socket to non-global IP")

    monkeypatch.setattr(helper.socket, "getaddrinfo", fake_getaddrinfo)
    monkeypatch.setattr(helper.socket, "socket", FailSocket)
    assert helper.cmd_fetch(url) == 1
    assert connect_called == []
    assert "非公网" in capsys.readouterr().err
    assert list(library.rglob("*.png")) == []


def test_fetch_blocks_loopback_server_and_redirect(helper, library, sample_png, capsys):
    hits = []

    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            hits.append(self.path)
            if self.path == "/redir":
                self.send_response(302)
                self.send_header("Location", "/canary.png")
                self.end_headers()
                return
            self.send_response(200)
            self.send_header("Content-Type", "image/png")
            self.send_header("Content-Length", str(len(sample_png)))
            self.end_headers()
            self.wfile.write(sample_png)

        def log_message(self, *args):
            pass

    server = HTTPServer(("127.0.0.1", 0), Handler)
    t = threading.Thread(target=server.serve_forever, daemon=True)
    t.start()
    try:
        base = f"http://127.0.0.1:{server.server_port}"
        assert helper.cmd_fetch(base + "/canary.png") == 1
        assert helper.cmd_fetch(base + "/redir") == 1
        assert hits == []
        assert list(library.rglob("*.png")) == []
    finally:
        server.shutdown()


def test_fetch_blocks_302_redirect_from_public_host_to_loopback(helper, library, sample_png, monkeypatch, capsys):
    loopback_hits = []
    public_hits = []

    class LoopbackHandler(BaseHTTPRequestHandler):
        def do_GET(self):
            loopback_hits.append(self.path)
            self.send_response(200)
            self.send_header("Content-Type", "image/png")
            self.send_header("Content-Length", str(len(sample_png)))
            self.end_headers()
            self.wfile.write(sample_png)

        def log_message(self, *args):
            pass

    loopback_srv = HTTPServer(("127.0.0.1", 0), LoopbackHandler)
    t_lb = threading.Thread(target=loopback_srv.serve_forever, daemon=True)
    t_lb.start()

    class PublicHandler(BaseHTTPRequestHandler):
        def do_GET(self):
            public_hits.append(self.path)
            self.send_response(302)
            self.send_header("Location", f"http://127.0.0.1:{loopback_srv.server_port}/secret.png")
            self.end_headers()

        def log_message(self, *args):
            pass

    public_srv = HTTPServer(("127.0.0.1", 0), PublicHandler)
    t_pub = threading.Thread(target=public_srv.serve_forever, daemon=True)
    t_pub.start()

    real_getaddrinfo = socket.getaddrinfo
    real_socket_cls = socket.socket

    def fake_getaddrinfo(host, port, *args, **kwargs):
        if host == "public.example.com":
            return [(socket.AF_INET, socket.SOCK_STREAM, 6, "", ("93.184.216.34", port))]
        return real_getaddrinfo(host, port, *args, **kwargs)

    class ReroutePublicSocket(real_socket_cls):
        def connect(self, address):
            if address == ("93.184.216.34", public_srv.server_port):
                return super().connect(("127.0.0.1", public_srv.server_port))
            return super().connect(address)

    try:
        monkeypatch.setattr(helper.socket, "getaddrinfo", fake_getaddrinfo)
        monkeypatch.setattr(helper.socket, "socket", ReroutePublicSocket)
        assert helper.cmd_fetch(f"http://public.example.com:{public_srv.server_port}/go") == 1
        assert public_hits == ["/go"]
        assert loopback_hits == []
        assert "非公网" in capsys.readouterr().err
        assert list(library.rglob("*.png")) == []
    finally:
        public_srv.shutdown()
        loopback_srv.shutdown()


def test_fetch_pins_ip_preserves_host_header_and_blocks_rebinding(helper, library, sample_png, monkeypatch, capsys):
    seen_hosts = []
    connected_addrs = []

    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            seen_hosts.append(self.headers.get("Host"))
            self.send_response(200)
            self.send_header("Content-Type", "image/png")
            self.send_header("Content-Length", str(len(sample_png)))
            self.end_headers()
            self.wfile.write(sample_png)

        def log_message(self, *args):
            pass

    srv = HTTPServer(("127.0.0.1", 0), Handler)
    t = threading.Thread(target=srv.serve_forever, daemon=True)
    t.start()

    calls = [0]
    real_socket_cls = socket.socket

    def rebinding_getaddrinfo(host, port, *args, **kwargs):
        calls[0] += 1
        if calls[0] == 1:
            return [(socket.AF_INET, socket.SOCK_STREAM, 6, "", ("93.184.216.34", port))]
        # 模拟二次解析时 DNS 重绑定到回环
        return [(socket.AF_INET, socket.SOCK_STREAM, 6, "", ("127.0.0.1", port))]

    class RecordingSocket(real_socket_cls):
        def connect(self, address):
            connected_addrs.append(address)
            if address == ("93.184.216.34", srv.server_port):
                return super().connect(("127.0.0.1", srv.server_port))
            return super().connect(address)

    try:
        monkeypatch.setattr(helper.socket, "getaddrinfo", rebinding_getaddrinfo)
        monkeypatch.setattr(helper.socket, "socket", RecordingSocket)
        assert helper.cmd_fetch(f"http://rebind.example.com:{srv.server_port}/pic.png") == 0
        # 只解析一次并直接连到已校验 IP，同时保留原始 Host 头
        assert calls[0] == 1
        assert connected_addrs == [("93.184.216.34", srv.server_port)]
        assert seen_hosts == [f"rebind.example.com:{srv.server_port}"]
    finally:
        srv.shutdown()


def test_pinned_https_connection_preserves_sni_server_hostname(helper, monkeypatch):
    connected = []
    wrapped = []

    class FakeSocket:
        def settimeout(self, t):
            pass

        def connect(self, address):
            connected.append(address)

        def close(self):
            pass

    class FakeContext:
        def wrap_socket(self, sock, server_hostname=None):
            wrapped.append((sock, server_hostname))
            return sock

    monkeypatch.setattr(
        helper.socket,
        "getaddrinfo",
        lambda host, port, *a, **kw: [(socket.AF_INET, socket.SOCK_STREAM, 6, "", ("93.184.216.34", port))],
    )
    monkeypatch.setattr(helper.socket, "socket", lambda *a, **kw: FakeSocket())

    conn = helper._PinnedHTTPSConnection("images.example.com", 443, context=FakeContext())
    conn.connect()
    assert connected == [("93.184.216.34", 443)]
    assert len(wrapped) == 1
    assert wrapped[0][1] == "images.example.com"


def test_fetch_ignores_ambient_proxy_env(helper, library, monkeypatch, capsys):
    proxy_hits = []

    class ProxyHandler(BaseHTTPRequestHandler):
        def do_GET(self):
            proxy_hits.append(self.path)
            self.send_response(200)
            self.send_header("Content-Type", "image/png")
            self.end_headers()

        def log_message(self, *args):
            pass

    proxy_srv = HTTPServer(("127.0.0.1", 0), ProxyHandler)
    t = threading.Thread(target=proxy_srv.serve_forever, daemon=True)
    t.start()
    try:
        proxy_url = f"http://127.0.0.1:{proxy_srv.server_port}"
        monkeypatch.setenv("HTTP_PROXY", proxy_url)
        monkeypatch.setenv("http_proxy", proxy_url)
        assert helper.cmd_fetch("http://127.0.0.1/secret.png") == 1
        assert proxy_hits == []
    finally:
        proxy_srv.shutdown()
