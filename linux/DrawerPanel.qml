import QtQuick
import QtQuick.Controls
import QtQuick.Window
import QtQuick.Shapes
import QtQuick.Effects
import Qt.labs.platform as Native
import Quickshell
import Quickshell.Widgets
import "layout.js" as L
import "fonts.js" as F

// 抽屉本体：浮动卡片和贴边样式共用条目、拖放与右键菜单。
// 窗口壳和悬停逻辑在 DrawerWindow.qml；这里只依赖 shell 的现有函数，
// 所以能在 tools 里配一个假 shell 离屏渲染。
// edge 坐标：底板右缘贴窗口右缘（即屏幕右边框内沿），顶缘贴屏幕顶边框内沿，
// 窗口比底板多出左侧和下方的内凹圆角空间（layout.js 的 DrawerConcave）。
// bare：不画底板和内凹角，只放内容（并进 Caelestia 时底板由外壳的抽屉底色画），尺寸就是 DrawerW × DrawerH。
Item {
    id: panel

    required property var shell
    property var theme: shell.theme   // 要 drawerSurface/SurfaceHigh/Fg/FgDim/Primary 五个颜色；外壳可换成自己的
    property bool bare: false
    property int menuOpen: 0          // 右键菜单开着时不许收起（窗口读这个）
    property string flashPath: ""     // 新图到达：大图位置的缩放+淡入
    property bool dropHover: false    // 外部拖着东西悬在抽屉上：描边 +「松手放进系图」
    property bool ownDragging: false  // 自己的格子正在往外拖，不当外部拖入
    signal closeRequested()

    focus: true
    Keys.onEscapePressed: event => {
        panel.closeRequested();
        event.accepted = true;
    }
    // 屏幕倍率：Wayland 分数缩放时 Screen 报的是取整后的输出倍率（1.25 屏报 2），略微超采样，缩小显示更清晰
    readonly property real pixelRatio: Math.max(1, Screen.devicePixelRatio || 1)

    property string variant: "edge"
    readonly property bool card: !bare && variant === "card"
    readonly property real w: width
    readonly property real h: height
    readonly property real conc: bare || card ? 0 : L.DrawerConcave
    readonly property real bodyW: w - conc
    readonly property real bodyH: h - conc

    // 窗口里接收鼠标的范围是底板矩形（conc, 0, bodyW, bodyH），由 DrawerWindow 的 mask 自己算。

    // ---- 数据：live 条目、最新在前，大图 1 张 + 小格最多 6 张 ----
    ListModel { id: items }
    property int liveCount: 0

    implicitHeight: card ? L.cardDrawerHeight(liveCount) : 0

    function sync() {
        var ids = [];
        var rows = [];
        var count = 0;
        var limit = 1 + (card ? L.CardCols * L.CardRows : L.DrawerTileCount);
        for (var i = shell.line.count - 1; i >= 0; i--) {
            if (!card && rows.length >= limit) break;
            var e = shell.line.get(i);
            if (e.gone) continue;
            count++;
            if (rows.length >= limit) continue;
            ids.push(e.entryId);
            rows.push({ entryId: e.entryId, path: e.path });
        }
        liveCount = count;
        if (ids.length === items.count) {
            var same = true;
            for (var j = 0; j < ids.length; j++)
                if (items.get(j).entryId !== ids[j]) { same = false; break; }
            if (same) {
                for (var k = 0; k < rows.length; k++)
                    if (items.get(k).path !== rows[k].path) items.setProperty(k, "path", rows[k].path);
                return;
            }
        }
        items.clear();
        for (var k = 0; k < rows.length; k++) items.append(rows[k]);
    }

    Connections {
        target: panel.shell.line
        function onDataChanged() { panel.sync(); }
        function onCountChanged() { panel.sync(); }
    }
    Component.onCompleted: panel.sync()

    // ---- 键盘导航与排序 ----
    function focusableChain() {
        var list = [];
        if (panel.card) {
            list.push(captureBtn);
            list.push(galleryBtn);
        }
        for (var i = 0; i < tiles.count; i++) {
            var t = tiles.itemAt(i);
            if (t) list.push(t);
        }
        return list;
    }

    function focusFirst() {
        if (tiles.count > 0 && tiles.itemAt(0)) {
            tiles.itemAt(0).forceActiveFocus();
            return;
        }
        if (panel.card) {
            captureBtn.forceActiveFocus();
            return;
        }
        panel.forceActiveFocus();
    }

    function focusTileById(id) {
        for (var i = 0; i < tiles.count; i++) {
            var t = tiles.itemAt(i);
            if (t && t.entryId === id) {
                t.forceActiveFocus();
                return;
            }
        }
        focusFirst();
    }

    function focusStep(currentItem, delta) {
        var chain = focusableChain();
        if (chain.length === 0) {
            panel.forceActiveFocus();
            return;
        }
        var idx = chain.indexOf(currentItem);
        var next = idx < 0 ? 0 : (idx + delta + chain.length) % chain.length;
        chain[next].forceActiveFocus();
    }

    function discardTileFromKeyboard(entryId, idx) {
        var nextId = "";
        if (idx + 1 < tiles.count && tiles.itemAt(idx + 1)) nextId = tiles.itemAt(idx + 1).entryId;
        else if (idx > 0 && tiles.itemAt(idx - 1)) nextId = tiles.itemAt(idx - 1).entryId;
        panel.shell.discard(entryId);
        if (nextId !== "") Qt.callLater(focusTileById, nextId);
        else Qt.callLater(focusFirst);
    }

    function moveTileBy(entryId, delta) {
        if (typeof panel.shell.moveEntry !== "function") return;
        var liveIds = [];
        for (var i = 0; i < panel.shell.line.count; i++) {
            var e = panel.shell.line.get(i);
            if (!e.gone) liveIds.push(e.entryId);
        }
        if (liveIds.length < 2) return;
        var curSlot = liveIds.indexOf(entryId);
        if (curSlot < 0) return;
        // 抽屉按最新在前排（与 shell.line 顺序相反）
        var target = Math.max(0, Math.min(liveIds.length - 1, curSlot - delta));
        if (target === curSlot) return;
        panel.shell.moveEntry(entryId, target);
        Qt.callLater(focusTileById, entryId);
    }

    Rectangle {
        visible: panel.card
        anchors.fill: parent
        radius: L.CardRadius
        color: panel.theme.drawerSurface
        border.width: panel.dropHover ? 2 : 1
        border.color: panel.dropHover ? panel.theme.drawerPrimary : panel.theme.drawerOutline

        layer.enabled: panel.card
        layer.effect: MultiEffect {
            shadowEnabled: true
            shadowVerticalOffset: 4
            shadowBlur: 0.55
            shadowOpacity: 0.30
            blurMax: 10
        }
    }

    component HeaderButton: Button {
        id: control
        required property string label
        required property string glyph
        property var icons: []
        signal activated()

        width: L.CardHeaderH
        height: L.CardHeaderH
        implicitWidth: L.CardHeaderH
        implicitHeight: L.CardHeaderH
        padding: 0
        hoverEnabled: true
        focusPolicy: Qt.StrongFocus
        activeFocusOnTab: true
        Accessible.role: Accessible.Button
        Accessible.name: label
        Accessible.onPressAction: activated()

        onClicked: activated()
        Keys.onReturnPressed: event => { activated(); event.accepted = true; }
        Keys.onEnterPressed: event => { activated(); event.accepted = true; }
        Keys.onEscapePressed: event => { panel.closeRequested(); event.accepted = true; }
        Keys.onLeftPressed: event => { panel.focusStep(control, -1); event.accepted = true; }
        Keys.onRightPressed: event => { panel.focusStep(control, 1); event.accepted = true; }
        Keys.onDownPressed: event => { panel.focusStep(control, 1); event.accepted = true; }
        Keys.onTabPressed: event => { panel.focusStep(control, (event.modifiers & Qt.ShiftModifier) ? -1 : 1); event.accepted = true; }
        Keys.onBacktabPressed: event => { panel.focusStep(control, -1); event.accepted = true; }

        background: Rectangle {
            radius: L.CardTileRadius
            color: (control.hovered || control.down) ? panel.theme.drawerSurfaceHigh : "transparent"
            border.width: control.visualFocus ? 2 : 0
            border.color: panel.theme.drawerPrimary
        }

        contentItem: Item {
            // 优先用系统图标主题里的图标（KDE 下是 Breeze），找不到再退回字符
            IconImage {
                id: themeIcon
                anchors.centerIn: parent
                implicitSize: 16
                source: {
                    for (var i = 0; i < control.icons.length; i++) {
                        var p = Quickshell.iconPath(control.icons[i], true);
                        if (p) return p;
                    }
                    return "";
                }
                visible: status === Image.Ready
            }
            Text {
                anchors.centerIn: parent
                visible: !themeIcon.visible
                text: control.glyph
                color: panel.theme.drawerFg
                font.pixelSize: 18
            }
        }

        HoverHandler { cursorShape: Qt.PointingHandCursor }
    }

    Item {
        visible: panel.card
        z: 1
        x: L.CardPad
        y: L.CardPad
        width: L.CardBigW
        height: L.CardHeaderH

        Row {
            anchors.left: parent.left
            anchors.verticalCenter: parent.verticalCenter
            spacing: L.CardGap

            Text {
                anchors.verticalCenter: parent.verticalCenter
                text: "系图"
                font.family: F.ui
                color: panel.theme.drawerFg
                font.pixelSize: 14
                font.weight: Font.Medium
            }
            Text {
                anchors.verticalCenter: parent.verticalCenter
                text: panel.liveCount + " 张"
                font.family: F.ui
                color: panel.theme.drawerFgDim
                font.pixelSize: 12
            }
        }

        Row {
            anchors.right: parent.right
            spacing: 4

            HeaderButton {
                id: captureBtn
                label: "截图"
                glyph: "⛶"
                icons: ["camera-photo-symbolic", "camera-photo"]
                onActivated: {
                    panel.shell.capture();
                    panel.closeRequested();
                }
            }
            HeaderButton {
                id: galleryBtn
                label: "图库"
                glyph: "▧"
                icons: ["view-preview-symbolic", "folder-pictures-symbolic", "image-x-generic-symbolic", "folder-pictures"]
                onActivated: {
                    panel.shell.openGallery();
                    panel.closeRequested();
                }
            }
        }
    }

    Item {
        visible: panel.card && items.count === 0
        x: L.CardPad
        y: L.CardContentY
        width: L.CardBigW
        height: panel.height - y - L.CardPad

        Column {
            anchors.centerIn: parent
            spacing: 2

            Text {
                anchors.horizontalCenter: parent.horizontalCenter
                text: "还没有截图"
                font.family: F.ui
                color: panel.theme.drawerFg
                font.pixelSize: 13
            }
            Text {
                anchors.horizontalCenter: parent.horizontalCenter
                text: "截一张图，或把图片拖到这里"
                font.family: F.ui
                color: panel.theme.drawerFgDim
                font.pixelSize: 12
            }
        }
    }

    // 底板路径：顺时针一圈。两个贴边框的角（左上、右下）内凹，左下大圆角，右上顺着屏幕角小圆角。
    Shape {
        visible: !panel.bare && !panel.card
        anchors.fill: parent
        preferredRendererType: Shape.CurveRenderer
        asynchronous: false

        ShapePath {
            startX: 0
            startY: 0
            strokeWidth: panel.dropHover ? 2 : -1
            strokeColor: panel.theme.drawerPrimary
            fillColor: panel.theme.drawerSurface

            // 左上：贴顶边框的内凹角（圆心在 (0, conc)）
            PathArc {
                relativeX: panel.conc; relativeY: panel.conc
                radiusX: panel.conc; radiusY: panel.conc
                direction: PathArc.Clockwise
            }
            PathLine { relativeX: 0; relativeY: panel.bodyH - L.DrawerCorner - panel.conc }
            // 左下：外凸大圆角
            PathArc {
                relativeX: L.DrawerCorner; relativeY: L.DrawerCorner
                radiusX: L.DrawerCorner; radiusY: L.DrawerCorner
                direction: PathArc.Counterclockwise
            }
            PathLine { relativeX: panel.bodyW - L.DrawerCorner - panel.conc; relativeY: 0 }
            // 右下：贴右边框的内凹角，往下顺进边框（圆心在 (w - conc, bodyH + conc)）
            PathArc {
                relativeX: panel.conc; relativeY: panel.conc
                radiusX: panel.conc; radiusY: panel.conc
                direction: PathArc.Clockwise
            }
            PathLine { relativeX: 0; relativeY: -(panel.h - L.DrawerTopRight) }
            // 右上：填满边框内侧的圆角
            PathArc {
                relativeX: -L.DrawerTopRight; relativeY: -L.DrawerTopRight
                radiusX: L.DrawerTopRight; radiusY: L.DrawerTopRight
                direction: PathArc.Counterclockwise
            }
            PathLine { relativeX: -(panel.w - L.DrawerTopRight); relativeY: 0 }
        }
    }

    // 外部拖入悬停：内容区盖一层底板色，正中写提示（六格满时没有空角可放）。
    // 描边在底板 ShapePath 上换成主色。
    Rectangle {
        visible: panel.dropHover
        z: 20
        x: panel.card ? L.CardPad : panel.conc + L.DrawerPad - 2
        y: panel.card ? L.CardContentY : L.DrawerPad - 2
        width: panel.card ? L.CardBigW : panel.bodyW - 2 * L.DrawerPad + 4
        height: panel.card ? panel.height - y - L.CardPad : panel.bodyH - 2 * L.DrawerPad + 4
        radius: panel.card ? L.CardBigRadius : 12
        color: Qt.rgba(panel.theme.drawerSurface.r, panel.theme.drawerSurface.g,
                       panel.theme.drawerSurface.b, 0.8)
        // 没有底板描边时，主色描边画在这层上
        border.width: panel.bare ? 2 : 0
        border.color: panel.theme.drawerPrimary

        Text {
            anchors.centerIn: parent
            text: "松手放进系图"
            color: panel.theme.drawerPrimary
            font.pixelSize: 14
            font.family: F.ui
        }
    }

    // ---- 空态 ----
    Text {
        x: panel.conc + (panel.bodyW - width) / 2
        y: (panel.bodyH - height) / 2
        text: "还没有截图"
        color: panel.theme.drawerFgDim
        font.pixelSize: 13
        font.family: F.ui
        visible: !panel.card && items.count === 0
    }

    // ---- 条目 ----
    Repeater {
        id: tiles
        model: items

        delegate: Item {
            id: tile

            required property int index
            required property string entryId
            required property string path

            readonly property bool big: index === 0
            readonly property var theme: panel.theme
            readonly property string fileName: {
                var i = path.lastIndexOf("/");
                return i >= 0 ? path.substring(i + 1) : path;
            }
            readonly property bool favorite: {
                var parts = path.split("/");
                return parts.length >= 2 && parts[parts.length - 2] === "收藏";
            }
            readonly property url fileUrl: "file://" + path
            readonly property bool flashing: panel.flashPath !== "" && panel.flashPath === path && big

            readonly property real corner: panel.card ? (big ? L.CardBigRadius : L.CardTileRadius) : (big ? 12 : 8)

            focus: false
            activeFocusOnTab: true
            Accessible.role: Accessible.Button
            Accessible.name: tile.fileName + (tile.favorite ? "，已收藏" : "")
            Accessible.description: "Enter 或空格复制，Ctrl+O 打开，E 编辑，Ctrl+S 另存为，F 收藏，Delete 取下，Alt+左右方向键换位置，Shift+F10 打开菜单"
            Accessible.onPressAction: tile.copyTile()

            function copyTile() {
                panel.shell.copyFile(tile.path);
                if (panel.card) copiedTimer.restart();
            }

            Keys.onPressed: event => {
                var mods = event.modifiers;
                var ctrl = (mods & Qt.ControlModifier) !== 0;
                var alt = (mods & Qt.AltModifier) !== 0;
                var shift = (mods & Qt.ShiftModifier) !== 0;

                if (event.key === Qt.Key_Escape) {
                    panel.closeRequested();
                    event.accepted = true;
                    return;
                }
                if ((event.key === Qt.Key_Return || event.key === Qt.Key_Enter || event.key === Qt.Key_Space) && !ctrl && !alt) {
                    tile.copyTile();
                    event.accepted = true;
                    return;
                }
                if (event.key === Qt.Key_O && ctrl && !alt) {
                    panel.shell.openFile(tile.path);
                    event.accepted = true;
                    return;
                }
                if (event.key === Qt.Key_E && !ctrl && !alt) {
                    if (typeof panel.shell.editFile === "function") panel.shell.editFile(tile.path);
                    event.accepted = true;
                    return;
                }
                if (event.key === Qt.Key_S && ctrl && !alt) {
                    if (typeof panel.shell.saveAs === "function") panel.shell.saveAs(tile.path);
                    event.accepted = true;
                    return;
                }
                if (event.key === Qt.Key_F && !ctrl && !alt) {
                    panel.shell.setFavorite(tile.path, !tile.favorite);
                    event.accepted = true;
                    return;
                }
                if ((event.key === Qt.Key_Delete || event.key === Qt.Key_Backspace) && !ctrl && !alt) {
                    panel.discardTileFromKeyboard(tile.entryId, tile.index);
                    event.accepted = true;
                    return;
                }
                if (event.key === Qt.Key_Left && alt && !ctrl) {
                    panel.moveTileBy(tile.entryId, -1);
                    event.accepted = true;
                    return;
                }
                if (event.key === Qt.Key_Right && alt && !ctrl) {
                    panel.moveTileBy(tile.entryId, 1);
                    event.accepted = true;
                    return;
                }
                if ((event.key === Qt.Key_Left || event.key === Qt.Key_Up) && !ctrl && !alt) {
                    panel.focusStep(tile, -1);
                    event.accepted = true;
                    return;
                }
                if ((event.key === Qt.Key_Right || event.key === Qt.Key_Down) && !ctrl && !alt) {
                    panel.focusStep(tile, 1);
                    event.accepted = true;
                    return;
                }
                if (event.key === Qt.Key_Tab && !ctrl && !alt) {
                    panel.focusStep(tile, shift ? -1 : 1);
                    event.accepted = true;
                    return;
                }
                if (event.key === Qt.Key_Backtab && !ctrl && !alt) {
                    panel.focusStep(tile, -1);
                    event.accepted = true;
                    return;
                }
                if (event.key === Qt.Key_Menu || (event.key === Qt.Key_F10 && shift)) {
                    panel.menuShown();
                    panel.pick(tile);
                    tileMenu.open(tile);
                    event.accepted = true;
                    return;
                }
            }

            x: panel.card ? L.CardPad + (big ? 0 : (index - 1) % L.CardCols * (L.CardTileW + L.CardGap))
               : panel.conc + (big ? L.DrawerPad
                   : L.DrawerPad + L.DrawerBigW + L.DrawerGap + (index - 1) % L.DrawerCols * (L.DrawerTileW + L.DrawerGap))
            y: panel.card ? (big ? L.CardContentY : L.CardContentY + L.CardBigH + L.CardGap
                           + Math.floor((index - 1) / L.CardCols) * (L.CardTileH + L.CardGap))
               : big ? L.DrawerPad
                   : L.DrawerPad + Math.floor((index - 1) / L.DrawerCols) * (L.DrawerTileH + L.DrawerGap)
            width: panel.card ? (big ? L.CardBigW : L.CardTileW) : (big ? L.DrawerBigW : L.DrawerTileW)
            height: panel.card ? (big ? L.CardBigH : L.CardTileH) : (big ? L.DrawerBigH : L.DrawerTileH)
            transformOrigin: Item.Center

            // 新图入场：缩放 + 淡入
            property real flashScale: 1
            property real flashOpacity: 1
            opacity: flashOpacity
            scale: flashScale

            ParallelAnimation {
                id: flashAnim
                NumberAnimation { target: tile; property: "flashOpacity"; to: 1; duration: 320; easing.type: Easing.OutCubic }
                NumberAnimation { target: tile; property: "flashScale"; to: 1; duration: 450; easing.type: Easing.OutCubic }
            }
            onFlashingChanged: if (flashing) {
                flashScale = 1.15;
                flashOpacity = 0;
                flashAnim.restart();
            }

            ClippingRectangle {
                anchors.fill: parent
                radius: tile.corner
                color: panel.theme.drawerSurfaceHigh

                Image {
                    anchors.fill: parent
                    source: {
                        var rev = typeof panel.shell.thumbRev === "function" ? panel.shell.thumbRev(tile.path) : 0;
                        return rev > 0 ? String(tile.fileUrl) + "?v=" + rev : tile.fileUrl;
                    }
                    // 按格子实际大小 × 屏幕倍率解码，分数缩放（如 1.25）下也不拉伸发糊；
                    // PNG 本来就要整张解码，加大目标尺寸只多一点显存（7 张合计约 1 MB）
                    sourceSize: Qt.size(Math.ceil(width * panel.pixelRatio), Math.ceil(height * panel.pixelRatio))
                    asynchronous: true
                    cache: true
                    fillMode: Image.PreserveAspectCrop
                    smooth: true
                    mipmap: true
                }

                // 悬停或键盘聚焦描边
                Rectangle {
                    anchors.fill: parent
                    radius: tile.corner
                    color: "transparent"
                    border.width: (hitArea.containsMouse || tile.activeFocus) ? 2 : 0
                    border.color: panel.theme.drawerPrimary
                    Behavior on border.width { NumberAnimation { duration: 120 } }
                }

                // 大图左下角：截图时间（文件名抠不出时间就不显示）
                Rectangle {
                    visible: tile.big && caption.text !== ""
                    anchors.left: parent.left
                    anchors.bottom: parent.bottom
                    anchors.margins: 8
                    width: caption.implicitWidth + 14
                    height: 22
                    radius: 6
                    color: Qt.rgba(0, 0, 0, 0.45)

                    Text {
                        id: caption
                        anchors.centerIn: parent
                        text: L.timeAgo(tile.path)
                        color: "white"
                        font.pixelSize: 11
                        font.family: F.ui
                    }
                }
            }

            // 收藏星标（右上角，不接收鼠标；画法和 Card 一致）
            Canvas {
                visible: tile.favorite
                anchors.right: parent.right
                anchors.top: parent.top
                anchors.rightMargin: tile.big ? -4 : -5
                anchors.topMargin: tile.big ? -4 : -5
                width: 17
                height: 17
                z: 2
                onPaint: {
                    var ctx = getContext("2d");
                    ctx.reset();
                    var pts = [[12, 1], [14.586, 8.44], [22.462, 8.601], [16.185, 13.36], [18.466, 20.899],
                               [12, 16.4], [5.534, 20.899], [7.815, 13.36], [1.538, 8.601], [9.414, 8.44]];
                    function star(dx, dy, fill, stroke, sw) {
                        ctx.save();
                        ctx.translate(dx, dy);
                        ctx.scale(width / 24, height / 24);
                        ctx.beginPath();
                        ctx.moveTo(pts[0][0], pts[0][1]);
                        for (var i = 1; i < pts.length; i++) ctx.lineTo(pts[i][0], pts[i][1]);
                        ctx.closePath();
                        ctx.fillStyle = fill;
                        ctx.fill();
                        if (stroke !== "") {
                            ctx.strokeStyle = stroke;
                            ctx.lineWidth = sw;
                            ctx.lineJoin = "round";
                            ctx.stroke();
                        }
                        ctx.restore();
                    }
                    ctx.globalAlpha = 0.18;
                    star(0, 1, "black", "black", 2.4 * 24 / width);
                    ctx.globalAlpha = 1;
                    star(0, 0, L.Red, "white", 1.8 * 24 / width);
                }
                Component.onCompleted: requestPaint()
            }

            Rectangle {
                visible: panel.card && copiedTimer.running
                anchors.centerIn: parent
                width: copiedLabel.implicitWidth + 14
                height: 22
                radius: L.CardTileRadius
                color: panel.theme.drawerSurface

                Text {
                    id: copiedLabel
                    anchors.centerIn: parent
                    text: "已复制"
                    font.family: F.ui
                    color: panel.theme.drawerFg
                    font.pixelSize: 12
                }
            }

            Timer { id: copiedTimer; interval: L.CopiedHint }

            MouseArea {
                id: hitArea
                anchors.fill: parent
                hoverEnabled: true
                acceptedButtons: Qt.LeftButton | Qt.RightButton
                cursorShape: Qt.PointingHandCursor

                property point pressAt
                property bool moved: false
                property bool held: false
                property real lastClick: 0

                onPressed: mouse => {
                    if (mouse.button === Qt.RightButton) {
                        panel.menuShown();
                        panel.pick(tile);
                        tileMenu.open();
                        return;
                    }
                    pressAt = Qt.point(mouse.x, mouse.y);
                    moved = false;
                    held = false;
                    if (typeof panel.shell.editFile === "function") holdTimer.restart();
                }

                onPositionChanged: mouse => {
                    // hoverEnabled 时不按键移动也会进来；只有按住左键才算拖
                    if (moved || held || !(mouse.buttons & Qt.LeftButton)) return;
                    var dx = mouse.x - pressAt.x;
                    var dy = mouse.y - pressAt.y;
                    if (Math.hypot(dx, dy) < 6) return;
                    moved = true;
                    holdTimer.stop();
                    clickTimer.stop();
                    tile.startExternalDrag();
                }

                onReleased: mouse => {
                    if (mouse.button !== Qt.LeftButton) return;
                    holdTimer.stop();
                    if (moved || held) return;
                    var now = Date.now();
                    if (now - lastClick < L.ClickDelay) {
                        // 双击：只打开，不复制
                        clickTimer.stop();
                        lastClick = 0;
                        panel.shell.openFile(tile.path);
                        return;
                    }
                    lastClick = now;
                    clickTimer.restart();
                }

                onCanceled: holdTimer.stop()
            }

            Timer {
                id: holdTimer
                interval: L.HoldToEdit
                onTriggered: {
                    hitArea.held = true;
                    clickTimer.stop();
                    panel.shell.editFile(tile.path);
                }
            }

            Timer {
                id: clickTimer
                interval: L.ClickDelay
                onTriggered: {
                    panel.shell.copyFile(tile.path);
                    if (panel.card) copiedTimer.restart();
                }
            }

            // 拖出一份给别的程序（只 Copy，图留在抽屉里）
            function startExternalDrag() {
                panel.ownDragging = true;
                dragProxy.Drag.active = true;
            }

            Item {
                id: dragProxy
                width: 1
                height: 1
                Drag.dragType: Drag.Automatic
                Drag.supportedActions: Qt.CopyAction
                Drag.proposedAction: Qt.CopyAction
                Drag.mimeData: ({ "text/uri-list": tile.fileUrl + "\r\n" })
                Drag.imageSource: tile.fileUrl
                Drag.imageSourceSize: Qt.size(tile.width, tile.height)
                Drag.onDragFinished: dropAction => {
                    dragProxy.Drag.active = false;
                    panel.ownDragging = false;
                }
            }
        }
    }

    property var picked: null   // 右键菜单当前指向的条目

    function pick(tile) { picked = tile; }

    function menuShown() {
        menuOpen++;
    }

    function menuHidden() {
        menuOpen = Math.max(0, menuOpen - 1);
    }

    Native.Menu {
        id: tileMenu
        onAboutToHide: panel.menuHidden()

        Native.MenuItem {
            text: "打开图库"
            onTriggered: {
                panel.shell.openGallery();
                panel.closeRequested();
            }
        }
        Native.MenuSeparator {}
        Native.MenuItem { text: "复制"; visible: !!panel.picked; onTriggered: panel.shell.copyFile(panel.picked.path) }
        Native.MenuItem {
            text: "另存为…"
            visible: !!panel.picked && typeof panel.shell.saveAs === "function"
            onTriggered: panel.shell.saveAs(panel.picked.path)
        }
        Native.MenuItem { text: "打开"; visible: !!panel.picked; onTriggered: panel.shell.openFile(panel.picked.path) }
        Native.MenuItem {
            text: "编辑"
            visible: !!panel.picked && typeof panel.shell.editFile === "function"
            onTriggered: panel.shell.editFile(panel.picked.path)
        }
        Native.MenuItem {
            visible: !!panel.picked
            text: panel.picked && panel.picked.favorite ? "取消收藏" : "收藏"
            onTriggered: panel.shell.setFavorite(panel.picked.path, !panel.picked.favorite)
        }
        Native.MenuItem { text: "在文件管理器中显示"; visible: !!panel.picked; onTriggered: panel.shell.revealFile(panel.picked.path) }
        Native.MenuSeparator {}
        Native.MenuItem { text: "取下"; visible: !!panel.picked; onTriggered: panel.shell.discard(panel.picked.entryId) }
    }
}
