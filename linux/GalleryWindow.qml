pragma ComponentBehavior: Bound
import QtQuick
import QtQuick.Controls
import QtQuick.Effects
import Quickshell
import Quickshell.Io
import Quickshell.Wayland
import "fonts.js" as F
import "ui-format.js" as Format

// 图库内容照 GalleryWindow.cs。承载是聚焦屏上的 layer-shell 浮层：
// 同一个窗口铺满整屏，面板以外的透明区域接收点击就关。namespace xitu-gallery。
PanelWindow {
    id: win
    readonly property var galleryTheme: shell.theme

    required property var shell

    property var hostScreen: Quickshell.screens.length > 0 ? Quickshell.screens[0] : null
    screen: hostScreen
    visible: false
    onVisibleChanged: if (visible) shell.checkMissing()
    color: "transparent"
    aboveWindows: true
    focusable: visible
    exclusiveZone: -1
    exclusionMode: ExclusionMode.Ignore
    surfaceFormat.opaque: false

    anchors.top: true
    anchors.left: true
    anchors.right: true
    anchors.bottom: true

    WlrLayershell.layer: WlrLayer.Overlay
    WlrLayershell.namespace: "xitu-gallery"
    // Exclusive：一映射就拿到键盘，打开后立刻能按 Esc。隐藏时改回 None，焦点还给原来的窗口。
    // OnDemand 要等点到面板才有键盘焦点，刚打开就按 Esc 会落到下面的程序。
    WlrLayershell.keyboardFocus: visible ? WlrKeyboardFocus.Exclusive : WlrKeyboardFocus.None

    property bool open: false
    property bool suppressHide: false
    property bool inputTight: false
    property bool ignoreOutside: false
    property real panelScale: 0.96
    property real panelOpacity: 0
    property bool menuOpen: false
    property real menuX: 8
    property real menuY: 8
    property bool confirmOpen: false
    property string confirmText: ""

    readonly property real panelW: {
        var sw = screen ? screen.width : 1280;
        var w = Math.max(720, sw * 0.62);
        return Math.min(w, Math.max(1, sw));
    }
    readonly property real panelH: {
        var sh = screen ? screen.height : 800;
        var h = Math.max(480, sh * 0.72);
        return Math.min(h, Math.max(1, sh));
    }

    mask: Region { item: win.inputTight ? panel : scrim }

    property var items: []
    property var filteredItems: []
    property var filterCounts: ({ all: 0, capture: 0, clip: 0, drop: 0, file: 0, fav: 0 })
    property var favByPath: ({})
    property var rows: []
    property var order: []
    property var selected: ({})
    property int selectionRev: 0
    property string anchor: ""
    property string filterKey: "all"
    property int scanRev: 0
    property bool loaded: false
    property bool scanAgain: false
    property real savedY: 0
    property string retention: "30 天"
    property real occupied: 0
    property string capture: "Ctrl+Shift+A"
    property string favLabel: "收藏"
    property int menuCount: 0
    property var pendingDelete: []

    readonly property var filterList: [
        { "key": "all", "label": "全部" },
        { "key": "capture", "label": "截图" },
        { "key": "clip", "label": "剪贴板" },
        { "key": "drop", "label": "拖入" },
        { "key": "file", "label": "文件" },
        { "key": "fav", "label": "收藏" },
    ]
    readonly property int gridInset: galleryTheme.spacing.lg
    readonly property int gap: galleryTheme.spacing.md
    readonly property int usableW: Math.max(1, Math.floor(listView.width - 2 * gridInset))
    readonly property int colCount: Math.max(1, Math.floor((usableW + gap) / (148 + gap)))
    readonly property int cardW: Math.floor((usableW - gap * (colCount - 1)) / colCount)
    readonly property int cardH: Math.round(cardW * 0.68) + 34
    readonly property int gridLeft: Math.floor((listView.width - colCount * cardW - (colCount - 1) * gap) / 2)
    readonly property int selectedCount: selectedInOrder().length

    function focusedScreen() {
        return shell.desktop.focusedScreen();
    }

    // 没开就在聚焦屏打开；同一块屏上已开就关。开在别的屏上时，卸掉旧的再在聚焦屏打开。
    function toggle(s) {
        if (!s) return;
        var same = hostScreen && hostScreen.name === s.name;
        if (open && same) {
            requestClose("toggle");
            return;
        }
        if (visible && !same) {
            suppressHide = true;
            closeAnim.stop();
            openAnim.stop();
            suppressHide = false;
            visible = false;
            open = false;
        }
        hostScreen = s;
        reveal();
    }

    // 只打开：已在这块屏上开着就留着，不切换成关闭。右键菜单走这里。
    function showOn(screen) {
        var s = screen || focusedScreen();
        if (!s) return;
        var same = hostScreen && hostScreen.name === s.name;
        if (open && same) return;
        if (visible && !same) {
            suppressHide = true;
            closeAnim.stop();
            openAnim.stop();
            suppressHide = false;
            visible = false;
            open = false;
        }
        hostScreen = s;
        reveal();
    }

    function reveal() {
        suppressHide = true;
        closeAnim.stop();
        openAnim.stop();
        suppressHide = false;
        open = true;
        menuOpen = false;
        confirmOpen = false;
        inputTight = false;
        ignoreOutside = false;
        panelScale = 0.96;
        panelOpacity = 0;
        visible = true;
        openAnim.restart();
        reload();
        Qt.callLater(function() { page.forceActiveFocus(); });
        shell.log("图库打开于 " + (hostScreen ? hostScreen.name : "?"));
    }

    property string closeWhy: ""
    function requestClose(why) {
        if (!visible || !open) return;
        closeWhy = why || "";
        open = false;
        menuOpen = false;
        confirmOpen = false;
        openAnim.stop();
        closeAnim.restart();
    }

    function finishHide() {
        if (open || !visible) return;
        visible = false;
        inputTight = false;
        menuOpen = false;
        confirmOpen = false;
        panelScale = 0.96;
        panelOpacity = 0;
        shell.log("图库关闭" + (closeWhy !== "" ? " " + closeWhy : ""));
        closeWhy = "";
    }

    property real escAt: 0
    function handleEsc() {
        if (!visible) return;
        var now = Date.now();
        if (now - escAt < 80) return;
        escAt = now;
        if (menuOpen) { menuOpen = false; return; }
        if (confirmOpen) { confirmOpen = false; return; }
        requestClose("esc");
    }

    function endDrag() {
        dragProxy.Drag.active = false;
        inputTight = false;
        ignoreOutside = true;
        outsideGuard.restart();
    }

    function reload() {
        savedY = listView.contentY;
        if (scanProc.running) {
            scanAgain = true;
            return;
        }
        scanProc.running = true;
    }

    function fileUrl(path) {
        return "file://" + encodeURIComponent(path).replace(/%2F/g, "/");
    }

    function sourceOf(key) {
        if (key === "capture") return "截图";
        if (key === "clip") return "剪贴板";
        if (key === "drop") return "拖入";
        if (key === "file") return "文件";
        return "";
    }

    function countOf(key) {
        scanRev;
        return filterCounts[key] || 0;
    }

    function filterIndex() {
        for (var i = 0; i < filterList.length; i++)
            if (filterList[i].key === filterKey) return i;
        return 0;
    }

    function dateTitle(day) {
        var p = day.split("-");
        var date = new Date(Number(p[0]), Number(p[1]) - 1, Number(p[2]));
        var today = new Date();
        today.setHours(0, 0, 0, 0);
        var yest = new Date(today.getTime());
        yest.setDate(yest.getDate() - 1);
        if (date.getTime() === today.getTime()) return "今天";
        if (date.getTime() === yest.getTime()) return "昨天";
        var week = "日一二三四五六"[date.getDay()];
        var core = (date.getMonth() + 1) + "月" + date.getDate() + "日 周" + week;
        if (date.getFullYear() !== today.getFullYear()) return date.getFullYear() + "年" + core;
        return core;
    }

    function currentItems() {
        var src = sourceOf(filterKey);
        var out = [];
        for (var i = 0; i < items.length; i++) {
            var it = items[i];
            if (filterKey === "all") out.push(it);
            else if (filterKey === "fav") { if (it.favorite) out.push(it); }
            else if (it.source === src) out.push(it);
        }
        return out;
    }

    // 一天一组，组里再按列切成行，ListView 只建看得见的行。rows 只存基础字段，避免嵌套数组过 QML 模型时丢字段。
    function rebuildRows(y) {
        var list = currentItems();
        var cols = Math.max(1, colCount);
        var out = [];
        var day = "";
        var dayStart = 0;
        function flush(end) {
            var offset = dayStart;
            while (offset < end) {
                var len = Math.min(cols, end - offset);
                out.push({ kind: "cards", start: offset, count: len });
                offset += len;
            }
        }
        for (var j = 0; j < list.length; j++) {
            var d = String(list[j].time).slice(0, 10);
            if (d !== day) {
                if (j > dayStart) flush(j);
                day = d;
                dayStart = j;
                out.push({ kind: "header", text: dateTitle(d) });
            }
        }
        if (list.length > dayStart) flush(list.length);
        var paths = [];
        for (var k = 0; k < list.length; k++) paths.push(list[k].path);
        filteredItems = list;
        order = paths;
        rows = out;
        pruneSelection();
        Qt.callLater(function() { listView.contentY = y; });
    }

    function applyScan(text) {
        var doc;
        try { doc = JSON.parse(text); }
        catch (e) {
            shell.log("图库列表解析失败");
            return;
        }
        var list = doc.items || [];
        var counts = { all: list.length, capture: 0, clip: 0, drop: 0, file: 0, fav: 0 };
        var favs = {};
        for (var i = 0; i < list.length; i++) {
            var it = list[i];
            if (it.favorite) {
                counts.fav++;
                favs[it.path] = true;
            }
            if (it.source === "截图") counts.capture++;
            else if (it.source === "剪贴板") counts.clip++;
            else if (it.source === "拖入") counts.drop++;
            else if (it.source === "文件") counts.file++;
        }
        items = list;
        filterCounts = counts;
        favByPath = favs;
        retention = doc.retention || retention;
        occupied = Math.max(0, Number(doc.occupied) || 0);
        capture = doc.capture || capture;
        loaded = true;
        scanRev++;
        shell.log("图库 " + items.length + " 张");
        rebuildRows(savedY);
    }

    function switchFilter(key) {
        if (filterKey === key) return;
        filterKey = key;
        rebuildRows(0);
    }

    function isSelected(path) {
        selectionRev;
        return !!selected[path];
    }

    function isFav(path) {
        scanRev;
        return !!favByPath[path];
    }

    function selectedInOrder() {
        var out = [];
        for (var i = 0; i < order.length; i++)
            if (selected[order[i]]) out.push(order[i]);
        return out;
    }

    function pruneSelection() {
        var keep = {};
        for (var i = 0; i < order.length; i++)
            if (selected[order[i]]) keep[order[i]] = true;
        selected = keep;
        selectionRev++;
    }

    function selectOnly(path) {
        var o = {};
        o[path] = true;
        selected = o;
        anchor = path;
        selectionRev++;
    }

    function selectRange(from, to) {
        var a = order.indexOf(from);
        var b = order.indexOf(to);
        if (a < 0 || b < 0) { selectOnly(to); return; }
        if (a > b) { var t = a; a = b; b = t; }
        var o = {};
        for (var i = a; i <= b; i++) o[order[i]] = true;
        selected = o;
        selectionRev++;
    }

    function selectFromClick(path, mods) {
        var ctrl = (mods & Qt.ControlModifier) && !(mods & Qt.AltModifier);
        var shift = (mods & Qt.ShiftModifier) && !(mods & Qt.AltModifier);
        if (ctrl && !shift) {
            var next = {};
            for (var k in selected) next[k] = true;
            if (next[path]) delete next[path];
            else next[path] = true;
            selected = next;
            anchor = path;
            selectionRev++;
        } else if (shift && anchor !== "") {
            selectRange(anchor, path);
        } else {
            selectOnly(path);
        }
    }

    function selectAll() {
        var o = {};
        for (var i = 0; i < order.length; i++) o[order[i]] = true;
        selected = o;
        selectionRev++;
    }

    function clearSelection() {
        selected = {};
        anchor = "";
        selectionRev++;
    }

    function copyFirst() {
        var paths = selectedInOrder();
        if (paths.length === 0) return;
        shell.copyFile(paths[0]);
    }

    function openPath(path) { shell.openFile(path); }

    function toggleOne(path) { shell.setFavorite(path, !isFav(path)); }

    function toggleSelected() {
        var paths = selectedInOrder();
        var pairs = [];
        for (var i = 0; i < paths.length; i++)
            pairs.push({ path: paths[i], want: !isFav(paths[i]) });
        shell.setFavorites(pairs);
    }

    function openCardMenu(path, fromItem, mx, my) {
        if (!isSelected(path)) selectOnly(path);
        var paths = selectedInOrder();
        menuCount = paths.length;
        favLabel = (paths.length === 1 && isFav(paths[0])) ? "取消收藏" : "收藏";
        confirmOpen = false;
        var pt = fromItem.mapToItem(face, mx, my);
        var mw = cardMenu.width;
        var mh = cardMenu.height;
        menuX = Math.max(8, Math.min(pt.x, Math.max(8, face.width - mw - 8)));
        menuY = Math.max(8, Math.min(pt.y, Math.max(8, face.height - mh - 8)));
        menuOpen = true;
    }

    function askDelete() {
        var paths = selectedInOrder();
        if (paths.length === 0) return;
        pendingDelete = paths;
        var n = paths.length;
        confirmText = n === 1
            ? "这张图会进入回收站，可以从回收站还原。确定删除？"
            : ("这 " + n + " 张图会进入回收站，可以从回收站还原。确定删除？");
        menuOpen = false;
        confirmOpen = true;
    }

    function confirmDelete() {
        var paths = pendingDelete;
        pendingDelete = [];
        confirmOpen = false;
        clearSelection();
        shell.trashOwned(paths);
    }

    function beginFileDrag() {
        var paths = selectedInOrder();
        if (paths.length === 0) return;
        var lines = [];
        for (var i = 0; i < paths.length; i++) lines.push(fileUrl(paths[i]));
        dragProxy.uris = lines.join("\r\n") + "\r\n";
        dragProxy.preview = fileUrl(paths[0]);
        menuOpen = false;
        // 在这次鼠标事件里开始拖。遮罩下一帧再收掉，避免改输入区把这次拖打断；
        // 松手时遮罩已经不在面板外，放置目标收得到。
        dragProxy.Drag.active = true;
        Qt.callLater(function() { if (dragProxy.Drag.active) win.inputTight = true; });
    }

    function onlyCtrl(mods) {
        return (mods & Qt.ControlModifier)
            && !(mods & Qt.ShiftModifier)
            && !(mods & Qt.AltModifier)
            && !(mods & Qt.MetaModifier);
    }

    onColCountChanged: Qt.callLater(reflowRows)

    function reflowRows() {
        if (loaded) rebuildRows(listView.contentY);
    }

    Connections {
        target: win.shell
        function onLibraryTickChanged() { if (win.visible) win.reload(); }
    }

    Process {
        id: scanProc
        command: [win.shell.pythonBin, win.shell.helper, "scan"]
        stdout: StdioCollector {
            onStreamFinished: win.applyScan(text)
        }
        stderr: StdioCollector {
            onStreamFinished: if (text.trim() !== "") win.shell.log(text.trim())
        }
        onExited: {
            if (win.scanAgain) {
                win.scanAgain = false;
                scanProc.running = true;
            }
        }
    }

    Item {
        id: dragProxy
        property string uris: ""
        property string preview: ""
        width: 1
        height: 1
        Drag.dragType: Drag.Automatic
        Drag.supportedActions: Qt.CopyAction
        Drag.proposedAction: Qt.CopyAction
        Drag.mimeData: ({ "text/uri-list": uris })
        Drag.imageSource: preview
        Drag.onDragFinished: win.endDrag()
    }

    Shortcut {
        sequence: "Escape"
        enabled: win.visible
        context: Qt.WindowShortcut
        onActivated: win.handleEsc()
    }

    ParallelAnimation {
        id: openAnim
        NumberAnimation {
            target: win
            property: "panelScale"
            to: 1
            duration: win.galleryTheme.surfaceEnter
            easing.type: Easing.OutCubic
        }
        NumberAnimation {
            target: win
            property: "panelOpacity"
            to: 1
            duration: win.galleryTheme.surfaceEnter
            easing.type: Easing.OutCubic
        }
    }

    ParallelAnimation {
        id: closeAnim
        NumberAnimation {
            target: win
            property: "panelScale"
            to: 0.96
            duration: win.galleryTheme.surfaceExit
            easing.type: Easing.InCubic
        }
        NumberAnimation {
            target: win
            property: "panelOpacity"
            to: 0
            duration: win.galleryTheme.surfaceExit
            easing.type: Easing.InCubic
        }
        onFinished: if (!win.open && !win.suppressHide) win.finishHide()
    }

    Timer {
        id: outsideGuard
        interval: 200
        onTriggered: win.ignoreOutside = false
    }

    MouseArea {
        id: scrim
        anchors.fill: parent
        acceptedButtons: Qt.AllButtons
        onClicked: if (!win.ignoreOutside) win.requestClose("outside")

        HoverHandler {
            onHoveredChanged: if (hovered) win.shell.desktop.noteScreen(win.hostScreen)
        }
    }

    Item {
        id: panel
        width: win.panelW
        height: win.panelH
        // 图层尺寸刚映射时 width 还是 0 或默认 500，先用屏幕逻辑尺寸，避免面板被摆到窗外。
        x: {
            var sw = win.screen ? win.screen.width : 0;
            var w = win.width > sw * 0.9 ? win.width : sw;
            return Math.round((w - width) / 2);
        }
        y: {
            var sh = win.screen ? win.screen.height : 0;
            var h = win.height > sh * 0.9 ? win.height : sh;
            return Math.round((h - height) / 2);
        }
        scale: win.panelScale
        opacity: win.panelOpacity
        transformOrigin: Item.Center

        RectangularShadow {
            anchors.fill: face
            offset.y: 10
            blur: 32
            radius: 18
            color: win.galleryTheme.galleryShadow
            Accessible.ignored: true
        }

        Rectangle {
            id: face
            anchors.fill: parent
            radius: 18
            clip: true
            color: win.galleryTheme.gallerySurface

            // 点在面板上不关。铺在内容下面，空处的点击落在这里。
            MouseArea {
                anchors.fill: parent
                acceptedButtons: Qt.AllButtons
                onPressed: mouse => mouse.accepted = true
            }

            Item {
                id: page
                anchors.fill: parent
                focus: true

                Keys.onEscapePressed: event => {
                    win.handleEsc();
                    event.accepted = true;
                }
                Keys.onPressed: event => {
                    if (event.key === Qt.Key_Delete) {
                        win.askDelete();
                        event.accepted = true;
                    } else if (event.key === Qt.Key_C && win.onlyCtrl(event.modifiers)) {
                        win.copyFirst();
                        event.accepted = true;
                    } else if (event.key === Qt.Key_A && win.onlyCtrl(event.modifiers)) {
                        win.selectAll();
                        event.accepted = true;
                    }
                }

                Rectangle {
                    id: side
                    width: 200
                    anchors.top: parent.top
                    anchors.bottom: parent.bottom
                    anchors.left: parent.left
                    radius: face.radius
                    topRightRadius: 0
                    bottomRightRadius: 0
                    color: win.galleryTheme.galleryContainer

                    Text {
                        id: title
                        x: 20
                        y: 16
                        text: "图库"
                        color: win.galleryTheme.galleryFg
                        font: win.galleryTheme.textFont("headline-lg")
                    }

                    Flickable {
                        anchors.left: parent.left
                        anchors.right: parent.right
                        anchors.top: title.bottom
                        anchors.topMargin: 14
                        anchors.bottom: sidebarFooter.top
                        anchors.bottomMargin: 10
                        contentHeight: filterCol.implicitHeight
                        boundsBehavior: Flickable.StopAtBounds
                        clip: true

                        Column {
                            id: filterCol
                            x: 10
                            width: side.width - 20
                            spacing: win.galleryTheme.spacing.xs

                            Repeater {
                                model: win.filterList
                                delegate: Rectangle {
                                    id: filterPill
                                    required property var modelData
                                    readonly property bool current: win.filterKey === modelData.key
                                    width: filterCol.width
                                    height: 40
                                    radius: height / 2
                                    color: current ? win.galleryTheme.gallerySelected
                                        : navMouse.containsMouse ? win.galleryTheme.galleryHover : "transparent"
                                    Accessible.role: Accessible.RadioButton
                                    Accessible.checkable: true
                                    Accessible.checked: filterPill.current
                                    Accessible.name: filterPill.modelData.label + " " + win.countOf(filterPill.modelData.key)
                                    Accessible.onPressAction: win.switchFilter(filterPill.modelData.key)
                                    Behavior on color { ColorAnimation { duration: win.galleryTheme.galleryMotion } }

                                    Text {
                                        x: 14
                                        anchors.verticalCenter: parent.verticalCenter
                                        text: filterPill.modelData.label
                                        color: win.galleryTheme.galleryFg
                                        font.family: F.ui
                                        font.pixelSize: 14
                                        font.weight: filterPill.current ? Font.DemiBold : Font.Normal
                                    }

                                    Rectangle {
                                        anchors.right: parent.right
                                        anchors.rightMargin: 10
                                        anchors.verticalCenter: parent.verticalCenter
                                        width: Math.max(24, countText.implicitWidth + 14)
                                        height: 22
                                        radius: height / 2
                                        color: win.galleryTheme.galleryCountBg
                                        Text {
                                            id: countText
                                            anchors.centerIn: parent
                                            text: win.countOf(filterPill.modelData.key)
                                            color: win.galleryTheme.galleryFg
                                            font: win.galleryTheme.textFont("label-md")
                                        }
                                    }

                                    MouseArea {
                                        id: navMouse
                                        anchors.fill: parent
                                        hoverEnabled: true
                                        cursorShape: Qt.PointingHandCursor
                                        onClicked: win.switchFilter(filterPill.modelData.key)
                                    }
                                }
                            }
                        }
                    }

                    Column {
                        id: sidebarFooter
                        anchors.left: parent.left
                        anchors.right: parent.right
                        anchors.bottom: parent.bottom
                        anchors.margins: 12
                        spacing: win.galleryTheme.spacing.sm

                        Rectangle {
                            width: parent.width
                            height: storageCol.implicitHeight + 20
                            radius: win.galleryTheme.rounded.md
                            color: win.galleryTheme.galleryCountBg
                            Column {
                                id: storageCol
                                x: 12
                                y: 10
                                width: parent.width - 24
                                spacing: 3
                                Text {
                                    text: "保存策略 · 总占用"
                                    color: win.galleryTheme.galleryFgDim
                                    font: win.galleryTheme.textFont("body-sm")
                                }
                                Text {
                                    width: parent.width
                                    text: win.retention + " · " + Format.formatSize(win.occupied)
                                    elide: Text.ElideRight
                                    color: win.galleryTheme.galleryFg
                                    font: win.galleryTheme.textFont("title-sm")
                                }
                            }
                        }

                        M3Button {
                            theme: win.galleryTheme
                            width: parent.width
                            text: "设置"
                            onClicked: win.shell.openSettings()
                        }
                    }

                    Rectangle {
                        anchors.right: parent.right
                        anchors.top: parent.top
                        anchors.bottom: parent.bottom
                        width: 1
                        color: win.galleryTheme.galleryOutline
                    }
                }

                Item {
                    id: right
                    anchors.left: side.right
                    anchors.right: parent.right
                    anchors.top: parent.top
                    anchors.bottom: parent.bottom

                    Item {
                        id: topBar
                        anchors.left: parent.left
                        anchors.right: parent.right
                        height: 56

                        Column {
                            anchors.left: parent.left
                            anchors.leftMargin: win.gridInset
                            anchors.right: topActions.left
                            anchors.rightMargin: 8
                            anchors.verticalCenter: parent.verticalCenter
                            spacing: 2
                            Text {
                                width: parent.width
                                text: win.filterList[win.filterIndex()].label
                                elide: Text.ElideRight
                                color: win.galleryTheme.galleryFg
                                font: win.galleryTheme.textFont("title-md")
                            }
                            Text {
                                width: parent.width
                                text: win.selectedCount > 0 ? "已选 " + win.selectedCount + " 张"
                                    : win.order.length + " 张图片"
                                elide: Text.ElideRight
                                color: win.galleryTheme.galleryFgDim
                                font: win.galleryTheme.textFont("body-sm")
                            }
                        }

                        Row {
                            id: topActions
                            anchors.right: parent.right
                            anchors.rightMargin: win.gridInset
                            anchors.verticalCenter: parent.verticalCenter
                            spacing: win.galleryTheme.spacing.sm
                            M3Button {
                                theme: win.galleryTheme
                                visible: win.selectedCount === 0 && win.order.length > 0
                                text: "全选"
                                onClicked: win.selectAll()
                            }
                            M3Button {
                                theme: win.galleryTheme
                                visible: win.selectedCount > 0
                                text: "复制"
                                onClicked: win.copyFirst()
                            }
                            M3Button {
                                theme: win.galleryTheme
                                visible: win.selectedCount > 0
                                text: win.selectedCount === 1 && win.isFav(win.selectedInOrder()[0]) ? "取消收藏" : "收藏"
                                onClicked: win.toggleSelected()
                            }
                            M3Button {
                                theme: win.galleryTheme
                                variant: "dangerOutline"
                                visible: win.selectedCount > 0
                                text: "删除"
                                onClicked: win.askDelete()
                            }
                            M3Button {
                                theme: win.galleryTheme
                                variant: "text"
                                visible: win.selectedCount > 0
                                text: "取消选择"
                                onClicked: win.clearSelection()
                            }
                            M3Button {
                                theme: win.galleryTheme
                                width: 38
                                padding: 0
                                leftPadding: 0
                                rightPadding: 0
                                font.pixelSize: 22
                                text: "×"
                                accessibleName: "关闭图库"
                                onClicked: win.requestClose("button")
                            }
                        }

                        Rectangle {
                            anchors.left: parent.left
                            anchors.right: parent.right
                            anchors.bottom: parent.bottom
                            height: 1
                            color: win.galleryTheme.galleryOutline
                        }
                    }

                    ListView {
                        id: listView
                        anchors.top: topBar.bottom
                        anchors.left: parent.left
                        anchors.right: parent.right
                        anchors.bottom: parent.bottom
                        anchors.bottomMargin: 8
                        clip: true
                        visible: win.order.length > 0
                        model: win.rows
                        reuseItems: true
                        cacheBuffer: 900
                        boundsBehavior: Flickable.StopAtBounds
                        footer: Item { height: 4; width: 1 }
                        ScrollBar.vertical: ScrollBar {
                            policy: ScrollBar.AsNeeded
                            palette.mid: win.galleryTheme.galleryControlOutline
                            palette.dark: win.galleryTheme.galleryFgDim
                        }

                        delegate: Item {
                            id: galleryRow
                            required property var modelData
                            width: listView.width
                            height: modelData.kind === "header" ? 38 : win.cardH + win.gap

                            Text {
                                visible: galleryRow.modelData.kind === "header"
                                x: win.gridLeft
                                anchors.verticalCenter: parent.verticalCenter
                                text: visible ? galleryRow.modelData.text : ""
                                color: win.galleryTheme.galleryFgDim
                                font: win.galleryTheme.textFont("title-sm")
                                Accessible.role: Accessible.Heading
                            }

                            Row {
                                visible: galleryRow.modelData.kind === "cards"
                                x: win.gridLeft
                                spacing: win.gap
                                Repeater {
                                    model: galleryRow.modelData.kind === "cards" ? galleryRow.modelData.count : 0
                                    delegate: Thumb {
                                        rowStart: galleryRow.modelData.kind === "cards" ? galleryRow.modelData.start : 0
                                    }
                                }
                            }
                        }
                    }

                    Text {
                        anchors.centerIn: listView
                        width: Math.max(0, listView.width - 48)
                        visible: win.loaded && win.order.length === 0
                        horizontalAlignment: Text.AlignHCenter
                        wrapMode: Text.Wrap
                        color: win.galleryTheme.galleryFgDim
                        font: win.galleryTheme.textFont("body-md")
                        text: win.filterKey === "all" ? "还没有图。截一张试试：" + win.capture : "这个分类还没有图片"
                    }
                }
            }

            Item {
                id: menuLayer
                visible: win.menuOpen
                anchors.fill: parent
                z: 2

                MouseArea {
                    anchors.fill: parent
                    acceptedButtons: Qt.AllButtons
                    onPressed: mouse => {
                        win.menuOpen = false;
                        mouse.accepted = true;
                    }
                }

                Rectangle {
                    id: cardMenu
                    x: win.menuX
                    y: win.menuY
                    width: 196
                    height: menuCol.implicitHeight + 12
                    radius: win.galleryTheme.rounded.md
                    color: win.galleryTheme.galleryContainer
                    border.width: 1
                    border.color: win.galleryTheme.galleryOutline

                    RectangularShadow {
                        anchors.fill: parent
                        z: -1
                        radius: cardMenu.radius
                        blur: 16
                        offset.y: 4
                        color: win.galleryTheme.galleryShadow
                        Accessible.ignored: true
                    }

                    MouseArea {
                        anchors.fill: parent
                        acceptedButtons: Qt.AllButtons
                    }

                    Column {
                        id: menuCol
                        x: 6
                        y: 6
                        width: parent.width - 12

                        MenuRow {
                            label: "重新挂上"
                            onTriggered: {
                                win.menuOpen = false;
                                win.shell.hangBack(win.selectedInOrder());
                            }
                        }
                        MenuRow {
                            label: "复制"
                            onTriggered: {
                                win.menuOpen = false;
                                win.copyFirst();
                            }
                        }
                        MenuRow {
                            label: "打开"
                            enabledRow: win.menuCount === 1
                            onTriggered: {
                                win.menuOpen = false;
                                var paths = win.selectedInOrder();
                                if (paths.length === 1) win.openPath(paths[0]);
                            }
                        }
                        MenuRow {
                            label: win.favLabel
                            onTriggered: {
                                win.menuOpen = false;
                                win.toggleSelected();
                            }
                        }
                        MenuRow {
                            label: "在文件管理器中显示"
                            onTriggered: {
                                win.menuOpen = false;
                                var paths = win.selectedInOrder();
                                if (paths.length > 0) win.shell.revealFile(paths[0]);
                            }
                        }
                        Rectangle {
                            width: parent.width - 16
                            x: 8
                            height: 1
                            color: win.galleryTheme.galleryOutline
                        }
                        MenuRow {
                            label: "删除"
                            fg: win.galleryTheme.galleryDanger
                            onTriggered: win.askDelete()
                        }
                    }
                }
            }

            Item {
                id: confirmLayer
                visible: win.confirmOpen
                anchors.fill: parent
                z: 3

                Rectangle {
                    anchors.fill: parent
                    radius: face.radius
                    color: win.galleryTheme.galleryScrim
                }

                MouseArea {
                    anchors.fill: parent
                    acceptedButtons: Qt.AllButtons
                    onClicked: win.confirmOpen = false
                }

                Rectangle {
                    width: Math.min(420, parent.width - 32)
                    height: confirmCol.implicitHeight + 40
                    anchors.centerIn: parent
                    radius: 20
                    color: win.galleryTheme.galleryContainer
                    border.width: 1
                    border.color: win.galleryTheme.galleryOutline
                    Accessible.role: Accessible.Dialog
                    Accessible.name: "删除图片"
                    Accessible.description: win.confirmText

                    MouseArea {
                        anchors.fill: parent
                        acceptedButtons: Qt.AllButtons
                    }

                    Column {
                        id: confirmCol
                        x: 20
                        y: 20
                        width: parent.width - 40
                        spacing: 14

                        Text {
                            text: "删除图片"
                            color: win.galleryTheme.galleryFg
                            font: win.galleryTheme.textFont("headline-sm")
                        }

                        Text {
                            width: parent.width
                            text: win.confirmText
                            wrapMode: Text.Wrap
                            color: win.galleryTheme.galleryFgDim
                            font: win.galleryTheme.textFont("body-md")
                        }

                        Row {
                            anchors.right: parent.right
                            spacing: win.galleryTheme.spacing.sm
                            M3Button {
                                theme: win.galleryTheme
                                variant: "outlined"
                                text: "取消"
                                onClicked: win.confirmOpen = false
                            }
                            M3Button {
                                theme: win.galleryTheme
                                variant: "danger"
                                text: "确定删除"
                                onClicked: win.confirmDelete()
                            }
                        }
                    }
                }
            }
        }

        Rectangle {
            anchors.fill: face
            z: 10
            radius: face.radius
            color: "transparent"
            border.width: 1
            border.color: win.galleryTheme.galleryOutline
        }
    }

    component MenuRow: Rectangle {
        id: menuRow
        property string label: ""
        property color fg: win.galleryTheme.galleryFg
        property bool enabledRow: true
        signal triggered()
        width: parent ? parent.width : 184
        height: 34
        radius: win.galleryTheme.rounded.default
        color: rowHit.containsMouse && enabledRow ? win.galleryTheme.galleryHover : "transparent"
        Accessible.role: Accessible.MenuItem
        Accessible.name: menuRow.label
        Accessible.onPressAction: if (menuRow.enabledRow) menuRow.triggered()
        Behavior on color { ColorAnimation { duration: win.galleryTheme.galleryMotion } }
        Text {
            x: 12
            anchors.verticalCenter: parent.verticalCenter
            text: menuRow.label
            color: menuRow.enabledRow ? menuRow.fg : win.galleryTheme.galleryFgDisabled
            font.pixelSize: 13
            font.family: F.ui
        }
        MouseArea {
            id: rowHit
            anchors.fill: parent
            hoverEnabled: true
            enabled: menuRow.enabledRow
            cursorShape: enabled ? Qt.PointingHandCursor : Qt.ArrowCursor
            onClicked: menuRow.triggered()
        }
    }

    component Thumb: Item {
        id: thumb
        required property int index
        required property int rowStart
        readonly property var item: win.filteredItems[rowStart + index] || ({ path: "", time: "", source: "", favorite: false })
        readonly property bool on: win.isSelected(item.path)
        readonly property string timeText: String(item.time || "").slice(11, 16)
        readonly property string sourceLabel: item.source || ""

        width: win.cardW
        height: win.cardH

        Accessible.role: Accessible.ListItem
        Accessible.selectable: true
        Accessible.selected: thumb.on
        Accessible.name: (thumb.timeText !== "" ? thumb.timeText : "图片")
            + (thumb.sourceLabel !== "" ? "，" + thumb.sourceLabel : "")
            + (thumb.item.favorite ? "，已收藏" : "")
        Accessible.onPressAction: win.selectFromClick(thumb.item.path, 0)

        readonly property bool hover: cardMouse.containsMouse || starMouse.containsMouse
        property bool dragArmed: false
        property point dragStart
        property real lastClick: 0
        onItemChanged: lastClick = 0

        Rectangle {
            anchors.fill: parent
            radius: win.galleryTheme.rounded.lg
            color: thumb.on ? win.galleryTheme.gallerySelected
                : thumb.hover ? Qt.tint(win.galleryTheme.galleryFrame, win.galleryTheme.galleryHover)
                : win.galleryTheme.galleryFrame
            border.width: thumb.on ? 2 : 1
            border.color: thumb.on ? win.galleryTheme.galleryPrimary : win.galleryTheme.galleryOutline
            Behavior on color { ColorAnimation { duration: win.galleryTheme.galleryMotion } }
            Behavior on border.color { ColorAnimation { duration: win.galleryTheme.galleryMotion } }

            Rectangle {
                id: photoFrame
                anchors.left: parent.left
                anchors.right: parent.right
                anchors.top: parent.top
                anchors.bottom: caption.top
                anchors.leftMargin: win.galleryTheme.spacing.sm
                anchors.rightMargin: win.galleryTheme.spacing.sm
                anchors.topMargin: win.galleryTheme.spacing.sm
                anchors.bottomMargin: win.galleryTheme.spacing.xs
                radius: win.galleryTheme.rounded.md
                color: win.galleryTheme.galleryPlaceholder

                Image {
                    id: photo
                    anchors.fill: parent
                    fillMode: Image.PreserveAspectFit
                    asynchronous: true
                    cache: true
                    smooth: true
                    sourceSize.width: 384
                    source: thumb.item.path ? win.fileUrl(thumb.item.path) : ""
                    opacity: status === Image.Ready ? 1 : 0
                    onStatusChanged: {
                        if (status === Image.Error)
                            win.shell.log("图库图片加载失败 " + thumb.item.path
                                + " status=" + status
                                + " sourceSize=" + sourceSize.width + "x" + sourceSize.height);
                    }
                    Behavior on opacity { NumberAnimation { duration: win.galleryTheme.galleryMotion } }
                }
            }

            Item {
                id: caption
                anchors.left: photoFrame.left
                anchors.right: photoFrame.right
                anchors.bottom: parent.bottom
                anchors.bottomMargin: win.galleryTheme.spacing.sm
                height: 20

                Text {
                    anchors.verticalCenter: parent.verticalCenter
                    text: String(thumb.item.time).slice(11, 16)
                    color: win.galleryTheme.galleryCardMuted
                    font: win.galleryTheme.textFont("label-sm")
                }

                Rectangle {
                    anchors.right: parent.right
                    width: sourceText.implicitWidth + 12
                    height: parent.height
                    radius: height / 2
                    color: win.galleryTheme.galleryCountBg
                    visible: sourceText.text !== ""
                    Text {
                        id: sourceText
                        anchors.centerIn: parent
                        text: thumb.item.source || ""
                        color: win.galleryTheme.galleryFg
                        font: win.galleryTheme.textFont("label-md")
                    }
                }
            }

            Row {
                anchors.top: photoFrame.top
                anchors.right: photoFrame.right
                anchors.margins: win.galleryTheme.spacing.xs
                spacing: win.galleryTheme.spacing.xs
                z: 1

                Rectangle {
                    width: 26
                    height: 26
                    radius: height / 2
                    visible: opacity > 0
                    opacity: thumb.on ? 1 : 0
                    color: win.galleryTheme.galleryPrimary
                    Accessible.ignored: true
                    Behavior on opacity { NumberAnimation { duration: win.galleryTheme.galleryMotion } }
                    Text {
                        anchors.centerIn: parent
                        text: "✓"
                        color: win.galleryTheme.galleryOnPrimary
                        font.family: F.ui
                        font.pixelSize: 15
                        Accessible.ignored: true
                    }
                }

                Rectangle {
                    width: 26
                    height: 26
                    radius: height / 2
                    visible: thumb.item.favorite || thumb.hover
                    color: thumb.item.favorite ? win.galleryTheme.galleryPrimary
                        : starMouse.containsMouse ? win.galleryTheme.gallerySelected : win.galleryTheme.galleryFrame
                    Accessible.role: Accessible.Button
                    Accessible.checkable: true
                    Accessible.checked: !!thumb.item.favorite
                    Accessible.name: "收藏"
                    Accessible.onPressAction: win.toggleOne(thumb.item.path)
                    Behavior on color { ColorAnimation { duration: win.galleryTheme.galleryMotion } }

                    Text {
                        anchors.centerIn: parent
                        text: thumb.item.favorite ? "★" : "☆"
                        color: thumb.item.favorite ? win.galleryTheme.galleryOnPrimary : win.galleryTheme.galleryFg
                        font.family: F.ui
                        font.pixelSize: 16
                        Accessible.ignored: true
                    }
                    MouseArea {
                        id: starMouse
                        anchors.fill: parent
                        hoverEnabled: true
                        cursorShape: Qt.PointingHandCursor
                        onPressed: win.toggleOne(thumb.item.path)
                    }
                }
            }

            MouseArea {
                id: cardMouse
                anchors.fill: parent
                hoverEnabled: true
                acceptedButtons: Qt.LeftButton | Qt.RightButton
                onPressed: mouse => {
                    page.forceActiveFocus();
                    if (mouse.button === Qt.RightButton) {
                        win.openCardMenu(thumb.item.path, cardMouse, mouse.x, mouse.y);
                        return;
                    }
                    var now = Date.now();
                    if (now - thumb.lastClick < 400) {
                        thumb.lastClick = 0;
                        thumb.dragArmed = false;
                        win.openPath(thumb.item.path);
                        return;
                    }
                    thumb.lastClick = now;
                    thumb.dragArmed = true;
                    thumb.dragStart = Qt.point(mouse.x, mouse.y);
                    win.selectFromClick(thumb.item.path, mouse.modifiers);
                }
                onPositionChanged: mouse => {
                    if (!thumb.dragArmed || !pressed) return;
                    if (Math.abs(mouse.x - thumb.dragStart.x) < 4 && Math.abs(mouse.y - thumb.dragStart.y) < 4) return;
                    thumb.dragArmed = false;
                    win.beginFileDrag();
                }
                onReleased: thumb.dragArmed = false
                onCanceled: thumb.dragArmed = false
            }
        }
    }
}
