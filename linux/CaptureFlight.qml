import QtQuick
import Quickshell
import Quickshell.Wayland
import "layout.js" as L

// 抽屉与绳子共用的截图飞行窗口。整屏覆盖但不接收鼠标。
PanelWindow {
    id: flight
    required property var shell
    property bool framed: true
    property bool alignRight: false
    signal landed(string file)

    property string path: ""        // 还没挂上的那张；落地后清空
    property string imagePath: ""   // 飞行和淡出时显示的图
    property real fromX: 0
    property real fromY: 0
    property real fromW: 1
    property real fromH: 1
    property real toX: 0
    property real toY: 0
    property real toW: 1
    property real toH: 1
    property real tilt: 0
    property real t: 0

    function settle() {
        flyAnim.stop();
        land();
    }

    function start(shot, target, angle) {
        fadeAnim.stop();
        var size = startSize(shot);
        fromW = size.width;
        fromH = size.height;
        fromX = shot.w > 0 ? shot.x - screen.x : (screen.width - fromW) / 2;
        fromY = shot.h > 0 ? shot.y - screen.y : (screen.height - fromH) / 2;
        toX = target.x;
        toY = target.y;
        toW = target.width;
        toH = target.height;
        tilt = angle;
        path = shot.path;
        t = 0;
        imagePath = path;
        flyLayer.opacity = 1;
        visible = true;
        flyAnim.restart();
    }

    function startSize(shot) {
        if (shot.w > 0 && shot.h > 0) return Qt.size(shot.w, shot.h);
        var aspect = (shot.imageWidth > 0 && shot.imageHeight > 0) ? shot.imageWidth / shot.imageHeight : 16 / 9;
        var w = Math.min(screen.width * 0.4, screen.height * 0.8 * aspect);
        return Qt.size(w, w / aspect);
    }

    function land() {
        if (path === "") return;
        var p = path;
        path = "";
        landed(p);
        fadeAnim.restart();
    }
    function ease(x) { return x < 0.5 ? 4 * x * x * x : 1 - Math.pow(-2 * x + 2, 3) / 2; }
    function smooth(x, a, b) { var u = Math.max(0, Math.min(1, (x - a) / (b - a))); return u * u * (3 - 2 * u); }
    function lerp(a, b, k) { return a + (b - a) * k; }

    readonly property real k: ease(t)
    readonly property real chrome: framed ? smooth(k, 0.35, 1) : 0
    readonly property real landingX: alignRight ? width + toX : toX

    visible: false
    color: "transparent"
    anchors.top: true
    anchors.left: true
    anchors.right: true
    anchors.bottom: true
    exclusionMode: ExclusionMode.Ignore
    focusable: false
    mask: Region {}
    WlrLayershell.layer: WlrLayer.Overlay
    // KWin 按 layer-shell 命名空间判定窗口类型，不认识的名字一律当普通窗口，
    // 会被「缩放」特效做打开 / 关闭动画，整屏飞行层会先缩后放、看着像抽了一下。
    // 「dock」是 KWin 认识的类型，不参与这类动画；其他桌面保留原名，便于写图层规则。
    WlrLayershell.namespace: shell.desktop.isKWin ? "dock" : "xitu-flight"
    WlrLayershell.keyboardFocus: WlrKeyboardFocus.None

    NumberAnimation {
        id: flyAnim
        target: flight
        property: "t"
        from: 0
        to: 1
        duration: L.FlightSeconds * 1000
        onFinished: flight.land()
    }
    NumberAnimation {
        id: fadeAnim
        target: flyLayer
        property: "opacity"
        from: 1
        to: 0
        duration: 160
        onFinished: { flight.visible = false; flight.imagePath = ""; }
    }

    Item {
        id: flyLayer
        anchors.fill: parent

        Rectangle {
            clip: true
            readonly property real w: flight.lerp(flight.fromW, flight.toW, flight.k)
            readonly property real h: flight.lerp(flight.fromH, flight.toH, flight.k)
            x: flight.lerp(flight.fromX + flight.fromW / 2, flight.landingX + flight.toW / 2, flight.k) - w / 2
            y: flight.lerp(flight.fromY, flight.toY, flight.k) - Math.sin(Math.PI * flight.k) * L.FlightArc
            width: Math.max(1, w)
            height: Math.max(1, h)
            radius: flight.shell.theme.frameRadius * flight.chrome
            color: Qt.rgba(flight.shell.theme.framePaper.r, flight.shell.theme.framePaper.g, flight.shell.theme.framePaper.b, flight.chrome)
            transformOrigin: Item.Top
            rotation: flight.tilt * flight.k

            Image {
                x: flight.shell.theme.padLeft * flight.chrome
                y: flight.shell.theme.padTop * flight.chrome
                width: parent.width - (flight.shell.theme.padLeft + flight.shell.theme.padRight) * flight.chrome
                height: parent.height - (flight.shell.theme.padTop + flight.shell.theme.padBottom) * flight.chrome
                source: flight.imagePath !== "" ? "file://" + flight.imagePath : ""
                sourceSize.width: 960
                asynchronous: false
                fillMode: flight.framed ? Image.Stretch : Image.PreserveAspectCrop
                smooth: true
            }
        }
    }
}
