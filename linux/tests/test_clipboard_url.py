"""剪贴板图片链接。HTTP 只连本地测试服务器。"""

import base64
import json
import socket
import threading
from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path

import pytest


def test_collect_image_urls_settings(helper, library, capsys):
    def current():
        assert helper.cmd_settings_get() == 0
        return json.loads(capsys.readouterr().out)["collectImageUrls"]

    assert current() is True
    for invalid in ("false", 0, None):
        helper.set_setting("CollectImageUrls", invalid)
        assert current() is True
    for value, expected in [("0", False), ("TrUe", True), ("1", True), ("FALSE", False)]:
        assert helper.cmd_settings_set("CollectImageUrls", value) == 0
        capsys.readouterr()
        assert helper.load_settings()["CollectImageUrls"] is expected
        assert current() is expected
    assert helper.cmd_settings_set("CollectImageUrls", "yes") == 1
    assert current() is False


@pytest.mark.parametrize("settings,extra", [
    ({"Collect": "screenshots"}, []), ({"Collect": "own"}, []),
    ({"CollectImageUrls": False}, []), ({}, ["image/png"]),
    ({}, ["text/rtf"]), ({}, ["text/uri-list"]),
])
def test_no_text_read(helper, monkeypatch, settings, extra):
    monkeypatch.setattr(helper, "_read_clipboard_text", lambda mime: pytest.fail("读取了纯文本"))
    assert not helper.clip_should_take(["text/plain", *extra], settings)
    assert not helper.clip_should_take(["text/html"], settings)


@pytest.fixture
def clipboard(helper, library, monkeypatch):
    monkeypatch.setattr(helper, "clip_types", lambda: ["UTF8_STRING"])

    def copy(text):
        def read(mime):
            assert mime == "UTF8_STRING"
            return text
        monkeypatch.setattr(helper, "_read_clipboard_text", read)
        return helper.cmd_clip()
    return copy


def check_import(clipboard, url, library, sample_png, capsys):
    assert clipboard(url) == 0
    path = Path(capsys.readouterr().out.strip())
    assert "剪贴板_" in path.name
    assert path.read_bytes() == sample_png
    assert clipboard(url) == 0
    assert capsys.readouterr().out == ""
    assert list(library.rglob("*.png")) == [path]


def test_data_import(clipboard, library, sample_png, capsys):
    url = "data:image/png;base64," + base64.b64encode(sample_png).decode()
    check_import(clipboard, url, library, sample_png, capsys)


@pytest.fixture
def server(helper, monkeypatch, sample_png):
    requests = []

    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            requests.append((self.path, self.headers))
            redirects = {"/private.png": "http://10.0.0.1/a.png", "/loop.png": "/loop.png",
                         "/redirect.png": "/ok.png", "/file.png": "file:///tmp/a.png"}
            if self.path in redirects:
                self.send_response(302)
                self.send_header("Location", redirects[self.path])
                self.end_headers()
                return
            self.send_response(200)
            if self.path in ("/api", "/large"):
                body = b'{"ok":true}'
                size = len(body) if self.path == "/api" else 1024 * 1024 + 1
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(size))
                self.end_headers()
                self.wfile.write(body)
                return
            mime = {"/html.png": "text/html", "/svg.png": "image/svg+xml; charset=UTF-8"}
            self.send_header("Content-Type", mime.get(self.path, "image/png"))
            if self.path != "/stream.png":
                self.send_header("Content-Length", str(len(sample_png)))
            self.end_headers()
            self.wfile.write(sample_png)

        def log_message(self, *args):
            pass

    with HTTPServer(("127.0.0.1", 0), Handler) as httpd:
        resolve = helper._resolve_public_addresses
        local = socket.getaddrinfo(*httpd.server_address, type=socket.SOCK_STREAM)

        def resolve_test(host, port):
            if host == "images.test":
                return local
            assert host == "10.0.0.1"
            return resolve(host, port)

        monkeypatch.setattr(helper, "_resolve_public_addresses", resolve_test)
        thread = threading.Thread(target=httpd.serve_forever, args=(0.01,), daemon=True)
        thread.start()
        try:
            yield requests
        finally:
            httpd.shutdown()
            thread.join()


def test_http_import(clipboard, library, server, sample_png, capsys):
    check_import(clipboard, "http://images.test/redirect.png", library, sample_png, capsys)
    assert [path for path, _ in server] == ["/redirect.png", "/ok.png"] * 2
    for _, headers in server:
        assert headers["Host"] == "images.test"
        assert headers["User-Agent"] == "SnapShelf/1.0"
        assert headers["Accept"] == "image/*,*/*;q=0.8"
        assert "Cookie" not in headers


@pytest.mark.parametrize("name", ["html", "svg", "file", "private", "loop"])
def test_rejected_response(clipboard, library, server, capsys, name):
    assert clipboard(f"http://images.test/{name}.png") == 0
    assert len(server) == (6 if name == "loop" else 1)
    assert capsys.readouterr().out == ""
    assert not list(library.rglob("*.png"))


def test_size_and_invalid_data(helper, monkeypatch, clipboard, library, server, sample_png, capsys):
    monkeypatch.setattr(helper, "FETCH_MAX", len(sample_png) - 1)
    for url in ("http://images.test/ok.png", "http://images.test/stream.png",
                "data:image/png;base64," + base64.b64encode(sample_png).decode(),
                "data:image/png;base64,A", "data:image/png;base64,YWJj"):
        assert clipboard(url) == 0
    assert capsys.readouterr().out == ""
    assert not list(library.rglob("*.png"))


@pytest.mark.parametrize("host", ["127.0.0.1", "169.254.169.254", "10.0.0.1", "198.18.2.170",
                                  "::1", "::ffff:127.0.0.1", "224.0.0.1", "0.0.0.0", "ff02::1"])
def test_private_address(helper, host):
    with pytest.raises(ValueError, match="非公网"):
        helper._resolve_public_addresses(host, 80)


def test_domain_fake_ip_allowed(helper, monkeypatch):
    answers = socket.getaddrinfo("198.18.2.170", 443, type=socket.SOCK_STREAM)
    monkeypatch.setattr(socket, "getaddrinfo", lambda *a, **kw: answers)
    assert helper._resolve_public_addresses("pbs.twimg.com", 443) == answers


def test_mixed_dns(helper, monkeypatch):
    answers = [socket.getaddrinfo(ip, 80, type=socket.SOCK_STREAM)[0]
               for ip in ("8.8.8.8", "127.0.0.1")]
    monkeypatch.setattr(socket, "getaddrinfo", lambda *a, **kw: answers)
    with pytest.raises(ValueError, match="非公网"):
        helper._resolve_public_addresses("mixed.test", 80)


def test_timeout_includes_dns(helper, monkeypatch, clipboard, library, capsys):
    def slow_resolver(host, port):
        threading.Event().wait(0.3)
        pytest.fail("未中止超时解析")

    monkeypatch.setattr(helper, "_resolve_public_addresses", slow_resolver)
    monkeypatch.setattr(helper, "FETCH_TIMEOUT", 0.05)
    assert clipboard("http://slow.test/a.png") == 0
    assert capsys.readouterr().out == ""
    assert "TimeoutError" in helper.LOG_FILE.read_text()
    assert not list(library.rglob("*.png"))


@pytest.mark.parametrize("host", ["[::1]", "[::ffff:127.0.0.1]"])
def test_ipv6_literal(helper, host):
    with pytest.raises(ValueError, match="非公网"):
        helper._download_clipboard_image(f"http://{host}/a.png")


def test_x_photo_normalization(helper):
    for host in helper.X_PHOTO_HOSTS:
        url = f"https://{host.upper()}/User_1/STATUS/123/PHOTO/4/?format=jpg#secret"
        assert helper.parse_clipboard_image_url(url) == ("x_photo", "User_1/status/123/photo/4")
    for user in ("a" * 31, "a-b", "K"):
        assert helper.parse_clipboard_image_url(f"https://x.com/{user}/status/1/photo/1") is None


FIRST = "http://images.test/first.png"
SECOND = "http://images.test/ok.png"
VIDEO = {"type": "video", "url": "http://images.test/video.mp4"}
PHOTO = {"type": "photo", "url": SECOND}
IMAGE = {"type": "image", "url": SECOND}


@pytest.mark.parametrize("media,index", [
    ({"all": [PHOTO]}, 1),
    ({"all": [{"type": "photo", "url": FIRST}, PHOTO]}, 2),
    ({"all": [VIDEO, PHOTO], "photos": [{"url": FIRST}]}, 2),
    ({"all": [VIDEO], "photos": [{"url": SECOND}]}, 1),
])
def test_fx_photo(helper, media, index):
    assert helper._extract_fxtwitter_photo_url({"tweet": {"media": media}}, index) == SECOND


@pytest.mark.parametrize("payload,index", [
    ({"media_extended": [VIDEO, IMAGE, {"type": "image", "url": FIRST}]}, 2),
    ({"media_extended": [VIDEO, IMAGE]}, 1),
    ({"mediaURLs": [FIRST, SECOND]}, 2),
])
def test_vx_photo(helper, payload, index):
    assert helper._extract_vxtwitter_photo_url(payload, index) == SECOND


@pytest.mark.parametrize("failure", ["network", "json", "missing", "download"])
def test_x_photo_fallback(helper, monkeypatch, clipboard, library, server, sample_png, capsys, failure):
    calls = []

    def fetch(url):
        calls.append(url)
        if len(calls) == 1:
            if failure == "network":
                raise OSError("secret")
            if failure == "json":
                return json.loads("invalid")
            if failure == "missing":
                return {}
            return {"tweet": {"media": {"all": [VIDEO, {"type": "photo", "url": "http://images.test/html.png"}]}}}
        return {"media_extended": [VIDEO, IMAGE]}

    monkeypatch.setattr(helper, "_fetch_public_json", fetch)
    assert clipboard("https://x.com/User/status/123/photo/2?s=20&t=secret#private") == 0
    assert calls == ["https://api.fxtwitter.com/User/status/123", "https://api.vxtwitter.com/User/status/123"]
    assert [path for path, _ in server] == (["/html.png", "/ok.png"] if failure == "download" else ["/ok.png"])
    path = Path(capsys.readouterr().out.strip())
    assert path.name.startswith("剪贴板_")
    assert path.read_bytes() == sample_png
    assert list(library.rglob("*.png")) == [path]


@pytest.mark.parametrize("failure", ["network", "video", "index", "url", "mime"])
def test_x_photo_silent_failure(helper, monkeypatch, clipboard, library, server, capsys, failure):
    calls = []

    def fetch(url):
        calls.append(url)
        if failure == "network":
            raise ValueError("secret")
        if failure == "video":
            return {"tweet": {"media": {"all": [VIDEO]}}, "media_extended": [VIDEO]}
        target = {"url": "file:///secret", "mime": "http://images.test/html.png"}.get(failure, FIRST)
        return {"tweet": {"media": {"photos": [{"url": target}]}}, "mediaURLs": [target]}

    monkeypatch.setattr(helper, "_fetch_public_json", fetch)
    index = 2 if failure == "index" else 1
    assert clipboard(f"https://twitter.com/User/status/123/photo/{index}?t=secret") == 0
    assert len(calls) == 2
    assert len(server) == (2 if failure == "mime" else 0)
    assert capsys.readouterr().out == ""
    assert not list(library.rglob("*.png"))
    log = helper.LOG_FILE.read_text()
    assert "X 图片链接解析失败" in log
    assert "secret" not in log and "http" not in log


def test_public_json(helper, server):
    assert helper._fetch_public_json("http://images.test/api") == {"ok": True}
    _, headers = server[0]
    assert headers["Accept"] == "application/json"
    assert headers["User-Agent"] == "SnapShelf/1.0"
    assert "Cookie" not in headers
    with pytest.raises(ValueError, match="过大"):
        helper._fetch_public_json("http://images.test/large")
    with pytest.raises(ValueError, match="非公网"):
        helper._fetch_public_json("http://images.test/private.png")


def test_x_photo_primary(helper, monkeypatch, clipboard, library, server, sample_png, capsys):
    calls = []

    def fetch(url):
        calls.append(url)
        return {"tweet": {"media": {"all": [VIDEO, PHOTO]}}}

    monkeypatch.setattr(helper, "_fetch_public_json", fetch)
    check_import(clipboard, "https://x.com/User/status/123/photo/2?s=20&t=secret", library, sample_png, capsys)
    assert calls == ["https://api.fxtwitter.com/User/status/123"] * 2


def test_x_photo_total_timeout(helper, monkeypatch, clipboard, capsys):
    calls = []

    def slow_api(url):
        calls.append(url)
        threading.Event().wait(0.3)
        pytest.fail("未中止超时请求")

    monkeypatch.setattr(helper, "_fetch_public_json", slow_api)
    monkeypatch.setattr(helper, "FETCH_TIMEOUT", 0.05)
    assert clipboard("https://x.com/User/status/123/photo/1") == 0
    assert len(calls) == 1
    assert capsys.readouterr().out == ""
    assert "X 图片链接解析失败" in helper.LOG_FILE.read_text()
