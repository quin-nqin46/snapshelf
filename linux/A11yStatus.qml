import QtQuick

// 非聚焦屏幕阅读器状态播报器（WCAG 2.2 SC 4.1.3）。
// 零尺寸、不获取键盘焦点，仅在文本更新时向 AT-SPI2 通知状态变化。
Item {
    id: root

    property string text: ""
    property int role: Accessible.AlertMessage

    width: 0
    height: 0
    focus: false
    activeFocusOnTab: false

    Accessible.role: root.role
    Accessible.name: root.text
    Accessible.ignored: root.text === ""

    function announce(message) {
        var next = String(message || "");
        if (next === "") {
            text = "";
            return;
        }
        if (text === next) text = "";
        text = next;
    }
}
