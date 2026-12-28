"""Regressions for persistent missing-daemon, Omarchy adaptive backoff, and ThemeEngine/XituCore polling."""

import io
import json
import os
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


def test_xitu_core_uses_persistent_worker_and_gated_polling():
    source = (LINUX_DIR / "XituCore.qml").read_text(encoding="utf-8")

    worker_proc = _qml_block(source, "Process", "workerProc")
    assert '"worker"' in worker_proc
    assert '"--watch"' in worker_proc
    assert "stdinEnabled: true" in worker_proc
    assert "handleWorkerLine" in worker_proc

    prune_timer = _qml_block(source, "Timer", "pruneTimer")
    assert "60000" in prune_timer
    assert "root.checkMissing()" in prune_timer
    assert '"missing-daemon"' not in source


def test_worker_subprocess_rpc_roundtrips(tmp_path):
    lib = tmp_path / "library"
    data = tmp_path / "data"
    data.mkdir()
    lib.mkdir()
    (data / "settings.json").write_text(json.dumps({"LibraryPath": str(lib)}), encoding="utf-8")
    f1 = tmp_path / "a.png"
    f2 = tmp_path / "b.png"
    f1.write_bytes(b"1")
    f2.write_bytes(b"2")

    env = dict(os.environ)
    env["XITU_DATA_DIR"] = str(data)
    proc = subprocess.Popen(
        [sys.executable, str(HELPER_SCRIPT), "worker"],
        stdin=subprocess.PIPE,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True,
        env=env,
    )
    try:
        def call(req_id, cmd, args=None):
            proc.stdin.write(json.dumps({"id": req_id, "cmd": cmd, "args": args or {}}) + "\n")
            proc.stdin.flush()
            return json.loads(proc.stdout.readline())

        assert call(1, "save-state", {"paths": [str(f1), str(f2)]})["ok"] is True
        assert call(2, "load-state")["result"] == [str(f1), str(f2)]
        assert call(3, "missing", {"paths": [str(f1), str(f2)]})["result"] == []
        f2.unlink()
        assert call(4, "missing", {"paths": [str(f1), str(f2)]})["result"] == [str(f2)]
        ti = call(5, "theme-init")
        assert ti["ok"] is True and ti["result"]["current"]["id"] == "polaroid-blue"
        assert any(o["id"] == "red-rope" for o in ti["result"]["options"])
        ss = call(6, "settings-set", {"key": "RetentionDays", "value": 90})
        assert ss["ok"] is True and ss["result"]["value"] == 90
        sg = call(7, "settings-get")
        assert sg["ok"] is True and sg["result"]["retentionDays"] == 90 and "themes" not in sg["result"]
        sc = call(8, "scan")
        assert sc["ok"] is True and sc["result"]["items"] == []

        proc.stdin.close()
        assert proc.wait(timeout=5) == 0
    finally:
        if proc.poll() is None:
            proc.kill()
            proc.wait(timeout=5)


@pytest.mark.skipif(not shutil.which("node"), reason="requires node")
def test_missing_races_and_daemon_recovery():
    """Run the actual QML worker RPC handlers with deterministic process and timer doubles."""
    source = (LINUX_DIR / "XituCore.qml").read_text(encoding="utf-8")
    proc = _qml_block(source, "Process", "workerProc")
    timeout = _qml_block(source, "Timer", "pruneTimeout")
    restart = _qml_block(source, "Timer", "restartWorker")
    assert "interval: 15000" in timeout
    assert "workerProc.running = true" in restart

    def body(text, marker):
        return _body(text, text.index(marker))

    handlers = {
        "rpc(cmd, args, onOk, onErr)": body(source, "    function rpc("),
        "flushWorkerQueue()": body(source, "    function flushWorkerQueue("),
        "handleWorkerLine(line)": body(source, "    function handleWorkerLine("),
        "checkMissing()": body(source, "    function checkMissing("),
        "setFavorites(pairs)": body(source, "    function setFavorites("),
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
const workerProc = {running:true, write: s => sent.push(JSON.parse(s)), signal: n => signals.push(n)};
const pruneTimeout = {restart(){this.running=true}, stop(){this.running=false}};
const restartWorker = {restart(){this.running=true; delays.push(this.interval)}};
Object.assign(root, {restored:true, restoreInFlight:false, depsChecked:true, version:1,
    workerReady:true, workerDelay:1000, rpcSeq:0, pendingRpc:{}, workerQueue:[],
    prunePending:false, pruneQueued:false, pruneVersion:-1, movingPaths:[],
    pendingSavePaths:null, saveInFlight:false, sweepInFlight:false, libRootInFlight:false,
    rpc, flushWorkerQueue, handleWorkerLine, checkMissing, flushSave(){},
    log:s=>logs.push(s), save(){}, takeOffPath:p=>removed.push(p), hang(){}, relocate(){return false}});

checkMissing();
const id1 = sent.at(-1).id;
assert.deepEqual(sent.at(-1).args.paths, ['a', 'b']);
setFavorites([{path:'a',want:true}]);
assert.equal(pruneQueued, false);
handleWorkerLine(JSON.stringify({id: id1, ok: true, result: ['a']}));
assert.deepEqual(removed, []);
checkMissing();
const id2 = sent.at(-1).id;
assert.deepEqual(sent.at(-1).args.paths, ['b']);
root.version++; // Same path re-hung while the check was in flight.
handleWorkerLine(JSON.stringify({id: id2, ok: true, result: ['b']}));
assert.deepEqual(removed, []);
assert.equal(sent.at(-1).cmd, 'missing');
assert.ok(pruneTimeout.running);
expire();
assert.deepEqual(signals, [9]);
handleWorkerLine(JSON.stringify({id: sent.at(-1).id, ok: true, result: ['b']})); // Late output before exit.
assert.deepEqual(removed, []);
for (let i=0; i<8; i++) {
    workerProc.running = false;
    exited(1, 1);
    assert.ok(pruneQueued);
    if (i === 0) checkMissing();
    assert.equal(workerProc.running, false);
    restartWorker.running = false;
    workerProc.running = true;
    started();
    assert.ok(prunePending);
}
assert.deepEqual(delays, [1000, 2000, 4000, 8000, 16000, 32000, 60000, 60000]);
assert.ok(logs.length >= 9);
handleWorkerLine(JSON.stringify({id: sent.at(-1).id, ok: true, result: ['b']}));
assert.deepEqual(removed, ['b']);
assert.equal(workerDelay, 1000);
assert.equal(pruneTimeout.running, false);
"""
    subprocess.run(["node", "-"], input=script, text=True, check=True)


@pytest.mark.skipif(not shutil.which("node"), reason="requires node")
def test_batch_jobs_protect_paths_and_save_once():
    source = (LINUX_DIR / "XituCore.qml").read_text(encoding="utf-8")
    script = ""
    for name in ("setFavorites", "trashOwned", "relocate", "takeOffPath"):
        start = source.index("function " + name + "(")
        script += source[start:source.index("{", start)] + _body(source, start) + "\n"
    script += """
const assert = require('node:assert/strict');
const root = globalThis, saves = [], calls = [];
const rows = [{path:'a'}, {path:'b'}];
const lineModel = {count:2, get:i=>rows[i], setProperty(i,k,v){
    assert.deepEqual(movingPaths,['a','b']);
    rows[i][k]=v;
}};
function takeOff(i){rows[i].gone=true}
function rpc(cmd, args, onOk, onErr){ calls.push({cmd, args, onOk, onErr}); }
Object.assign(root, {movingPaths:[], version:0, libraryTick:0, restored:true,
    rpc, relocate, takeOffPath, log(){}, save(){saves.push(rows.filter(r=>!r.gone).map(r=>r.path))}});
setFavorites(rows.map(r=>({path:r.path,want:true})));
assert.deepEqual(movingPaths,['a','b']);
calls.at(-1).onOk([{old:'a',new:'x',ok:true},{old:'b',new:'y',ok:true}]);
assert.deepEqual(movingPaths,[]);
assert.deepEqual(saves,[['x','y']]);
assert.deepEqual([version,libraryTick],[1,1]);
trashOwned(['x','y']);
calls.at(-1).onOk([{path:'x',ok:true},{path:'y',ok:true}]);
assert.deepEqual(saves,[['x','y'],[]]);
assert.deepEqual([version,libraryTick],[2,2]);
trashOwned(['x']);
calls.at(-1).onOk([{path:'x',ok:true}]);
assert.deepEqual([version,libraryTick,saves.length],[2,3,2]);
"""
    subprocess.run(["node", "-"], input=script, text=True, check=True)
