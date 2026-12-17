import QtQuick
import QtQuick.Controls
import "fonts.js" as F

Button {
    id: control

    required property var theme
    property string variant: "tonal"
    property bool selected: false
    property bool radio: false
    property bool toggleable: false
    checkable: false
    property real cornerRadius: height / 2
    property string accessibleName: ""

    Accessible.role: control.radio ? Accessible.RadioButton
        : (control.toggleable ? Accessible.CheckBox : Accessible.Button)
    Accessible.checkable: control.radio || control.toggleable
    Accessible.checked: (control.radio || control.toggleable) && control.selected
    Accessible.name: control.accessibleName !== "" ? control.accessibleName : control.text

    readonly property bool filled: variant === "filled" || variant === "danger"
    readonly property bool outlined: variant === "outlined" || variant === "dangerOutline" || variant === "chip"
    readonly property color baseColor: {
        if (!enabled)
            return filled || variant === "tonal" ? theme.galleryCountBg : "transparent";
        if (variant === "filled") return theme.galleryPrimary;
        if (variant === "danger") return theme.galleryDangerFill;
        if (selected || variant === "tonal") return theme.gallerySelected;
        return "transparent";
    }
    readonly property color ink: {
        if (!enabled) return theme.galleryFgDisabled;
        if (variant === "filled") return theme.galleryOnPrimary;
        if (variant === "danger") return theme.galleryOnDanger;
        if (variant === "dangerOutline") return theme.galleryDanger;
        return theme.galleryFg;
    }

    implicitHeight: 38
    implicitWidth: Math.max(implicitHeight, implicitContentWidth + leftPadding + rightPadding)
    padding: 0
    leftPadding: 12
    rightPadding: 12
    hoverEnabled: true
    font.family: F.ui
    font.pixelSize: 13
    font.weight: Font.DemiBold

    contentItem: Text {
        text: control.text
        color: control.ink
        font: control.font
        horizontalAlignment: Text.AlignHCenter
        verticalAlignment: Text.AlignVCenter
        elide: Text.ElideRight
    }

    background: Rectangle {
        radius: control.cornerRadius
        color: control.baseColor
        border.width: control.visualFocus ? 2 : control.outlined ? 1 : 0
        border.color: control.visualFocus || control.selected ? control.theme.galleryPrimary
            : control.variant === "dangerOutline" && control.enabled ? control.theme.galleryDanger
            : control.theme.galleryControlOutline
        Behavior on color { ColorAnimation { duration: control.theme.galleryMotion } }
        Behavior on border.color { ColorAnimation { duration: control.theme.galleryMotion } }
        Rectangle {
            anchors.fill: parent
            radius: parent.radius
            color: control.theme.stateLayer(control.ink, 0.16)
            opacity: !control.enabled ? 0 : control.down ? 1 : control.hovered ? 0.55 : 0
            Behavior on opacity { NumberAnimation { duration: control.theme.galleryMotion } }
        }
    }

    HoverHandler { cursorShape: control.enabled ? Qt.PointingHandCursor : Qt.ArrowCursor }
}
