import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts

// Asks for one name.
Popup {
    id: dialog

    property string title: ""
    property string button: ""
    property var action: null
    property bool rightToLeft: false

    function ask(title, name, button, action) {
        dialog.title = title
        dialog.button = button
        dialog.action = action
        field.text = name
        open()
    }
    function accept() {
        const run = action
        const name = field.text.trim()
        if (name === "")
            return
        close()
        run(name)
    }

    anchors.centerIn: Overlay.overlay
    modal: true
    focus: true
    padding: 24
    closePolicy: Popup.CloseOnEscape
    onOpened: {
        field.forceActiveFocus()
        // The part before the extension is what usually changes.
        const dot = field.text.lastIndexOf(".")
        field.select(0, dot > 0 ? dot : field.text.length)
    }
    background: Rectangle {
        color: theme.background
        border.color: theme.colors.selection
        radius: theme.radius
    }

    ColumnLayout {
        spacing: 16
        LayoutMirroring.enabled: dialog.rightToLeft
        LayoutMirroring.childrenInherit: true

        Label { text: dialog.title; font.pixelSize: 20 }
        TextField {
            id: field
            objectName: "newName"
            Layout.preferredWidth: 380
            placeholderText: qsTr("Name")
            onAccepted: dialog.accept()
        }
        RowLayout {
            Layout.alignment: Qt.AlignRight
            spacing: 8
            Button {
                text: qsTr("Cancel")
                flat: true
                Material.roundedScale: theme.radius
                onClicked: dialog.close()
            }
            AccentButton {
                text: dialog.button
                enabled: field.text.trim() !== ""
                onClicked: dialog.accept()
            }
        }
    }
}
