import QtQuick
import Quickshell
import Quickshell.Io
import "layout.js" as L

// 系图的后台：绳上条目、图库导入、截图文件夹与剪贴板监听、图库窗口、ipc。
// 不建抽屉或绳子窗口；界面由外面的壳（本目录 shell.qml，或 Caelestia 外壳的 xitu 模块）
// 接 popRequested / peekRequested / toggleRequested 自己决定在哪块屏上显示。
// dir 是本目录的真实路径；经软链接加载时 Qt.resolvedUrl 指向链接处，由外面传进来。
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
    signal quitRequested()             // ipc quit：独立运行时退出；并进 Caelestia 时不理，免得把整个外壳关掉

    ThemeEngine {
        id: themeEngine
        helper: root.helper
        pythonBin: root.pythonBin
        home: root.home
        followCaelestia: root.followCaelestia
        followKde: desktop.isKWin
    }
    property alias theme: themeEngine

    // 聚焦屏、全屏判断（Hyprland / Sway / KWin / 其他 wlroots 系 / 兜底），见 Desktop.qml
    Desktop { id: desktop }
    property alias desktop: desktop
    // 测试用：XITU_DEBUG_REVEAL=1 时每次放下 / 因全屏不放下绳子都记一行日志（没法截屏的桌面靠它判断）
    readonly property bool debugReveal: Quickshell.env("XITU_DEBUG_REVEAL") === "1"
    Component.onCompleted: log("桌面后端：" + desktop.kind)

    property int version: 0
    property int fallingCount: 0
    property bool restored: false
    property int libraryTick: 0
    property int activeShelfCount: 0
    readonly property bool shelfActive: activeShelfCount > 0 || gallery.visible
    property bool pruneReady: false
    property bool prunePending: false
    property bool pruneQueued: false
    property int pruneVersion: -1
    property int pruneDelay: 1000
    // 同一路径可能有多个并行收藏任务，每次退出只移除一项。
    property var movingPaths: []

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

    function checkMissing() {
        if (!restored) return;
        var paths = livePaths().filter(path => movingPaths.indexOf(path) < 0);
        if (paths.length === 0) return;
        if (!pruneProc.running) {
            pruneQueued = true;
            if (!restartPrune.running) pruneProc.running = true;
            return;
        }
        if (!pruneReady || prunePending) {
            pruneQueued = true;
            return;
        }
        pruneVersion = version;
        prunePending = true;
        pruneTimeout.restart();
        pruneProc.write(JSON.stringify(paths) + "\n");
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
    property var pendingSavePaths: null
    Process {
        id: stateSaveProc
        stderr: StdioCollector {
            onStreamFinished: if (text.trim() !== "") root.log(text.trim())
        }
        onExited: {
            if (root.pendingSavePaths !== null) root.flushSave();
        }
    }

    function flushSave() {
        if (stateSaveProc.running || pendingSavePaths === null) return;
        var snapshot = pendingSavePaths;
        pendingSavePaths = null;
        stateSaveProc.command = [root.pythonBin, root.helper, "save-state"].concat(snapshot);
        stateSaveProc.running = true;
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

    // 清空绳子（Windows 托盘「清空绳子」）。文件留在图库。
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

    function copyFile(path) { checkMissing(); Quickshell.execDetached([root.pythonBin, helper, "copy", path]); }
    function openFile(path) { checkMissing(); Quickshell.execDetached(["xdg-open", path]); }
    function revealFile(path) { checkMissing(); Quickshell.execDetached([root.pythonBin, helper, "reveal", path]); }

    // 另存为：助手弹 zenity / kdialog 的保存对话框，复制一份过去（同 Windows GrabArea.SaveAs）
    function saveAs(path) { checkMissing(); saveAsJob.createObject(root, { file: path }); }

    Component {
        id: saveAsJob
        Process {
            id: saveProc
            property string file
            running: true
            command: [root.pythonBin, root.helper, "save-as", file]
            stdout: StdioCollector { onStreamFinished: if (text.trim() !== "") root.log("另存为 " + text.trim()) }
            stderr: StdioCollector {
                onStreamFinished: {
                    var msg = text.trim();
                    if (msg === "") return;
                    root.log(msg);
                    Quickshell.execDetached(["notify-send", "-a", "系图", "另存为", msg]);
                }
            }
            onExited: saveProc.destroy()
        }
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
        editJob.createObject(root, { file: path });
        if (editWatches[path]) { editWatches[path].restartLife(); return; }
        editWatches[path] = editWatch.createObject(root, { file: path });
    }

    Component {
        id: editJob
        Process {
            id: editProc
            property string file
            running: true
            command: [root.pythonBin, root.helper, "edit", file]
            stdout: StdioCollector { onStreamFinished: if (text.trim() !== "") root.log("编辑器 " + text.trim()) }
            stderr: StdioCollector { onStreamFinished: if (text.trim() !== "") root.log(text.trim()) }
            onExited: editProc.destroy()
        }
    }

    // 盯着图片所在的文件夹（编辑器常先写临时文件再改名），名字对上就刷新。一小时后不再盯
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
            // 编辑器一次保存可能连写几下，停 300 毫秒再刷新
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

    // 收藏移动之后绳上的路径要跟着改，否则卡片还指着旧文件。tick 为 false 时先不通知图库，一批做完再通知。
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
        favJob.createObject(root, { payload: JSON.stringify(items) });
    }

    function trashOwned(paths) {
        if (!paths || paths.length === 0) return;
        trashJob.createObject(root, { payload: JSON.stringify(paths) });
    }

    // 挂回绳上。已经在绳上的跳过，最后统一展开一次。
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
    // 设置是普通窗口，图库浮层在它上面一层，先关图库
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

    // 把一个文件交给助手进图库，成功后挂上
    Component {
        id: importJob
        Process {
            property string file
            property string source
            property bool fromFolder: false
            property bool created: false
            running: true
            command: fromFolder ? [root.pythonBin, root.helper, "auto-import", file].concat(created ? ["--created"] : [])
                          : [root.pythonBin, root.helper, "import", file, source]
            stdout: StdioCollector {
                onStreamFinished: {
                    var p = text.trim();
                    if (p !== "") root.hang(p, false);
                }
            }
            stderr: StdioCollector {
                onStreamFinished: if (text.trim() !== "") root.log(text.trim());
            }
            onExited: destroy()
        }
    }

    // ---- 自带截图：Ctrl+Shift+A 的桌面绑定调用 ipc capture ----
    // 壳把 flyHandler 设成一个函数(shot, screen) → bool：接手飞行就返回 true，落地后自己调 hang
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
        importJob.createObject(root, { file: file, source: source, fromFolder: !!fromFolder, created: !!created });
    }

    Component {
        id: fetchJob
        Process {
            property string url
            running: true
            command: [root.pythonBin, root.helper, "fetch", url]
            stdout: StdioCollector {
                onStreamFinished: {
                    var p = text.trim();
                    if (p !== "") root.hang(p, false);
                }
            }
            stderr: StdioCollector {
                onStreamFinished: if (text.trim() !== "") root.log(text.trim());
            }
            onExited: destroy()
        }
    }

    Component {
        id: b64Job
        Process {
            property string payload
            stdinEnabled: true
            running: true
            command: [root.pythonBin, root.helper, "import-b64", "拖入"]
            stdout: StdioCollector {
                onStreamFinished: {
                    var p = text.trim();
                    if (p !== "") root.hang(p, false);
                }
            }
            stderr: StdioCollector {
                onStreamFinished: if (text.trim() !== "") root.log(text.trim());
            }
            onStarted: {
                write(payload);
                stdinEnabled = false;
            }
            onExited: destroy()
        }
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
    // 都没有再收 image/* 字节。返回有没有收下一件。
    function ingestDrop(urls, b64) {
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
                fetchJob.createObject(root, { url: imageRemote[a] });
            }
            return true;
        }
        var payload = b64 || dataB64;
        if (payload !== "") {
            log("拖入图像数据");
            b64Job.createObject(root, { payload: payload });
            return true;
        }
        if (remote.length > 0) {
            for (var b = 0; b < remote.length; b++) {
                log("拖入网址 " + remote[b]);
                fetchJob.createObject(root, { url: remote[b] });
            }
            return true;
        }
        return false;
    }

    function openLibrary() {
        if (libRoot.running) return;
        libRoot.running = true;
    }

    // ---- 启动：恢复上次绳上的照片 ----
    Process {
        running: true
        command: [root.pythonBin, root.helper, "load-state"]
        stdout: StdioCollector {
            onStreamFinished: {
                var lines = text.split("\n");
                for (var i = 0; i < lines.length; i++)
                    if (lines[i].trim() !== "") root.hang(lines[i], true);
                root.restored = true;
                root.log("恢复 " + root.livePaths().length + " 张");
            }
        }
    }

    // ---- 启动时查一遍依赖：缺必需的（wl-clipboard、inotify-tools 等）弹一次通知，见 xitu_helper.py check-deps ----
    Process {
        running: true
        command: [root.pythonBin, root.helper, "check-deps", "--notify"]
    }

    // ---- 截图文件夹：新文件进图库并挂上 ----
    Process {
        id: folderWatch
        running: true
        // 文件夹由助手定（XITU_SCREENSHOT_DIR、XDG_SCREENSHOTS_DIR，或「图片」下的 Screenshots / 屏幕截图 和「图片」根目录），
        // 只盯已有的，不替用户建文件夹。见 xitu_helper.py screenshot-dirs / watch-shots
        command: [root.pythonBin, root.helper, "run", root.pythonBin, root.helper, "watch-shots"]
        stdout: SplitParser {
            onRead: line => {
                // 走 auto-import：设置 Collect 为 own 时助手不收。
                // 优先解析 JSON 事件 {"event","path"}，并兼容旧版 "EVENT\tpath" 或纯路径。
                var event = "";
                var path = line;
                if (line.length > 0 && line.charAt(0) === "{") {
                    try {
                        var ev = JSON.parse(line);
                        event = String(ev.event || "");
                        path = String(ev.path || "");
                    } catch (e) {
                        return;
                    }
                } else {
                    var sep = line.indexOf("\t");
                    if (sep >= 0) {
                        event = line.slice(0, sep);
                        path = line.slice(sep + 1);
                    }
                }
                if (/\.(png|jpe?g|webp)$/i.test(path)) root.importFile(path, "截图", true, event === "CREATE");
            }
        }
        onExited: restartFolder.start()
    }
    Timer { id: restartFolder; interval: 5000; onTriggered: folderWatch.running = true }

    // ---- 剪贴板：每次变化助手看一眼，是图片（且不是自己刚复制的、不带文字格式）才进图库 ----
    Process {
        id: clipWatch
        running: true
        command: [root.pythonBin, root.helper, "run", "wl-paste", "--watch", root.pythonBin, root.helper, "clip"]
        stdout: SplitParser {
            // wl-paste --watch 一启动就会对现有内容跑一次，那张不算新截图
            onRead: line => { if (clipArmed.armed) root.hang(line, false); }
        }
        onExited: restartClip.start()
    }
    Timer { id: restartClip; interval: 5000; onTriggered: { clipArmed.armed = false; clipArmed.restart(); clipWatch.running = true; } }
    Timer { id: clipArmed; property bool armed: false; interval: 2000; running: true; onTriggered: armed = true }

    // ---- 文件被删或移走：从绳上取下（常驻助手，展开或操作时立即查，隐藏时 60 秒兜底） ----
    Timer {
        id: pruneTimer
        interval: root.shelfActive ? 3000 : 60000
        running: root.restored
        repeat: true
        onTriggered: root.checkMissing()
    }
    Process {
        id: pruneProc
        running: root.restored
        stdinEnabled: true
        command: [root.pythonBin, root.helper, "run", root.pythonBin, root.helper, "missing-daemon"]
        stdout: SplitParser {
            onRead: line => {
                if (!root.prunePending) return;
                pruneTimeout.stop();
                root.prunePending = false;
                var gone;
                try {
                    gone = JSON.parse(line);
                } catch (e) {
                    gone = null;
                }
                if (!Array.isArray(gone)) {
                    root.log("缺失检查响应无效，重启助手");
                    root.pruneReady = false;
                    root.pruneQueued = true;
                    pruneProc.signal(9);
                    return;
                }
                root.pruneDelay = 1000;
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
            }
        }
        onStarted: {
            root.pruneReady = true;
            root.prunePending = false;
            if (root.pruneQueued) {
                root.pruneQueued = false;
                root.checkMissing();
            }
        }
        onExited: (exitCode, exitStatus) => {
            pruneTimeout.stop();
            root.pruneReady = false;
            if (root.prunePending) root.pruneQueued = true;
            root.prunePending = false;
            if (!root.restored) return;
            root.log("缺失检查助手退出 (" + exitCode + "/" + exitStatus + ")，" + root.pruneDelay + " ms 后重试");
            restartPrune.interval = root.pruneDelay;
            restartPrune.restart();
            root.pruneDelay = Math.min(60000, root.pruneDelay * 2);
        }
    }
    Timer {
        id: pruneTimeout
        interval: 15000
        repeat: false
        onTriggered: {
            if (!root.prunePending) return;
            root.log("缺失检查超时，重启助手");
            root.pruneReady = false;
            root.pruneQueued = true;
            root.prunePending = false;
            pruneProc.signal(9);
        }
    }
    Timer {
        id: restartPrune
        repeat: false
        onTriggered: if (root.restored) pruneProc.running = true
    }

    // ---- 过期清理：同 Windows 版 Retention.cs，启动 1 分钟后一次，之后每 6 小时 ----
    Timer {
        id: sweepTimer
        interval: 60 * 1000
        running: root.restored
        repeat: true
        onTriggered: {
            interval = 6 * 3600 * 1000;
            if (sweepProc.running) return;
            sweepProc.command = [root.pythonBin, root.helper, "sweep"].concat(root.livePaths());
            sweepProc.running = true;
        }
    }
    Process {
        id: sweepProc
        stdout: StdioCollector {
            onStreamFinished: {
                var n = parseInt(text.trim());
                if (n > 0) {
                    root.log("清理过期 " + n + " 张");
                    root.libraryTick++;
                }
            }
        }
        stderr: StdioCollector {
            onStreamFinished: if (text.trim() !== "") root.log(text.trim());
        }
    }

    // 打开图库文件夹。Quickshell 0.3.2 的 SystemTray 只能显示别人的托盘项，发不出自己的。
    Process {
        id: libRoot
        command: [root.pythonBin, root.helper, "library-root"]
        stdout: StdioCollector {
            onStreamFinished: {
                var p = text.trim();
                if (p !== "") Quickshell.execDetached(["sh", "-c", "mkdir -p \"$1\" && exec xdg-open \"$1\"", "sh", p]);
            }
        }
    }

    // ---- 快捷键入口：qs ipc -p <本目录> call xitu toggle（并进 Caelestia 时 qs -c caelestia ipc call xitu toggle）----
    // 托盘菜单做不了，展开 / 打开图库 / 退出由顶栏或速查表调这三个函数。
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

    Component {
        id: favJob
        Process {
            id: favProc
            property string payload
            stdinEnabled: true
            running: true
            command: [root.pythonBin, root.helper, "favorite-batch"]
            stdout: StdioCollector {
                onStreamFinished: {
                    var changed = false;
                    try {
                        var results = JSON.parse(text);
                        if (!Array.isArray(results)) return;
                        for (var i = 0; i < results.length; i++) {
                            var item = results[i];
                            if (item && item.ok && item["new"] && root.relocate(item.old, item["new"], false, true))
                                changed = true;
                        }
                    } catch (e) {
                        root.log("favorite-batch 读不懂：" + e);
                    } finally {
                        var pairs = JSON.parse(favProc.payload);
                        for (var j = 0; j < pairs.length; j++) {
                            var index = root.movingPaths.indexOf(pairs[j].path);
                            if (index >= 0) root.movingPaths.splice(index, 1);
                        }
                        if (changed) {
                            root.version++;
                            if (root.restored) root.save();
                        }
                        root.libraryTick++;
                    }
                }
            }
            stderr: StdioCollector {
                onStreamFinished: if (text.trim() !== "") root.log(text.trim());
            }
            onStarted: {
                write(payload);
                stdinEnabled = false;
            }
            onExited: destroy()
        }
    }

    Component {
        id: trashJob
        Process {
            id: trashProc
            property string payload
            stdinEnabled: true
            running: true
            command: [root.pythonBin, root.helper, "trash-batch"]
            stdout: StdioCollector {
                onStreamFinished: {
                    var changed = false;
                    try {
                        var results = JSON.parse(text);
                        if (!Array.isArray(results)) return;
                        for (var i = 0; i < results.length; i++) {
                            var item = results[i];
                            if (item && item.ok && item.path && root.takeOffPath(item.path))
                                changed = true;
                        }
                    } catch (e) {
                        root.log("trash-batch 读不懂：" + e);
                    } finally {
                        if (changed) {
                            root.version++;
                            root.save();
                        }
                        root.libraryTick++;
                    }
                }
            }
            stderr: StdioCollector {
                onStreamFinished: if (text.trim() !== "") root.log(text.trim());
            }
            onStarted: {
                write(payload);
                stdinEnabled = false;
            }
            onExited: destroy()
        }
    }
}
