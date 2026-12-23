import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts

// What holds for the whole of Molo. Everything counts at once, so there is
// nothing to save.
Popup {
    id: dialog

    property bool rightToLeft: false

    anchors.centerIn: Overlay.overlay
    modal: true
    focus: true
    padding: 24
    onOpened: available.forceActiveFocus()
    background: Rectangle {
        color: theme.background
        border.color: Qt.alpha(theme.foreground, 0.3)
        radius: theme.radius
    }

    ColumnLayout {
        spacing: 12
        LayoutMirroring.enabled: dialog.rightToLeft
        LayoutMirroring.childrenInherit: true

        Label { text: qsTr("Settings"); font.pixelSize: 20 }
        CheckBox {
            id: available
            objectName: "showAvailability"
            text: qsTr("Show which hosts are available")
            checked: preferences.showAvailability
            onToggled: preferences.showAvailability = checked
        }
        Label {
            Layout.preferredWidth: 420
            wrapMode: Text.Wrap
            color: Qt.alpha(theme.foreground, 0.62)
            text: qsTr("Once a minute, while the window is in use, Molo opens a connection to every host's SSH port and closes it again. It doesn't log in, but servers may note it in their logs.")
        }
        AccentButton {
            objectName: "closeSettings"
            Layout.alignment: Qt.AlignRight
            text: qsTr("Close")
            onClicked: dialog.close()
        }
    }
}
