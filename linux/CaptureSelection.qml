import QtQuick
import Quickshell
import Quickshell.Wayland
import "fonts.js" as F

// 冻结图解码完成才映射浮层。选区之外压暗，裁剪始终用原图。
PanelWindow {
    id: win

    property var shot: null
    property var hostScreen: null
    required property color accent
    property bool kwin: false
    signal selected(rect box)
    signal canceled()
    signal imageFailed()

    screen: hostScreen
    // 冻结图就绪后锁住，不再跟着 Image.status 走：窗口一映射，里面的 Image 会重新加载，
    // status 回到 Loading 又把窗口隐藏，形成「visible」绑定循环，浮层永远出不来。
    property bool imageReady: false
    // 浮层刚映射时合成器还没把光标交给它，先按快捷键时的光标位置高亮窗口；
    // 否则头一两帧整屏压暗、随后光标下的窗口才亮起，看着像闪了一下。
    property bool pointerSeen: false
    onShotChanged: {
        imageReady = false;
        pointerSeen = false;
    }
    visible: shot !== null && hostScreen !== null && imageReady
    // 底色透明：冻结图第一帧还没画上时露出的是真实桌面（和冻结图一模一样），不会黑一下；
    // 不透明的整屏图层还可能让 KWin 切到直接扫描输出，显示器跟着闪一下。
    color: "transparent"
    anchors.top: true
    anchors.left: true
    anchors.right: true
    anchors.bottom: true
    exclusionMode: ExclusionMode.Ignore
    // 焦点属性写成常量：绑在 visible 上时，Quickshell 改焦点会重建图层、回头再改 visible，形成绑定循环。
    // 窗口只在冻结图就绪后才映射，未映射时独占键盘不起作用。
    focusable: true
    WlrLayershell.layer: WlrLayer.Overlay
    // KWin 按 layer-shell 命名空间判定窗口类型，不认识的名字一律当普通窗口，
    // 会被「缩放」特效做打开 / 关闭动画，冻结画面因此先缩后放、看着像抽了一下。
    // 「dock」是 KWin 认识的类型，不参与这类动画；其他桌面保留原名，便于写图层规则。
    WlrLayershell.namespace: kwin ? "dock" : "xitu-capture"
    WlrLayershell.keyboardFocus: WlrKeyboardFocus.Exclusive

    function windowAt(x, y) {
        var windows = shot ? shot.windows : [];
        for (var i = 0; i < windows.length; i++) {
            var b = windows[i];
            if (x >= b.x && x < b.x + b.w && y >= b.y && y < b.y + b.h)
                return Qt.rect(b.x, b.y, b.w, b.h);
        }
        return Qt.rect(0, 0, 0, 0);
    }

    function pixelSpan(start, length, limit, scale) {
        return Math.min(Math.round(limit * scale), Math.ceil((start + length) * scale))
            - Math.floor(start * scale);
    }

    Item {
        anchors.fill: parent
        focus: true
        Keys.onEscapePressed: event => {
            event.accepted = true;
            win.canceled();
        }

        Image {
            id: frozen
            anchors.fill: parent
            source: win.shot ? "file://" + win.shot.path.split("/").map(encodeURIComponent).join("/") : ""
            fillMode: Image.Stretch
            asynchronous: true
            cache: true   // 同一张冻结图在窗口重建时直接取缓存，不再重新解码
            onStatusChanged: {
                if (status === Image.Ready) win.imageReady = true;
                else if (status === Image.Error) win.imageFailed();
            }
        }

        Item {
            id: shade
            anchors.fill: parent
            readonly property color tint: Qt.rgba(0, 0, 0, 0.35)
            readonly property rect box: pointer.dragging ? pointer.dragBox
                : pointer.containsMouse ? win.windowAt(pointer.mouseX, pointer.mouseY)
                : !win.pointerSeen && win.shot && win.shot.cursor ? win.windowAt(win.shot.cursor.x, win.shot.cursor.y)
                : Qt.rect(0, 0, 0, 0)
            readonly property bool marked: box.width > 0 && box.height > 0

            Rectangle { width: parent.width; height: shade.marked ? shade.box.y : parent.height; color: shade.tint }
            Rectangle {
                visible: shade.marked
                y: shade.box.y + shade.box.height
                width: parent.width
                height: Math.max(0, parent.height - y)
                color: shade.tint
            }
            Rectangle {
                visible: shade.marked
                y: shade.box.y
                width: shade.box.x
                height: shade.box.height
                color: shade.tint
            }
            Rectangle {
                visible: shade.marked
                x: shade.box.x + shade.box.width
                y: shade.box.y
                width: Math.max(0, parent.width - x)
                height: shade.box.height
                color: shade.tint
            }
            Rectangle {
                visible: shade.marked
                x: shade.box.x
                y: shade.box.y
                width: shade.box.width
                height: shade.box.height
                color: "transparent"
                border.width: 2
                border.color: win.accent
            }
            Rectangle {
                visible: shade.marked
                x: Math.max(0, Math.min(shade.box.x, parent.width - width))
                y: shade.box.y >= height + 4 ? shade.box.y - height - 4 : shade.box.y + 4
                width: dimensions.implicitWidth + 14
                height: dimensions.implicitHeight + 8
                radius: 4
                color: "#E6222530"
                Text {
                    id: dimensions
                    anchors.centerIn: parent
                    text: win.shot && shade.marked
                        ? win.pixelSpan(shade.box.x, shade.box.width, win.shot.w, win.shot.scale)
                            + " × " + win.pixelSpan(shade.box.y, shade.box.height, win.shot.h, win.shot.scaleY)
                        : ""
                    color: "white"
                    font.family: F.ui
                    font.pixelSize: 13
                }
            }
        }

        MouseArea {
            id: pointer
            anchors.fill: parent
            hoverEnabled: true
            acceptedButtons: Qt.LeftButton | Qt.RightButton
            cursorShape: Qt.CrossCursor
            property point start
            property bool dragging: false
            property rect dragBox
            onContainsMouseChanged: if (containsMouse) win.pointerSeen = true

            function updateDrag(px, py) {
                var dx = px - start.x, dy = py - start.y;
                if (!dragging && dx * dx + dy * dy < 16) return;
                dragging = true;
                var x = Math.max(0, Math.min(width, px)), y = Math.max(0, Math.min(height, py));
                var left = Math.min(start.x, x, width - 1), top = Math.min(start.y, y, height - 1);
                dragBox = Qt.rect(left, top, Math.max(1, Math.max(start.x, x) - left),
                                  Math.max(1, Math.max(start.y, y) - top));
            }

            onPressed: mouse => {
                if (mouse.button === Qt.RightButton) { win.canceled(); return; }
                start = Qt.point(mouse.x, mouse.y);
                dragging = false;
            }
            onPositionChanged: mouse => {
                if (pressedButtons & Qt.LeftButton) updateDrag(mouse.x, mouse.y);
            }
            onReleased: mouse => {
                if (mouse.button !== Qt.LeftButton || !win.shot) return;
                updateDrag(mouse.x, mouse.y);
                var box = dragging ? dragBox : win.windowAt(mouse.x, mouse.y);
                dragging = false;
                win.selected(box.width > 0 ? box : Qt.rect(0, 0, win.shot.w, win.shot.h));
            }
            onCanceled: dragging = false
            Connections {
                target: win
                function onVisibleChanged() { if (!win.visible) pointer.dragging = false; }
            }
        }
    }
}
