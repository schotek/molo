import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material

// The main action. Material picks a highlighted button's colors by its own
// rules, which left it without a background here, so both are drawn from the
// theme.
Button {
    id: button

    leftPadding: 20
    rightPadding: 20
    Keys.onReturnPressed: clicked()
    Keys.onEnterPressed: clicked()

    background: Rectangle {
        implicitHeight: 40
        radius: theme.radius
        color: button.down ? Qt.darker(theme.accent, 1.15) : button.hovered ? Qt.lighter(theme.accent, 1.08) : theme.accent
        border.width: button.activeFocus ? 2 : 0
        border.color: theme.foreground
    }
    contentItem: Label {
        text: button.text
        font: button.font
        color: theme.accentForeground
        horizontalAlignment: Text.AlignHCenter
        verticalAlignment: Text.AlignVCenter
    }
}
