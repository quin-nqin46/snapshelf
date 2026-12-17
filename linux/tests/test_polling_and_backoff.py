"""Regressions for persistent missing-daemon, Omarchy adaptive backoff, and ThemeEngine/XituCore polling."""

import io
import json
import re
import shutil
import subprocess
import sys
from pathlib import Path

import pytest

from test_pr3_omarchy_and_dedup import configure_omarchy

LINUX_DIR = Path(__file__).resolve().parents[1]
HELPER_SCRIPT = LINUX_DIR / "xitu_helper.py"


def _qml_block(source, block_type, block_id):
    pattern = rf"{block_type}\s*\{{[^{{}}]*\bid:\s*{re.escape(block_id)}\b"
    match = re.search(pattern, source, re.S)
    assert match is not None, f"missing {block_type} with id {block_id}"
    return _body(source, match.start())


def _body(source, offset):
    start = source.index("{", offset)
    depth = 0
    for idx in range(start, len(source)):
        ch = source[idx]
        if ch == "{":
            depth += 1
        elif ch == "}":
            depth -= 1
            if depth == 0:
                return source[start:idx + 1]
    raise AssertionError(f"unclosed block at {start}")


def test_missing_daemon_protocol_unit(helper, tmp_path, monkeypatch):
    a = tmp_path / "a.png"
    b = tmp_path / "b.png"
    a.write_bytes(b"1")
    b.write_bytes(b"2")
    gone = tmp_path / "gone.png"

    payload = "\n".join([
        json.dumps([str(a), str(b)]),
        "",
        json.dumps([str(a), str(gone), str(b)]),
        "not-json",
        json.dumps({"not": "a-list"}),
        json.dumps([]),
    ]) + "\n"
    out = io.StringIO()
    monkeypatch.setattr(sys, "stdin", io.StringIO(payload))
    monkeypatch.setattr(sys, "stdout", out)

    assert helper.main(["missing-daemon"]) == 0
    lines = [json.loads(line) for line in out.getvalue().splitlines()]
    assert lines == [
        [],
        [str(gone)],
        [],
        [],
        [],
    ]


def test_missing_daemon_subprocess_multiple_batches(tmp_path):
    files = [tmp_path / f"shot_{i}.png" for i in range(4)]
    for path in files:
        path.write_bytes(b"png")

    proc = subprocess.Popen(
        [sys.executable, str(HELPER_SCRIPT), "run", sys.executable, str(HELPER_SCRIPT), "missing-daemon"],
        stdin=subprocess.PIPE,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True,
    )
    try:
        # Batch 1: all files exist.
        proc.stdin.write(json.dumps([str(p) for p in files]) + "\n")
        proc.stdin.flush()
        assert json.loads(proc.stdout.readline()) == []

        # Batch 2: delete one file externally, verify same process detects it.
        files[1].unlink()
        proc.stdin.write(json.dumps([str(p) for p in files]) + "\n")
        proc.stdin.flush()
        assert json.loads(proc.stdout.readline()) == [str(files[1])]

        # Batch 3: delete another file and re-check remaining paths.
        files[3].unlink()
        proc.stdin.write(json.dumps([str(files[0]), str(files[2]), str(files[3])]) + "\n")
        proc.stdin.flush()
        assert json.loads(proc.stdout.readline()) == [str(files[3])]

        proc.stdin.close()
        assert proc.wait(timeout=5) == 0
    finally:
        if proc.poll() is None:
            proc.kill()
            proc.wait(timeout=5)


def test_omarchy_watch_adaptive_backoff_and_reset(helper, tmp_path, monkeypatch):
    palette = helper.omarchy_palette
    if palette.tomllib is None:
        pytest.skip("TOML parser unavailable")
    override = configure_omarchy(tmp_path, "#000000", "#ffffff")
    values = []
    sleeps = []

    class WatchFinished(Exception):
        pass

    def fake_sleep(seconds):
        sleeps.append(seconds)
        step = len(sleeps) - 1
        # Steps 0..6: idle after initial load -> 0.5, 1.0, 2.0, 4.0, 8.0, 15.0, 15.0
        if step == 6:
            # Trigger a broken partial write to verify immediate reset to 0.5 and 4-retry window.
            override.write_text("[popups\n", encoding="utf-8")
        # Steps 7..10: 4 retry attempts stay at 0.5s; step 11 backs off to 1.0s.
        if step == 11:
            # Atomic valid replacement resets backoff immediately to 0.5s again.
            replacement = override.with_suffix(".new")
            replacement.write_text('[popups]\nbackground = "#222222"\n', encoding="utf-8")
            replacement.replace(override)
        if step == 14:
            raise WatchFinished

    monkeypatch.setattr(palette.time, "sleep", fake_sleep)
    with pytest.raises(WatchFinished):
        palette.watch(tmp_path, values.append)

    assert sleeps == [
        0.5, 1.0, 2.0, 4.0, 8.0, 15.0, 15.0,
        0.5, 0.5, 0.5, 0.5, 1.0,
        0.5, 1.0, 2.0,
    ]
    assert [(v["name"], v["surface"]) for v in values] == [
        ("test-theme", "#000000"),
        ("test-theme", "#222222"),
    ]


def test_theme_engine_removes_5s_blocking_reloads():
    source = (LINUX_DIR / "ThemeEngine.qml").read_text(encoding="utf-8")

    for view_id in ("accentQml", "accentState", "schemeFile"):
        block = _qml_block(source, "FileView", view_id)
        assert "blockLoading: false" in block
        assert "blockLoading: true" not in block
        assert "watchChanges: true" in block

    kde_watch = _qml_block(source, "Process", "kdeWatch")
    assert "onExited:" in kde_watch
    assert "restartKdeWatch.start()" in kde_watch

    restart_timer = _qml_block(source, "Timer", "restartKdeWatch")
    assert "interval: 5000" in restart_timer
    assert "repeat: false" in restart_timer
    assert "reloadAccent" not in restart_timer
    assert "schemeFile.reload" not in restart_timer

    fallback = _qml_block(source, "Timer", "themeFallback")
    assert "interval: 60000" in fallback
    assert "running: true" in fallback and "repeat: true" in fallback
    assert "engine.reloadAccent()" in fallback and "schemeFile.reload()" in fallback
    accent = source.split("function reloadAccent()", 1)[1].split("}", 1)[0]
    assert "accentQml.reload()" in accent and "accentState.reload()" in accent
    other = source.replace(fallback, "")
    assert "engine.reloadAccent()" not in other and "schemeFile.reload()" not in other


def test_xitu_core_uses_persistent_missing_daemon_and_gated_polling():
    source = (LINUX_DIR / "XituCore.qml").read_text(encoding="utf-8")

    prune_proc = _qml_block(source, "Process", "pruneProc")
    assert '"run"' in prune_proc
    assert '"missing-daemon"' in prune_proc
    assert "stdinEnabled: true" in prune_proc
    assert "takeOffPath" in prune_proc
    assert "root.save()" in prune_proc

    prune_timer = _qml_block(source, "Timer", "pruneTimer")
    assert "60000" in prune_timer
    assert "root.checkMissing()" in prune_timer
    assert '"missing"' not in source


@pytest.mark.skipif(not shutil.which("node"), reason="requires node")
def test_missing_races_and_daemon_recovery():
    """Run the actual QML handlers with deterministic process and timer doubles."""
    source = (LINUX_DIR / "XituCore.qml").read_text(encoding="utf-8")
    proc = _qml_block(source, "Process", "pruneProc")
    timeout = _qml_block(source, "Timer", "pruneTimeout")
    restart = _qml_block(source, "Timer", "restartPrune")
    assert "interval: 15000" in timeout
    assert "pruneProc.running = true" in restart

    def body(text, marker):
        return _body(text, text.index(marker))

    handlers = {
        "checkMissing()": body(source, "    function checkMissing("),
        "setFavorites(pairs)": body(source, "    function setFavorites("),
        "read(line)": body(proc, "            onRead:"),
        "started()": body(proc, "        onStarted:"),
        "exited(exitCode, exitStatus)": body(proc, "        onExited:"),
        "expire()": body(timeout, "        onTriggered:"),
    }
    script = "\n".join(f"function {name} {block}" for name, block in handlers.items())
    script += """
const assert = require('node:assert/strict');
const root = globalThis;
const sent = [], removed = [], delays = [], signals = [], logs = [];
const livePaths = () => ['a', 'b'];
const favJob = { createObject() {} };
const pruneProc = {running:true, write: s => sent.push(JSON.parse(s)), signal: n => signals.push(n)};
const pruneTimeout = {restart(){this.running=true}, stop(){this.running=false}};
const restartPrune = {restart(){this.running=true; delays.push(this.interval)}};
Object.assign(root, {restored:true, version:1, pruneReady:true, prunePending:false,
    pruneQueued:false, pruneDelay:1000, movingPaths:[], checkMissing,
    log:s=>logs.push(s), save(){}, takeOffPath:p=>removed.push(p)});
checkMissing();
setFavorites([{path:'a',want:true}]);
assert.equal(pruneQueued,false);
read('["a"]');
assert.deepEqual(removed,[]);
checkMissing();
assert.deepEqual(sent.at(-1),['b']);
root.version++; // Same path re-hung while the check was in flight.
read('["b"]');
assert.deepEqual(removed,[]);
assert.equal(sent.length,3);
assert.ok(pruneTimeout.running);
expire();
assert.deepEqual(signals,[9]);
read('["b"]'); // Late output before process exit.
assert.deepEqual(removed,[]);
for (let i=0;i<8;i++) {
    pruneProc.running=false;
    exited(1,1);
    assert.ok(pruneQueued);
    if (i === 0) checkMissing();
    assert.equal(pruneProc.running,false);
    restartPrune.running=false;
    pruneProc.running=true;
    started();
    assert.equal(sent.length,4+i);
    assert.ok(prunePending);
}
assert.deepEqual(delays,[1000,2000,4000,8000,16000,32000,60000,60000]);
assert.ok(logs.length>=9);
read('["b"]');
assert.deepEqual(removed,['b']);
assert.equal(pruneDelay,1000);
assert.equal(pruneTimeout.running,false);
"""
    subprocess.run(["node", "-"], input=script, text=True, check=True)


@pytest.mark.skipif(not shutil.which("node"), reason="requires node")
def test_batch_jobs_protect_paths_and_save_once():
    source = (LINUX_DIR / "XituCore.qml").read_text(encoding="utf-8")
    script = ""
    for name in ("setFavorites", "relocate", "takeOffPath"):
        start = source.index("function " + name + "(")
        script += source[start:source.index("{", start)] + _body(source, start) + "\n"
    for job in ("favJob", "trashJob"):
        block = _qml_block(source, "Component", job)
        script += f"function {job}Done(text) " + _body(block, block.index("onStreamFinished:")) + "\n"
    script += """
const assert = require('node:assert/strict');
const root = globalThis, favProc = {}, saves = [];
const rows = [{path:'a'}, {path:'b'}];
const favJob = {createObject(_, props){Object.assign(favProc, props)}};
const lineModel = {count:2, get:i=>rows[i], setProperty(i,k,v){
    assert.deepEqual(movingPaths,['a','b']);
    rows[i][k]=v;
}};
function takeOff(i){rows[i].gone=true}
Object.assign(root, {movingPaths:[], version:0, libraryTick:0, restored:true,
    relocate, takeOffPath, save(){saves.push(rows.filter(r=>!r.gone).map(r=>r.path))}});
setFavorites(rows.map(r=>({path:r.path,want:true})));
assert.deepEqual(movingPaths,['a','b']);
favJobDone('[{"old":"a","new":"x","ok":true},{"old":"b","new":"y","ok":true}]');
assert.deepEqual(movingPaths,[]);
assert.deepEqual(saves,[['x','y']]);
assert.deepEqual([version,libraryTick],[1,1]);
trashJobDone('[{"path":"x","ok":true},{"path":"y","ok":true}]');
assert.deepEqual(saves,[['x','y'],[]]);
assert.deepEqual([version,libraryTick],[2,2]);
trashJobDone('[{"path":"x","ok":true}]');
assert.deepEqual([version,libraryTick,saves.length],[2,3,2]);
"""
    subprocess.run(["node", "-"], input=script, text=True, check=True)
