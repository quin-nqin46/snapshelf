import QtQuick
import Quickshell
import Quickshell.Io
import "layout.js" as L

// 系图的后台：绳上条目、图库导入、截图文件夹与剪贴板监听、图库窗口、ipc。
// 统一由单个常驻 Python worker 进程通过 JSON-lines RPC 与推送事件驱动，避免高频起解释器。
Scope {
    id: root

    property string dir: Qt.resolvedUrl(".").toString().replace("file://", "").replace(/\/$/, "")
    readonly property string helper: dir + "/xitu_helper.py"
    readonly property string pythonBin: Quickshell.env("XITU_PYTHON") || "python3"
    readonly property string home: Quickshell.env("HOME")

    property bool followCaelestia: true
    property bool standalone: false
    readonly property string uiOverride: {
        var mode = Quickshell.env("XITU_UI");
        return mode === "rope" || mode === "drawer" ? mode : "";
    }
    signal popRequested(string path, var screen)   // 新图到达：指定屏或聚焦屏展开
    signal peekRequested()             // 挂回几张：聚焦屏展开一会儿
    signal toggleRequested()           // 快捷键
    signal quitRequested()             // ipc quit：独立运行时退出；并进 Caelestia 时不理

    ThemeEngine {
        id: themeEngine
        shell: root
        helper: root.helper
        pythonBin: root.pythonBin
        home: root.home
        followCaelestia: root.followCaelestia
        followKde: desktop.isKWin
    }
    property alias theme: themeEngine

    Desktop { id: desktop }
    property alias desktop: desktop
    readonly property bool debugReveal: Quickshell.env("XITU_DEBUG_REVEAL") === "1"
    Component.onCompleted: log("桌面后端：" + desktop.kind)

    property int version: 0
    property int fallingCount: 0
    property bool restored: false
    property bool restoreInFlight: false
    property bool depsChecked: false
    property int libraryTick: 0
    property int activeShelfCount: 0
    readonly property bool shelfActive: activeShelfCount > 0 || gallery.visible

    // ---- 常驻 worker RPC 状态 ----
    property bool workerReady: false
    property int workerDelay: 1000
    property int rpcSeq: 0
    property var pendingRpc: ({})
    property var workerQueue: []

    property bool prunePending: false
    property bool pruneQueued: false
    property int pruneVersion: -1
    property var movingPaths: []
    property var pendingSavePaths: null
    property bool saveInFlight: false
    property bool sweepInFlight: false
    property bool libRootInFlight: false

    onToggleRequested: checkMissing()
    onPeekRequested: checkMissing()

    function noteShelfVisible(visible) {
        if (visible) {
            activeShelfCount++;
            checkMissing();
            pruneTimer.restart();
        } else {
            activeShelfCount = Math.max(0, activeShelfCount - 1);
        }
    }

    function rpc(cmd, args, onOk, onErr) {
        var id = ++rpcSeq;
        pendingRpc[id] = { onOk: onOk || null, onErr: onErr || null };
        var line = JSON.stringify({ id: id, cmd: cmd, args: args || {} }) + "\n";
        if (workerReady && workerProc.running) {
            workerProc.write(line);
        } else {
            workerQueue.push({ id: id, line: line });
            if (!workerProc.running && !restartWorker.running) workerProc.running = true;
        }
        return id;
    }

    function flushWorkerQueue() {
        if (!workerReady || !workerProc.running || workerQueue.length === 0) return;
        var q = workerQueue;
        workerQueue = [];
        for (var i = 0; i < q.length; i++) workerProc.write(q[i].line);
    }

    function handleWorkerLine(line) {
        var msg;
        try { msg = JSON.parse(line); }
        catch (e) {
            root.log("常驻助手响应无效，重启助手");
            workerReady = false;
            workerProc.signal(9);
            return;
        }
        if (!msg || typeof msg !== "object") return;
        workerDelay = 1000;
        if (msg.event === "hang") {
            if (msg.path) root.hang(msg.path, false);
            return;
        }
        if (msg.event === "log") {
            if (msg.message) root.log(msg.message);
            return;
        }
        if (msg.id === undefined || msg.id === null) return;
        var cb = pendingRpc[msg.id];
        delete pendingRpc[msg.id];
        if (!cb) return;
        if (msg.ok) {
            if (cb.onOk) cb.onOk(msg.result);
        } else {
            if (cb.onErr) cb.onErr(msg.error || "");
            else if (msg.error) root.log(msg.error);
        }
    }

    function checkMissing() {
        if (!restored) return;
        var paths = livePaths().filter(path => movingPaths.indexOf(path) < 0);
        if (paths.length === 0) return;
        if (!workerProc.running || !workerReady || prunePending) {
            pruneQueued = true;
            if (!workerProc.running && !restartWorker.running) workerProc.running = true;
            return;
        }
        pruneVersion = version;
        prunePending = true;
        pruneTimeout.restart();
        rpc("missing", { paths: paths }, gone => {
            if (!root.prunePending) return;
            pruneTimeout.stop();
            root.prunePending = false;
            if (!Array.isArray(gone)) {
                root.log("缺失检查响应无效，重启助手");
                root.workerReady = false;
                root.pruneQueued = true;
                workerProc.signal(9);
                return;
            }
            if (root.pruneVersion !== root.version) {
                root.pruneQueued = true;
            } else {
                var removed = false;
                for (var i = 0; i < gone.length; i++) {
                    if (root.movingPaths.indexOf(gone[i]) >= 0) continue;
                    root.log("文件不见了，取下 " + gone[i]);
                    root.takeOffPath(gone[i]);
                    removed = true;
                }
                if (removed) {
                    root.version++;
                    root.save();
                }
            }
            if (root.pruneQueued) {
                root.pruneQueued = false;
                root.checkMissing();
            }
        }, () => {
            pruneTimeout.stop();
            if (root.prunePending) {
                root.prunePending = false;
                root.pruneQueued = true;
            }
        });
    }

    ListModel { id: lineModel }
    property alias line: lineModel

    readonly property int capacity: {
        var n = L.MaxItemsCap;
        for (var i = 0; i < Quickshell.screens.length; i++)
            n = Math.min(n, L.capacity(Quickshell.screens[i].width));
        return n;
    }

    function log(msg) { console.log("[xitu] " + msg); }

    function uid() { return Date.now().toString(36) + Math.random().toString(36).slice(2, 8); }

    function livePaths() {
        var out = [];
        for (var i = 0; i < lineModel.count; i++) {
            var e = lineModel.get(i);
            if (!e.gone) out.push(e.path);
        }
        return out;
    }

    // 单写者串行保存 state.json：合并连续触发的快照，保证最新状态原子落盘且不乱序。
    function flushSave() {
        if (saveInFlight || pendingSavePaths === null) return;
        var snapshot = pendingSavePaths;
        pendingSavePaths = null;
        saveInFlight = true;
        rpc("save-state", { paths: snapshot }, () => {
            root.saveInFlight = false;
            if (root.pendingSavePaths !== null) root.flushSave();
        }, err => {
            root.saveInFlight = false;
            if (err) root.log(err);
            if (root.pendingSavePaths === null) root.pendingSavePaths = snapshot;
            if (root.workerReady) root.flushSave();
        });
    }

    function save() {
        pendingSavePaths = livePaths();
        flushSave();
    }

    // 挂上一张（已经在图库里的）图。quiet：恢复时不弹出绳子
    function hang(path, quiet, screen) {
        path = String(path).trim();
        if (path === "") return;
        if (livePaths().indexOf(path) >= 0) {
            log("已在绳上，跳过 " + path);
            return;
        }
        lineModel.append({ entryId: uid(), path: path, tilt: Math.random() * 5 - 2.5, gone: false });
        var live = livePaths();
        while (live.length > capacity) {
            log("超出容量，取下最老的 " + live[0]);
            takeOffPath(live[0]);
            live = livePaths();
        }
        version++;
        if (!quiet) libraryTick++;
        if (restored) save();
        if (!quiet) {
            log("挂上 " + path);
            popNew(path, screen);
        }
    }

    function indexOfId(id) {
        for (var i = 0; i < lineModel.count; i++)
            if (lineModel.get(i).entryId === id) return i;
        return -1;
    }

    // 从绳上拿掉，不删文件。卡片先播下落，播完再从列表移除。
    function takeOff(i) {
        if (i < 0 || lineModel.get(i).gone) return;
        lineModel.setProperty(i, "gone", true);
        fallingCount++;
        var id = lineModel.get(i).entryId;
        purgeLater.createObject(root, { entryId: id });
    }

    function takeOffPath(path) {
        for (var i = 0; i < lineModel.count; i++) {
            var e = lineModel.get(i);
            if (!e.gone && e.path === path) { takeOff(i); return true; }
        }
        return false;
    }

    function discard(id) {
        var i = indexOfId(id);
        if (i < 0) return;
        log("取下 " + lineModel.get(i).path);
        takeOff(i);
        version++;
        save();
        checkMissing();
    }

    function clear() {
        var live = livePaths();
        if (live.length === 0) return;
        for (var i = 0; i < lineModel.count; i++)
            if (!lineModel.get(i).gone) takeOff(i);
        version++;
        save();
        log("清空绳子");
    }

    function moveEntry(id, slot) {
        var from = indexOfId(id);
        if (from < 0) return;
        var liveIdx = [];
        for (var i = 0; i < lineModel.count; i++)
            if (!lineModel.get(i).gone) liveIdx.push(i);
        slot = Math.max(0, Math.min(liveIdx.length - 1, slot));
        var to = liveIdx[slot];
        if (to === from) return;
        lineModel.move(from, to, 1);
        version++;
        save();
        log("换位置 → " + slot);
        checkMissing();
    }

    function copyFile(path) { checkMissing(); rpc("copy", { path: path }); }
    function openFile(path) { checkMissing(); Quickshell.execDetached(["xdg-open", path]); }
    function revealFile(path) { checkMissing(); rpc("reveal", { path: path }); }

    function saveAs(path) {
        checkMissing();
        rpc("save-as", { path: path }, out => {
            if (out) root.log("另存为 " + out);
        }, msg => {
            if (!msg) return;
            root.log(msg);
            Quickshell.execDetached(["notify-send", "-a", "系图", "另存为", msg]);
        });
    }

    // ---- 编辑：同 Windows 长按 / 「用画图编辑」。编辑器存回原文件后刷新卡片缩略图 ----
    property var thumbRevs: ({})
    property int thumbTick: 0
    property var editWatches: ({})

    function thumbRev(path) { return thumbTick >= 0 ? (thumbRevs[path] || 0) : 0; }

    function bumpThumb(path) {
        thumbRevs[path] = (thumbRevs[path] || 0) + 1;
        thumbTick++;
        libraryTick++;
        log("编辑后刷新 " + path);
    }

    function editFile(path) {
        checkMissing();
        rpc("edit", { path: path }, name => { if (name) root.log("编辑器 " + name); });
        if (editWatches[path]) { editWatches[path].restartLife(); return; }
        editWatches[path] = editWatch.createObject(root, { file: path });
    }

    Component {
        id: editWatch
        Scope {
            id: watchScope
            property string file
            readonly property string dirName: file.substring(0, file.lastIndexOf("/"))
            readonly property string baseName: file.substring(file.lastIndexOf("/") + 1)
            function restartLife() { life.restart(); }
            Process {
                running: true
                command: [root.pythonBin, root.helper, "run", "inotifywait", "-m", "-q", "-e", "close_write,moved_to", "--format", "%f", watchScope.dirName]
                stdout: SplitParser {
                    onRead: line => { if (line === watchScope.baseName) settle.restart(); }
                }
            }
            Timer { id: settle; interval: 300; onTriggered: root.bumpThumb(watchScope.file) }
            Timer {
                id: life
                interval: 3600 * 1000
                running: true
                onTriggered: {
                    delete root.editWatches[watchScope.file];
                    watchScope.destroy();
                }
            }
        }
    }

    function relocate(oldPath, newPath, tick, deferSave) {
        var changed = false;
        if (newPath && oldPath !== newPath) {
            for (var i = 0; i < lineModel.count; i++) {
                if (lineModel.get(i).path === oldPath) {
                    lineModel.setProperty(i, "path", newPath);
                    changed = true;
                }
            }
            if (changed && !deferSave) {
                version++;
                if (restored) save();
                log("绳上路径改为 " + newPath);
            }
        }
        if (tick !== false) libraryTick++;
        return changed;
    }

    function setFavorite(path, on) {
        setFavorites([{ path: path, want: !!on }]);
    }

    function setFavorites(pairs) {
        if (!pairs || pairs.length === 0) return;
        var items = [];
        for (var i = 0; i < pairs.length; i++) {
            movingPaths.push(pairs[i].path);
            items.push({ path: pairs[i].path, want: !!pairs[i].want });
        }
        function finish(results) {
            var changed = false;
            try {
                if (Array.isArray(results)) {
                    for (var i = 0; i < results.length; i++) {
                        var item = results[i];
                        if (item && item.ok && item["new"] && root.relocate(item.old, item["new"], false, true))
                            changed = true;
                        else if (item && !item.ok && item.error)
                            root.log(item.error);
                    }
                }
            } finally {
                for (var j = 0; j < items.length; j++) {
                    var index = root.movingPaths.indexOf(items[j].path);
                    if (index >= 0) root.movingPaths.splice(index, 1);
                }
                if (changed) {
                    root.version++;
                    if (root.restored) root.save();
                }
                root.libraryTick++;
            }
        }
        rpc("favorite-batch", { items: items }, finish, err => {
            if (err) root.log("favorite-batch 失败：" + err);
            finish(null);
        });
    }

    function trashOwned(paths) {
        if (!paths || paths.length === 0) return;
        function finish(results) {
            var changed = false;
            try {
                if (Array.isArray(results)) {
                    for (var i = 0; i < results.length; i++) {
                        var item = results[i];
                        if (item && item.ok && item.path && root.takeOffPath(item.path))
                            changed = true;
                        else if (item && !item.ok && item.error)
                            root.log(item.error);
                    }
                }
            } finally {
                if (changed) {
                    root.version++;
                    root.save();
                }
                root.libraryTick++;
            }
        }
        rpc("trash-batch", { paths: paths }, finish, err => {
            if (err) root.log("trash-batch 失败：" + err);
            finish(null);
        });
    }

    function hangBack(paths) {
        for (var i = 0; i < paths.length; i++) hang(paths[i], true);
        checkMissing();
        peekRequested();
    }

    function openGallery() {
        checkMissing();
        desktop.withFocusedScreen(screen => { if (screen) gallery.toggle(screen); });
    }
    function showGallery(screen) { checkMissing(); gallery.showOn(screen); }
    function closeGallery() { gallery.requestClose(); }
    function openSettings() { gallery.requestClose("settings"); settingsWin.show(); }
    function popNew(path, screen) { popRequested(path, screen || null); }

    Component {
        id: purgeLater
        Timer {
            property string entryId
            interval: L.FallSeconds * 1000 + 80
            running: true
            onTriggered: {
                var i = root.indexOfId(entryId);
                if (i >= 0) lineModel.remove(i, 1);
                root.fallingCount = Math.max(0, root.fallingCount - 1);
                root.version++;
                destroy();
            }
        }
    }

    // ---- 自带截图：Ctrl+Shift+A 的桌面绑定调用 ipc capture ----
    property var flyHandler: null
    property bool capturePending: false
    property string captureScreenName: ""
    property var preparedCapture: null
    function flightHandled(shot, screen) {
        if (!flyHandler) return false;
        try { return !!flyHandler(shot, screen); } catch (e) { log("飞行失败：" + e); return false; }
    }

    function capture() {
        if (capturePending || captureProc.running || prepareProc.running) return;
        capturePending = true;
        desktop.withFocusedScreen(screen => {
            if (!screen) {
                root.capturePending = false;
                root.log("当前没有可截图的屏幕");
                return;
            }
            root.captureScreenName = screen.name;
            if (desktop.isKWin) {
                prepareProc.ready = false;
                prepareProc.command = [root.pythonBin, root.helper, "capture-prepare", screen.name]
                    .concat([screen.x, screen.y, screen.width, screen.height, screen.devicePixelRatio].map(String));
                prepareProc.running = true;
            } else {
                root.startLegacyCapture();
            }
            root.capturePending = false;
        });
    }

    function startLegacyCapture() {
        captureProc.command = [root.pythonBin, helper, "capture"];
        captureProc.running = true;
    }

    function releaseCapture() {
        preparedCapture = null;
        if (prepareProc.running) prepareProc.write("done\n");
    }

    Process {
        id: prepareProc
        property bool ready: false
        stdinEnabled: true
        stdout: SplitParser {
            onRead: line => {
                var shot;
                try { shot = JSON.parse(line); }
                catch (e) {
                    root.log("capture-prepare 读不懂：" + e);
                    root.releaseCapture();
                    return;
                }
                if (!desktop.screenNamed(shot.screen)) {
                    root.releaseCapture();
                    return;
                }
                prepareProc.ready = true;
                root.preparedCapture = shot;
            }
        }
        stderr: StdioCollector {
            onStreamFinished: if (text.trim() !== "") root.log(text.trim())
        }
        onExited: {
            if (!ready || root.preparedCapture) {
                root.preparedCapture = null;
                root.startLegacyCapture();
            }
        }
    }

    CaptureSelection {
        shot: root.preparedCapture
        hostScreen: desktop.screenNamed(root.captureScreenName)
        accent: themeEngine.galleryAccent
        kwin: desktop.isKWin
        onHostScreenChanged: if (!hostScreen && root.preparedCapture) root.releaseCapture()
        onCanceled: root.releaseCapture()
        onImageFailed: {
            root.releaseCapture();
            root.startLegacyCapture();
        }
        onSelected: box => {
            var frozen = root.preparedCapture;
            root.preparedCapture = null;
            captureProc.cropping = true;
            captureProc.command = [root.pythonBin, root.helper, "capture-crop", frozen.path]
                .concat([box.x, box.y, box.width, box.height, frozen.scale, frozen.scaleY,
                         frozen.x, frozen.y].map(String));
            captureProc.running = true;
        }
    }

    Process {
        id: captureProc
        property bool cropping: false
        onExited: {
            if (cropping) {
                cropping = false;
                root.releaseCapture();
            }
        }
        stdout: StdioCollector {
            onStreamFinished: {
                var t = text.trim();
                if (t === "") return;
                var shot;
                try { shot = JSON.parse(t); } catch (e) { root.log("capture 读不懂：" + t); return; }
                if (!shot.path) return;
                var screen = desktop.screenNamed(root.captureScreenName);
                if (root.flightHandled(shot, screen)) return;
                root.hang(shot.path, false, screen);
            }
        }
        stderr: StdioCollector {
            onStreamFinished: {
                var msg = text.trim();
                if (msg === "") return;
                root.log(msg);
                Quickshell.execDetached(["notify-send", "-a", "系图", "系图截图", msg]);
            }
        }
    }

    function importFile(file, source, fromFolder, created) {
        rpc("import", { path: file, source: source || "文件", auto: !!fromFolder, created: !!created }, p => {
            if (p) root.hang(p, false);
        });
    }

    function isImagePath(path) {
        return /\.(png|jpe?g|bmp|gif|webp|tiff?)$/i.test(String(path));
    }

    function fileUrlToPath(u) {
        var m = /^file:\/\/(?:localhost)?(\/.*)$/i.exec(String(u));
        if (!m) return "";
        try { return decodeURIComponent(m[1]); } catch (e) { return m[1]; }
    }

    // 拖进绳子的一批地址。有本地图片就只进那些；否则图片网址走 fetch；
    // 都没有再惰性读取 image/* 字节（避免命中本地文件或图片网址时白做 Base64）。
    function ingestDrop(urls, b64OrFn) {
        var files = [];
        var remote = [];
        var dataB64 = "";
        for (var i = 0; i < urls.length; i++) {
            var u = String(urls[i]).trim();
            if (u === "" || u.charAt(0) === "#") continue;
            if (/^file:/i.test(u)) {
                var path = fileUrlToPath(u);
                if (path !== "" && isImagePath(path)) files.push(path);
                else log("拖入跳过非图片 " + (path || u));
            } else if (/^https?:\/\//i.test(u)) {
                remote.push(u);
            } else if (/^data:image\//i.test(u) && dataB64 === "") {
                var comma = u.indexOf(",");
                if (comma > 0 && /;base64/i.test(u.slice(0, comma)))
                    dataB64 = u.slice(comma + 1).replace(/\s/g, "");
            }
        }
        if (files.length > 0) {
            for (var f = 0; f < files.length; f++) importFile(files[f], "拖入");
            return true;
        }
        var imageRemote = [];
        for (var r = 0; r < remote.length; r++) {
            var bare = remote[r].split("?")[0].split("#")[0];
            if (isImagePath(bare)) imageRemote.push(remote[r]);
        }
        if (imageRemote.length > 0) {
            for (var a = 0; a < imageRemote.length; a++) {
                log("拖入网址 " + imageRemote[a]);
                rpc("fetch", { url: imageRemote[a] }, p => { if (p) root.hang(p, false); });
            }
            return true;
        }
        var b64 = typeof b64OrFn === "function" ? b64OrFn() : (b64OrFn || "");
        var payload = b64 || dataB64;
        if (payload !== "") {
            log("拖入图像数据");
            rpc("import-b64", { source: "拖入", payload: payload }, p => { if (p) root.hang(p, false); });
            return true;
        }
        if (remote.length > 0) {
            for (var b = 0; b < remote.length; b++) {
                log("拖入网址 " + remote[b]);
                rpc("fetch", { url: remote[b] }, p => { if (p) root.hang(p, false); });
            }
            return true;
        }
        return false;
    }

    function openLibrary() {
        if (libRootInFlight) return;
        libRootInFlight = true;
        rpc("library-root", {}, p => {
            root.libRootInFlight = false;
            if (p) Quickshell.execDetached(["sh", "-c", "mkdir -p \"$1\" && exec xdg-open \"$1\"", "sh", p]);
        }, () => { root.libRootInFlight = false; });
    }

    // ---- 统一常驻助手（含截图目录与剪贴板监听 + 所有图库/状态/主题/设置 RPC） ----
    Process {
        id: workerProc
        running: true
        stdinEnabled: true
        command: [root.pythonBin, root.helper, "worker", "--watch"]
        stdout: SplitParser {
            onRead: line => root.handleWorkerLine(line)
        }
        stderr: StdioCollector {
            onStreamFinished: if (text.trim() !== "") root.log(text.trim())
        }
        onStarted: {
            root.workerReady = true;
            root.flushWorkerQueue();
            if (!root.restored && !root.restoreInFlight) {
                root.restoreInFlight = true;
                root.rpc("load-state", {}, paths => {
                    root.restoreInFlight = false;
                    if (Array.isArray(paths)) {
                        for (var i = 0; i < paths.length; i++)
                            if (String(paths[i]).trim() !== "") root.hang(paths[i], true);
                    }
                    root.restored = true;
                    root.log("恢复 " + root.livePaths().length + " 张");
                }, err => {
                    root.restoreInFlight = false;
                    if (err) root.log("恢复状态失败：" + err);
                    root.restored = true;
                });
            }
            if (!root.depsChecked) {
                root.depsChecked = true;
                root.rpc("check-deps", { notify: true });
            }
            if (root.pendingSavePaths !== null) root.flushSave();
            if (root.pruneQueued) {
                root.pruneQueued = false;
                root.checkMissing();
            }
        }
        onExited: (exitCode, exitStatus) => {
            pruneTimeout.stop();
            root.workerReady = false;
            if (root.prunePending) {
                root.prunePending = false;
                root.pruneQueued = true;
            }
            root.saveInFlight = false;
            root.restoreInFlight = false;
            root.sweepInFlight = false;
            root.libRootInFlight = false;
            var queuedIds = {};
            for (var i = 0; i < root.workerQueue.length; i++) queuedIds[root.workerQueue[i].id] = true;
            var stale = root.pendingRpc;
            root.pendingRpc = {};
            for (var id in stale) {
                if (queuedIds[id]) {
                    root.pendingRpc[id] = stale[id];
                } else if (stale[id] && stale[id].onErr) {
                    stale[id].onErr("常驻助手已重启");
                }
            }
            root.log("常驻助手退出 (" + exitCode + "/" + exitStatus + ")，" + root.workerDelay + " ms 后重试");
            restartWorker.interval = root.workerDelay;
            restartWorker.restart();
            root.workerDelay = Math.min(60000, root.workerDelay * 2);
        }
    }

    Timer {
        id: restartWorker
        repeat: false
        onTriggered: workerProc.running = true
    }

    Timer {
        id: pruneTimer
        interval: root.shelfActive ? 3000 : 60000
        running: root.restored
        repeat: true
        onTriggered: root.checkMissing()
    }

    Timer {
        id: pruneTimeout
        interval: 15000
        repeat: false
        onTriggered: {
            if (!root.prunePending) return;
            root.log("缺失检查超时，重启助手");
            root.workerReady = false;
            root.pruneQueued = true;
            root.prunePending = false;
            workerProc.signal(9);
        }
    }

    // ---- 过期清理：同 Windows 版 Retention.cs，启动 1 分钟后一次，之后每 6 小时 ----
    Timer {
        id: sweepTimer
        interval: 60 * 1000
        running: root.restored
        repeat: true
        onTriggered: {
            interval = 6 * 3600 * 1000;
            if (root.sweepInFlight) return;
            root.sweepInFlight = true;
            root.rpc("sweep", { keep: root.livePaths() }, n => {
                root.sweepInFlight = false;
                var count = parseInt(n) || 0;
                if (count > 0) {
                    root.log("清理过期 " + count + " 张");
                    root.libraryTick++;
                }
            }, err => {
                root.sweepInFlight = false;
                if (err) root.log(err);
            });
        }
    }

    // ---- 快捷键入口 ----
    IpcHandler {
        target: "xitu"
        function toggle(): void { root.toggleRequested(); }
        function peek(): void { root.peekRequested(); }
        function clear(): void { root.clear(); }
        function hang(path: string): void { root.importFile(path, "文件"); }
        function openLibrary(): void { root.openLibrary(); }
        function gallery(): void { root.openGallery(); }
        function closeGallery(): void { root.closeGallery(); }
        function settings(): void { root.openSettings(); }
        function capture(): void { root.capture(); }
        function quit(): void { root.quitRequested(); }
        function setTheme(id: string): void { themeEngine.setTheme(id); }
        function themes(): string { return themeEngine.themes(); }
        function nextTheme(): void { themeEngine.nextTheme(); }
        function appInfo(): string { return JSON.stringify({ dir: root.dir, python: root.pythonBin }); }
    }

    GalleryWindow {
        id: gallery
        shell: root
    }

    SettingsWindow {
        id: settingsWin
        shell: root
    }
}
