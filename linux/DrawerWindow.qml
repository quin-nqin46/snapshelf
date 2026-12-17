import QtQuick
import Quickshell
import Quickshell.Wayland
import "layout.js" as L

// 每块屏的独立抽屉。贴边样式保留内凹圆角，浮动样式在卡片四周给阴影留空间。
// 平时整块点击穿透，只有感应区和展开后的抽屉本体接收鼠标。
PanelWindow {
    id: win

    required property var modelData
    required property var shell      // shell.qml 根对象

    property string variant: "card"
    readonly property bool card: variant === "card"

    readonly property real conc: L.DrawerConcave
    readonly property real winW: card ? L.CardShadowPad + L.CardDrawerW + L.CardInset : L.DrawerW + conc
    readonly property real winH: card ? L.CardInset + drawerPanel.implicitHeight + L.CardShadowPad : L.DrawerH + conc

    screen: modelData
    anchors.top: true
    anchors.right: true
    margins {
        top: win.card ? 0 : L.BorderInset
        right: win.card ? 0 : L.BorderInset
    }
    implicitWidth: winW
    implicitHeight: winH
    exclusiveZone: 0
    // 贴边样式在 Caelestia 边框（保留区）内侧，浮动卡片按屏幕边缘定位。
    exclusionMode: card ? ExclusionMode.Ignore : ExclusionMode.Normal
    color: "transparent"
    focusable: keyboardActive
    surfaceFormat.opaque: false
    visible: revealed || (card ? stage.opacity > 0 : stage.y > -winH + 1)

    WlrLayershell.layer: WlrLayer.Overlay
    WlrLayershell.namespace: "xitu-drawer"
    WlrLayershell.keyboardFocus: keyboardActive ? WlrKeyboardFocus.Exclusive : WlrKeyboardFocus.None

    readonly property string monitorName: modelData ? modelData.name : ""
    property alias stage: stage
    property alias panel: drawerPanel
    property bool revealed: false
    property bool pinned: false        // 快捷键打开：等鼠标进来再离开才收
    property bool keyboardActive: false
    property bool everHovered: false
    property bool externalDrag: false  // 别的程序拖着东西悬在抽屉或顶边感应带上
    property bool dropHold: false      // 刚拖入，先别收，让新图入场动画播完

    // ---- 展开 / 收起 ----
    // 与绳子共用桌面后端。KWin 由全屏窗口遮住感应条，主动唤出仍可见。
    function fullscreenHere() { return shell.desktop.fullscreenOn(win.modelData); }

    property bool pendingPin: false
    property bool pendingKeyboard: false
    Timer {
        id: fullscreenCheck
        interval: 150
        onTriggered: if (!win.fullscreenHere()) win.doReveal(win.pendingPin, win.pendingKeyboard)
    }

    function reveal(pin, keyboard) {
        if (!revealed && shell.desktop.maybeFullscreen(win.modelData)) {
            pendingPin = !!pin;
            pendingKeyboard = !!keyboard;
            shell.desktop.refresh();
            fullscreenCheck.restart();
            return;
        }
        doReveal(pin, keyboard);
    }

    function doReveal(pin, keyboard) {
        pinned = !!pin;
        if (keyboard) keyboardActive = true;
        else if (!revealed) keyboardActive = false;
        everHovered = false;
        retractTimer.stop();
        if (keyboardActive) peekTimer.stop();
        if (!revealed) {
            revealed = true;
            if (shell.debugReveal) shell.log("展开抽屉 " + monitorName);
        }
        if (keyboardActive) Qt.callLater(drawerPanel.focusFirst);
    }

    function retract() {
        if (revealed && shell.debugReveal) shell.log("收起抽屉 " + monitorName);
        revealed = false;
        pinned = false;
        keyboardActive = false;
        peekTimer.stop();
        retractTimer.stop();
    }

    function toggle() { if (revealed) retract(); else reveal(true, true); }

    function peek() {
        if (revealed) return;
        reveal(false);
        peekTimer.restart();
    }

    // 新图到达：展开 1.5 秒，新图在大图位置做入场动画；鼠标在里面就不收
    function popNew(path) {
        flashTimer.restart();
        drawerPanel.flashPath = path;
        reveal(false);
        peekTimer.restart();
    }

    // 以右上锚点计算大图落点，贴边样式在有右边栏的屏幕上也和抽屉对齐。
    function flyIn(shot) {
        if (fullscreenHere()) return false;
        flight.settle();
        var target = card
            ? Qt.rect(-L.CardInset - L.CardDrawerW + L.CardPad,
                      L.CardInset + L.CardContentY, L.CardBigW, L.CardBigH)
            : Qt.rect(-L.BorderInset - L.DrawerW + L.DrawerPad,
                      L.BorderInset + L.DrawerPad, L.DrawerBigW, L.DrawerBigH);
        peek();
        flight.start(shot, target, 0);
        return true;
    }

    CaptureFlight {
        id: flight
        screen: win.modelData
        shell: win.shell
        framed: false
        alignRight: true
        exclusionMode: win.exclusionMode
        onLanded: file => win.shell.hang(file, false, win.modelData)
    }

    Timer {
        id: peekTimer
        interval: L.DrawerPeekMs
        onTriggered: {
            if (drawerPanel.menuOpen > 0 || win.keyboardActive) return;
            win.dropHold = false;
            if (!panelHover.hovered && !win.externalDrag && !drawerPanel.ownDragging) win.retract();
        }
    }
    Timer {
        id: retractTimer
        interval: L.DrawerRetractDelay
        onTriggered: {
            if (drawerPanel.menuOpen > 0 || win.keyboardActive) return;
            if (win.dropHold || win.externalDrag) return;
            if (!panelHover.hovered && !drawerPanel.ownDragging) win.retract();
        }
    }
    // 从顶边感应带拖到抽屉要穿过一小段间隙；离开一小段时间再收。
    Timer {
        id: dragGrace
        interval: L.DrawerRetractDelay
        onTriggered: {
            if (edgeDrop.containsDrag || drawerDrop.containsDrag) return;
            win.externalDrag = false;
            if (win.dropHold && !peekTimer.running) peekTimer.restart();
            win.maybeRetract();
        }
    }
    Timer {
        id: flashTimer
        interval: L.DrawerPeekMs + 400
        onTriggered: drawerPanel.flashPath = ""
    }

    function noteDrag(active) {
        if (active) {
            if (!externalDrag && !drawerPanel.ownDragging) shell.log("有东西拖到抽屉上");
            externalDrag = true;
            dragGrace.stop();
            retractTimer.stop();
            peekTimer.stop();
        } else {
            dragGrace.restart();
        }
    }

    function maybeRetract() {
        if (drawerPanel.menuOpen > 0 || keyboardActive) return;
        if (dropHold || externalDrag || panelHover.hovered || drawerPanel.ownDragging) return;
        if (!revealed || (pinned && !everHovered)) return;
        retractTimer.restart();
    }

    // 拖入成功后保持展开一会儿，等 hang → popNew 的入场动画。快捷键钉住的不另计时。
    function holdOpen() {
        externalDrag = false;
        dragGrace.stop();
        retractTimer.stop();
        if (!revealed) reveal(false);
        if (!pinned) {
            dropHold = true;
            peekTimer.restart();
        }
    }

    function formatsOf(drop) {
        if (!drop || !drop.formats) return "";
        var out = [];
        for (var i = 0; i < drop.formats.length; i++) out.push(String(drop.formats[i]));
        return out.join(", ");
    }

    function takeDrop(drop) {
        if (drop && drop.acceptProposedAction) drop.acceptProposedAction();
        if (drawerPanel.ownDragging) {
            noteDrag(false);
            return;
        }
        var urls = L.dropUrls(drop, shell.log);
        var b64 = L.dropImageB64(drop, shell.log);
        if (shell.ingestDrop(urls, b64)) holdOpen();
        else shell.log("拖进来的内容里没有可用的图片，格式：" + formatsOf(drop));
        noteDrag(false);
    }

    // 浮动样式的输入区跟随卡片位移。贴边样式在拖入期间仍放宽到整窗。
    // 两条矩形加四个圆角圆（PanelWindow 里不能用内联 component，四个圆直接写开）。
    mask: Region {
        readonly property bool wide: win.externalDrag || drawerPanel.ownDragging
        x: win.card ? stage.x + L.CardRadius : (win.revealed && !wide ? win.conc : 0)
        y: win.card ? Math.round(stage.y) : 0
        width: !win.revealed ? 0 : (win.card ? stage.width - 2 * L.CardRadius : wide ? win.winW : win.winW - win.conc)
        height: !win.revealed ? 0 : (win.card ? stage.height : wide ? win.winH : win.winH - win.conc)

        Region {
            x: stage.x
            y: Math.round(stage.y) + L.CardRadius
            width: win.card && win.revealed ? stage.width : 0
            height: width > 0 ? stage.height - 2 * L.CardRadius : 0
        }
        Region {
            shape: RegionShape.Ellipse
            width: win.card && win.revealed ? 2 * L.CardRadius : 0
            height: width
            x: Math.round(stage.x)
            y: Math.round(stage.y)
        }
        Region {
            shape: RegionShape.Ellipse
            width: win.card && win.revealed ? 2 * L.CardRadius : 0
            height: width
            x: Math.round(stage.x + stage.width - width)
            y: Math.round(stage.y)
        }
        Region {
            shape: RegionShape.Ellipse
            width: win.card && win.revealed ? 2 * L.CardRadius : 0
            height: width
            x: Math.round(stage.x)
            y: Math.round(stage.y + stage.height - height)
        }
        Region {
            shape: RegionShape.Ellipse
            width: win.card && win.revealed ? 2 * L.CardRadius : 0
            height: width
            x: Math.round(stage.x + stage.width - width)
            y: Math.round(stage.y + stage.height - height)
        }
    }

    DropArea {
        id: drawerDrop
        anchors.fill: parent
        onEntered: win.noteDrag(true)
        onExited: win.noteDrag(false)
        onDropped: drop => win.takeDrop(drop)

        Item {
            id: stage
            x: win.card ? L.CardShadowPad : 0
            width: win.card ? L.CardDrawerW : win.width
            height: win.card ? drawerPanel.implicitHeight : win.height
            y: win.card ? L.CardInset - (win.revealed ? 0 : L.CardSlide)
                        : (win.revealed ? 0 : -win.winH)
            opacity: win.card && !win.revealed ? 0 : 1
            Behavior on y {
                NumberAnimation {
                    duration: win.revealed ? (win.card ? L.CardRevealMs : L.DrawerRevealMs)
                                           : (win.card ? L.CardHideMs : L.DrawerHideMs)
                    easing.type: win.revealed ? (win.card ? Easing.OutCubic : Easing.OutBack) : Easing.InCubic
                    easing.overshoot: 0.8
                }
            }
            Behavior on opacity {
                enabled: win.card
                NumberAnimation {
                    duration: win.revealed ? L.CardRevealMs : L.CardHideMs
                    easing.type: win.revealed ? Easing.OutCubic : Easing.InCubic
                }
            }

            HoverHandler {
                id: panelHover
                onHoveredChanged: {
                    if (hovered) {
                        win.shell.desktop.noteScreen(win.modelData);
                        win.everHovered = true;
                        retractTimer.stop();
                        peekTimer.stop();
                    } else if (drawerPanel.menuOpen > 0 || win.keyboardActive) {
                        return;
                    } else if (win.externalDrag) {
                        return;
                    } else if (win.revealed && (!win.pinned || win.everHovered)) {
                        win.dropHold = false;
                        retractTimer.restart();
                    }
                }
            }

            DrawerPanel {
                id: drawerPanel
                anchors.fill: parent
                shell: win.shell
                variant: win.variant
                dropHover: win.externalDrag && !ownDragging
                onMenuOpenChanged: if (menuOpen === 0) win.maybeRetract()
                onCloseRequested: win.retract()
            }
        }
    }

    // ---- 顶边感应区：顶边右段一条 4 像素窄带，鼠标停 0.25 秒展开 ----
    PanelWindow {
        id: edge
        screen: win.modelData
        anchors.top: true
        anchors.right: true
        implicitWidth: win.card ? L.CardSensorW : L.DrawerSensorW
        implicitHeight: L.DrawerSensorH
        exclusionMode: ExclusionMode.Ignore
        color: "transparent"
        focusable: false
        WlrLayershell.layer: win.shell.desktop.edgeLayer
        WlrLayershell.namespace: "xitu-drawer-edge"
        WlrLayershell.keyboardFocus: WlrKeyboardFocus.None

        // 拖着东西停在这条窄带上，和鼠标悬停一样 0.25 秒展开。
        // 悬停挂在 DropArea 上，免得再盖一层把拖放挡住。Wayland 拖放期间 HoverHandler 不触发。
        DropArea {
            id: edgeDrop
            anchors.fill: parent
            onEntered: {
                win.noteDrag(true);
                edgeTimer.restart();
                retractTimer.stop();
            }
            onExited: {
                edgeTimer.stop();
                win.noteDrag(false);
            }
            onDropped: drop => win.takeDrop(drop)

            HoverHandler {
                id: edgeHover
                onHoveredChanged: {
                    if (hovered) {
                        win.shell.desktop.noteScreen(win.modelData);
                        edgeTimer.restart();
                        retractTimer.stop();
                    } else {
                        edgeTimer.stop();
                        if (drawerPanel.menuOpen > 0 || win.keyboardActive) return;
                        if (win.externalDrag) return;
                        // 从顶边往抽屉移动要跨过一小段间隙；0.5 秒内没到就收起
                        if (win.revealed && !win.pinned && !panelHover.hovered) retractTimer.restart();
                    }
                }
            }
        }

        Timer {
            id: edgeTimer
            interval: L.DrawerRevealDelay
            onTriggered: if (edgeHover.hovered || edgeDrop.containsDrag) win.reveal(false)
        }
    }
}
