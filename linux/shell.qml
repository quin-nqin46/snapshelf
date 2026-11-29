//@ pragma UseQApplication
import QtQuick
import Quickshell
import Quickshell.Io

// 系图 Linux 版（Quickshell）独立运行的壳。启动：qs -p <本目录>
// 后台逻辑在 XituCore.qml；这里按界面设置给每块屏建一个抽屉或一根绳子。
ShellRoot {
    id: root

    XituCore {
        id: core
        followCaelestia: root.uiMode === "drawer"
        standalone: true
        onPopRequested: (path, screen) => root.withFocusedUi(screen, w => {
            if (!w) return;
            if (root.uiMode === "drawer") w.popNew(path);
            else w.peek();
        })
        onPeekRequested: root.withFocusedUi(null, w => { if (w) w.peek(); })
        onToggleRequested: root.withFocusedUi(null, w => { if (w) w.toggle(); })
        onQuitRequested: Qt.quit()
    }

    readonly property string uiMode: {
        var env = core.uiOverride;
        if (env !== "") return env;
        return options.ui === "rope" ? "rope" : "drawer";
    }
    property var options: ({})
    property bool uiChecked: false

    FileView {
        id: settingsFile
        path: (Quickshell.env("XDG_DATA_HOME") || core.home + "/.local/share") + "/Xitu/settings.json"
        blockLoading: true
        printErrors: false
    }

    function activeWindows() { return uiMode === "drawer" ? drawers.instances : ropes.instances; }

    function windowOn(list, s) {
        var name = s ? s.name : "";
        for (var i = 0; i < list.length; i++)
            if (list[i].monitorName === name) return list[i];
        return list.length > 0 ? list[0] : null;
    }

    function withFocusedUi(screen, callback) {
        if (screen) callback(windowOn(activeWindows(), screen));
        else core.desktop.withFocusedScreen(s => callback(windowOn(activeWindows(), s)));
    }

    // 有框选坐标时用起点所在的屏。Spectacle 只给图片，沿用开始截图时选中的屏。
    function flyCapture(shot, screen) {
        var list = activeWindows();
        if (shot.w > 0 && shot.h > 0) {
            for (var i = 0; i < list.length; i++) {
                var s = list[i].modelData;
                if (shot.x >= s.x && shot.x < s.x + s.width && shot.y >= s.y && shot.y < s.y + s.height)
                    return list[i].flyIn(shot);
            }
            return false;
        }
        var w = windowOn(list, screen || core.desktop.focusedScreen());
        return w ? w.flyIn(shot) : false;
    }

    Component.onCompleted: {
        try { options = JSON.parse(settingsFile.text()) || {}; } catch (e) { options = {}; }
        core.flyHandler = flyCapture;
        uiChecked = true;
        core.log("界面：" + uiMode);
    }

    // ---- 微风：7–16 秒一次 ----
    Timer {
        id: breeze
        interval: 7000 + Math.random() * 9000
        running: true
        onTriggered: {
            var list = ropes.instances;
            for (var i = 0; i < list.length; i++) list[i].gust();
            interval = 7000 + Math.random() * 9000;
            restart();
        }
    }

    Variants {
        id: ropes
        // 抽屉模式下不建绳子窗口，绳子模式行为和以前完全一样
        model: root.uiChecked && root.uiMode === "rope" ? Quickshell.screens : []
        RopeWindow {
            shell: core
        }
    }

    Variants {
        id: drawers
        model: root.uiChecked && root.uiMode === "drawer" ? Quickshell.screens : []
        DrawerWindow {
            shell: core
            variant: root.options.drawerStyle === "edge" ? "edge" : "card"
        }
    }
}
