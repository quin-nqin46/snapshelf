pragma ComponentBehavior: Bound
import QtQuick
import QtQuick.Controls
import Quickshell
import Quickshell.Io
import "fonts.js" as F
import "ui-format.js" as Format

// 普通的浮动窗口（xdg toplevel），和图库浮层分开；从图库打开时图库先关掉，免得浮层盖住它。
// 读写都经助手：settings-get / settings-set / library-move / sweep / pick-folder。
FloatingWindow {
    id: win

    required property var shell

    title: "系图设置"
    visible: false
    color: paletteTheme.gallerySurface
    implicitWidth: 560
    implicitHeight: 680
    minimumSize: Qt.size(480, 540)

    readonly property var paletteTheme: shell.theme

    property bool loaded: false
    property var info: ({})
    property string pathText: ""
    property string status: ""
    property string uiStatus: ""
    property bool savingUi: false
    property string cleanResult: ""
    property bool busy: false
    property string pendingDest: ""
    property bool askMove: false

    onStatusChanged: if (status !== "") statusAnnouncer.announce(status)
    onCleanResultChanged: if (cleanResult !== "") statusAnnouncer.announce(cleanResult)
    onUiStatusChanged: if (uiStatus !== "") statusAnnouncer.announce(uiStatus)

    A11yStatus {
        id: statusAnnouncer
    }

    function show() {
        status = "";
        uiStatus = "";
        cleanResult = "";
        askMove = false;
        reload();
        visible = true;
    }

    function reload() {
        if (getProc.running) return;
        getProc.running = true;
    }

    function setValue(key, value) {
        if (key === "ui") {
            if (savingUi || value === info.ui) return;
            savingUi = true;
            uiStatus = "";
        }
        setJob.createObject(win, { key: key, value: String(value) });
    }

    // 「应用」：路径没变不做事；图库里有图时先问要不要搬，同 ChangePath
    function changeLibrary(dest) {
        dest = dest.trim();
        if (dest === "" || busy) return;
        if (dest.startsWith("~/")) dest = shell.home + dest.slice(1);
        if (dest.charAt(0) !== "/") { status = "图库位置要写绝对路径"; return; }
        if (dest.replace(/\/+$/, "") === String(info.libraryPath || "").replace(/\/+$/, "")) return;
        pendingDest = dest;
        if ((info.count || 0) > 0) askMove = true;
        else runMove(false);
    }

    function runMove(move) {
        askMove = false;
        busy = true;
        status = move ? "正在搬图…" : "";
        moveProc.command = [shell.pythonBin, shell.helper, "library-move", pendingDest, move ? "1" : "0"];
        moveProc.running = true;
    }

    Process {
        id: getProc
        command: [win.shell.pythonBin, win.shell.helper, "settings-get"]
        stdout: StdioCollector {
            onStreamFinished: {
                try {
                    win.info = JSON.parse(text);
                    win.pathText = win.info.libraryPath;
                    win.loaded = true;
                } catch (e) {
                    win.shell.log("settings-get 读不懂：" + e);
                }
            }
        }
        stderr: StdioCollector { onStreamFinished: if (text.trim() !== "") win.shell.log(text.trim()) }
    }

    Component {
        id: setJob
        Process {
            id: setProc
            property string key
            property string value
            running: true
            command: [win.shell.pythonBin, win.shell.helper, "settings-set", key, value]
            stdout: StdioCollector {
                onStreamFinished: {
                    if (text.trim() !== "") {
                        win.shell.log("设置 " + setProc.key + " = " + text.trim());
                        if (setProc.key === "ui") {
                            win.uiStatus = win.shell.uiOverride !== ""
                                ? "已保存。取消 XITU_UI 并重启系图后生效。"
                                : "已保存。重启系图后生效。";
                        } else {
                            win.shell.libraryTick++;
                        }
                    }
                }
            }
            stderr: StdioCollector {
                onStreamFinished: {
                    if (text.trim() === "") return;
                    if (setProc.key === "ui") win.uiStatus = text.trim();
                    else win.status = text.trim();
                }
            }
            onExited: {
                if (key === "ui") win.savingUi = false;
                win.reload();
                setProc.destroy();
            }
        }
    }

    Process {
        id: moveProc
        stdout: StdioCollector {
            onStreamFinished: {
                win.busy = false;
                if (text.trim() === "") return;
                try {
                    var out = JSON.parse(text);
                    for (var i = 0; i < out.moved.length; i++)
                        win.shell.relocate(out.moved[i][0], out.moved[i][1], false);
                    win.shell.libraryTick++;
                    win.status = out.moved.length > 0 ? "已搬 " + out.moved.length + " 张到新位置" : "图库位置已更改";
                } catch (e) {
                    win.shell.log("library-move 读不懂：" + e);
                }
                win.reload();
            }
        }
        stderr: StdioCollector {
            onStreamFinished: {
                if (text.trim() === "") return;
                win.busy = false;
                win.status = text.trim();
                win.pathText = win.info.libraryPath || "";
            }
        }
    }

    Process {
        id: pickProc
        stdout: StdioCollector {
            onStreamFinished: {
                var p = text.trim();
                if (p !== "") { win.pathText = p; win.changeLibrary(p); }
            }
        }
        stderr: StdioCollector { onStreamFinished: if (text.trim() !== "") win.status = text.trim() }
    }

    Process {
        id: sweepNow
        stdout: StdioCollector {
            onStreamFinished: {
                win.busy = false;
                var n = parseInt(text.trim()) || 0;
                win.cleanResult = n === 0 ? "没有过期的图" : "已清理 " + n + " 张（进回收站）";
                if (n > 0) win.shell.libraryTick++;
                win.reload();
            }
        }
        stderr: StdioCollector { onStreamFinished: if (text.trim() !== "") { win.busy = false; win.cleanResult = text.trim(); } }
    }

    component Heading: Text {
        color: win.paletteTheme.galleryFg
        font.family: F.ui
        font.pixelSize: 16
        font.weight: Font.DemiBold
        Accessible.role: Accessible.Heading
    }

    component Note: Text {
        color: win.paletteTheme.galleryFgDim
        font.family: F.ui
        font.pixelSize: 12
        wrapMode: Text.Wrap
    }

    component Action: M3Button {
        theme: win.paletteTheme
    }

    component Section: Rectangle {
        id: section
        property string title
        default property alias fields: fieldsColumn.data

        implicitHeight: heading.implicitHeight + fieldsColumn.implicitHeight + 46
        radius: 16
        color: win.paletteTheme.galleryContainer
        border.width: 1
        border.color: win.paletteTheme.galleryOutline
        Accessible.role: Accessible.Grouping
        Accessible.name: section.title

        Heading {
            id: heading
            x: 16
            y: 16
            text: section.title
        }

        Column {
            id: fieldsColumn
            x: 16
            y: heading.y + heading.height + 14
            width: section.width - 32
            spacing: 10
        }
    }

    component OptionRow: Button {
        id: option
        property bool selected: false
        property bool swatch: false
        property color preview: win.paletteTheme.galleryPrimary

        implicitHeight: 40
        padding: 0
        hoverEnabled: true
        font.family: F.ui
        font.pixelSize: 13
        Accessible.role: Accessible.RadioButton
        Accessible.checkable: true
        Accessible.checked: option.selected
        Accessible.name: option.text

        background: Rectangle {
            radius: 10
            color: option.selected ? win.paletteTheme.gallerySelected : "transparent"
            border.width: option.visualFocus || option.selected || option.swatch ? 1 : 0
            border.color: option.selected || option.visualFocus
                ? win.paletteTheme.galleryPrimary : win.paletteTheme.galleryOutline
            Behavior on color { ColorAnimation { duration: win.paletteTheme.galleryMotion } }
            Behavior on border.color { ColorAnimation { duration: win.paletteTheme.galleryMotion } }

            Rectangle {
                anchors.fill: parent
                radius: parent.radius
                color: win.paletteTheme.galleryHover
                opacity: option.down ? 1 : option.hovered ? 0.8 : 0
                Behavior on opacity { NumberAnimation { duration: win.paletteTheme.galleryMotion } }
            }
        }

        contentItem: Item {
            Rectangle {
                id: indicator
                x: 12
                anchors.verticalCenter: parent.verticalCenter
                width: 18
                height: 18
                radius: 9
                color: option.swatch ? option.preview : "transparent"
                border.width: option.selected && !option.swatch ? 2 : 1
                border.color: option.selected && !option.swatch
                    ? win.paletteTheme.galleryPrimary : win.paletteTheme.galleryControlOutline
                Behavior on color { ColorAnimation { duration: win.paletteTheme.galleryMotion } }
                Behavior on border.color { ColorAnimation { duration: win.paletteTheme.galleryMotion } }

                Rectangle {
                    anchors.centerIn: parent
                    width: 8
                    height: 8
                    radius: 4
                    color: win.paletteTheme.galleryPrimary
                    opacity: option.selected && !option.swatch ? 1 : 0
                    Behavior on opacity { NumberAnimation { duration: win.paletteTheme.galleryMotion } }
                }
            }

            Text {
                anchors.left: indicator.right
                anchors.leftMargin: 10
                anchors.right: option.swatch ? tick.left : parent.right
                anchors.rightMargin: 8
                anchors.verticalCenter: parent.verticalCenter
                text: option.text
                elide: Text.ElideRight
                color: win.paletteTheme.galleryFg
                font.family: option.font.family
                font.pixelSize: option.font.pixelSize
                font.weight: option.selected ? Font.DemiBold : Font.Normal
            }

            Text {
                id: tick
                anchors.right: parent.right
                anchors.rightMargin: 12
                anchors.verticalCenter: parent.verticalCenter
                text: "✓"
                color: win.paletteTheme.galleryFg
                font.family: F.ui
                font.pixelSize: 15
                opacity: option.selected && option.swatch ? 1 : 0
                Accessible.ignored: true
                Behavior on opacity { NumberAnimation { duration: win.paletteTheme.galleryMotion } }
            }
        }

        HoverHandler { cursorShape: Qt.PointingHandCursor }
    }

    Rectangle {
        id: pageHeader
        width: parent.width
        height: 78
        color: win.paletteTheme.gallerySurface

        Column {
            width: Math.min(parent.width - 36, 720)
            x: Math.round((parent.width - width) / 2)
            anchors.verticalCenter: parent.verticalCenter
            spacing: 4
            Heading {
                text: "系图设置"
                font.pixelSize: 24
            }
            Note { text: "管理图库、收图规则和外观" }
        }

        Rectangle {
            anchors.left: parent.left
            anchors.right: parent.right
            anchors.bottom: parent.bottom
            height: 1
            color: win.paletteTheme.galleryOutline
        }
    }

    Flickable {
        id: settingsScroll
        anchors.top: pageHeader.bottom
        anchors.bottom: parent.bottom
        anchors.left: parent.left
        anchors.right: parent.right
        contentHeight: body.implicitHeight + 32
        clip: true
        boundsBehavior: Flickable.StopAtBounds
        ScrollBar.vertical: ScrollBar {
            policy: win.loaded && settingsScroll.contentHeight > settingsScroll.height
                ? ScrollBar.AlwaysOn : ScrollBar.AlwaysOff
            palette.mid: win.paletteTheme.galleryControlOutline
            palette.dark: win.paletteTheme.galleryFgDim
        }

        Column {
            id: body
            width: Math.min(settingsScroll.width - 36, 720)
            x: Math.round((settingsScroll.width - width) / 2)
            y: 16
            spacing: 14
            visible: win.loaded

            Section {
                width: body.width
                title: "图库存储"

                Row {
                    spacing: 8
                    width: parent.width

                    Rectangle {
                        width: parent.width - applyPath.width - browse.width - 16
                        height: 38
                        radius: 10
                        color: win.paletteTheme.galleryInputBg
                        border.color: pathInput.activeFocus ? win.paletteTheme.galleryPrimary
                            : win.paletteTheme.galleryControlOutline
                        border.width: pathInput.activeFocus ? 2 : 1
                        Behavior on border.color { ColorAnimation { duration: win.paletteTheme.galleryMotion } }

                        TextInput {
                            id: pathInput
                            anchors.fill: parent
                            anchors.leftMargin: 10
                            anchors.rightMargin: 10
                            verticalAlignment: TextInput.AlignVCenter
                            clip: true
                            text: win.pathText
                            onTextEdited: win.pathText = text
                            color: enabled ? win.paletteTheme.galleryInputFg : win.paletteTheme.galleryFgDisabled
                            selectionColor: win.paletteTheme.gallerySelectionBg
                            selectedTextColor: win.paletteTheme.gallerySelectionFg
                            selectByMouse: true
                            font.family: F.ui
                            font.pixelSize: 13
                            enabled: !win.busy
                            Accessible.name: "图库位置"
                            Accessible.description: "输入图库文件夹的绝对路径，按回车应用"
                            onAccepted: win.changeLibrary(text)
                        }
                    }

                    Action {
                        id: browse
                        text: "浏览"
                        enabled: !win.busy && !pickProc.running
                        onClicked: {
                            pickProc.command = [win.shell.pythonBin, win.shell.helper, "pick-folder",
                                win.info.libraryPath || win.shell.home];
                            pickProc.running = true;
                        }
                    }
                    Action {
                        id: applyPath
                        text: "应用"
                        variant: "filled"
                        enabled: !win.busy && win.pathText.trim() !== "" && win.pathText !== win.info.libraryPath
                        onClicked: win.changeLibrary(win.pathText)
                    }
                }

                Rectangle {
                    width: parent.width
                    height: askCol.implicitHeight + 24
                    radius: 12
                    color: win.paletteTheme.gallerySelected
                    visible: win.askMove

                    Column {
                        id: askCol
                        x: 12
                        y: 12
                        width: parent.width - 24
                        spacing: 8
                        Heading {
                            width: parent.width
                            text: "把现有 " + (win.info.count || 0) + " 张图搬到新位置吗？"
                            font.pixelSize: 13
                            wrapMode: Text.Wrap
                        }
                        Flow {
                            width: parent.width
                            spacing: 8
                            Action { text: "搬过去"; variant: "filled"; onClicked: win.runMove(true) }
                            Action { text: "不搬，只换位置"; variant: "outlined"; onClicked: win.runMove(false) }
                            Action {
                                text: "取消"
                                variant: "text"
                                onClicked: {
                                    win.askMove = false;
                                    win.pathText = win.info.libraryPath;
                                }
                            }
                        }
                    }
                }

                Note { text: win.status; visible: text !== ""; width: parent.width }

                Rectangle {
                    width: parent.width
                    height: 46
                    radius: 10
                    color: win.paletteTheme.galleryFrame

                    Note {
                        anchors.left: parent.left
                        anchors.leftMargin: 10
                        anchors.right: openFolder.left
                        anchors.rightMargin: 8
                        anchors.verticalCenter: parent.verticalCenter
                        text: "共 " + (win.info.count || 0) + " 张 · 占用 " + Format.formatSize(win.info.occupied)
                        wrapMode: Text.NoWrap
                        elide: Text.ElideRight
                    }

                    Action {
                        id: openFolder
                        anchors.right: parent.right
                        anchors.rightMargin: 4
                        anchors.verticalCenter: parent.verticalCenter
                        text: "打开文件夹"
                        variant: "text"
                        onClicked: win.shell.openLibrary()
                    }
                }
            }

            Section {
                width: body.width
                title: "自动清理与保留期"

                Flow {
                    width: parent.width
                    spacing: 8
                    Repeater {
                        model: win.info.retentionOptions || []
                        delegate: Action {
                            id: chip
                            required property var modelData
                            variant: "chip"
                            implicitHeight: 34
                            radio: true
                            selected: win.info.retentionDays === modelData.days
                            text: (selected ? "✓  " : "") + modelData.label
                            accessibleName: modelData.label
                            onClicked: if (!selected) win.setValue("RetentionDays", modelData.days)
                        }
                    }
                }
                Note { text: "过期图片会移到回收站。已收藏或仍在抽屉或绳子上的图片会保留。"; width: parent.width }
                Action {
                    text: sweepNow.running ? "清理中…" : "立即清理过期"
                    variant: "dangerOutline"
                    enabled: !win.busy && !sweepNow.running
                    onClicked: {
                        win.cleanResult = "";
                        win.busy = true;
                        sweepNow.command = [win.shell.pythonBin, win.shell.helper, "sweep"].concat(win.shell.livePaths());
                        sweepNow.running = true;
                    }
                }
                Note { text: win.cleanResult; visible: text !== ""; width: parent.width }
            }

            Section {
                width: body.width
                title: "收图规则与界面模式"

                Note { text: "自动挂上" }
                Column {
                    width: parent.width
                    spacing: 3
                    Repeater {
                        model: win.info.collectOptions || []
                        delegate: OptionRow {
                            required property var modelData
                            width: parent.width
                            text: modelData.label
                            selected: win.info.collect === modelData.value
                            onClicked: if (!selected) win.setValue("Collect", modelData.value)
                        }
                    }
                }
                Note { text: "拖进来的和用快捷键挂上的不受这项影响。"; width: parent.width }

                Switch {
                    width: parent.width
                    text: "自动收入复制的图片链接"
                    font.family: F.ui
                    font.pixelSize: 13
                    palette.windowText: win.paletteTheme.galleryFg
                    enabled: win.info.collect === "all"
                    opacity: enabled ? 1 : 0.45
                    checked: win.info.collectImageUrls === true
                    onClicked: win.setValue("CollectImageUrls", checked)
                }
                Note {
                    width: parent.width
                    text: "仅在『截图和复制的图片』下生效；识别图片后缀、常见图床参数与 data:image。"
                }

                Rectangle {
                    visible: win.shell.standalone
                    width: parent.width
                    height: 1
                    color: win.paletteTheme.galleryOutline
                }
                Note { text: "界面风格"; visible: win.shell.standalone }

                Rectangle {
                    id: segments
                    visible: win.shell.standalone
                    enabled: !win.savingUi
                    width: Math.min(parent.width, 244)
                    height: 42
                    radius: 21
                    color: win.paletteTheme.galleryFrame
                    border.width: 1
                    border.color: win.paletteTheme.galleryControlOutline

                    Row {
                        anchors.fill: parent
                        anchors.margins: 2
                        spacing: 2

                        Repeater {
                            model: [{ label: "抽屉", value: "drawer" }, { label: "绳子", value: "rope" }]
                            delegate: Action {
                                required property var modelData
                                width: (segments.width - 6) / 2
                                variant: "text"
                                radio: true
                                selected: win.info.ui === modelData.value
                                text: (selected ? "✓  " : "") + modelData.label
                                accessibleName: modelData.label
                                onClicked: win.setValue("ui", modelData.value)
                            }
                        }
                    }
                }
                Note {
                    visible: win.shell.standalone
                    text: win.uiStatus || (win.shell.uiOverride !== ""
                        ? "当前界面由 XITU_UI 覆盖。"
                        : "更改后重启系图即可切换界面。")
                    width: parent.width
                }
            }

            Section {
                width: body.width
                title: "外观与主题"

                Grid {
                    id: themeGrid
                    width: parent.width
                    columns: 2
                    spacing: 8

                    Repeater {
                        model: win.paletteTheme.themeOptions
                        delegate: OptionRow {
                            required property var modelData
                            width: Math.floor((themeGrid.width - themeGrid.spacing) / 2)
                            swatch: true
                            preview: win.paletteTheme.themePreview(modelData)
                            text: modelData.name
                            selected: win.paletteTheme.themeId === modelData.id
                            onClicked: if (!selected) win.paletteTheme.setTheme(modelData.id)
                        }
                    }
                }
            }
        }
    }
}
