import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts

// How to export: behind a password, or in the open. Where to is asked next.
Popup {
    id: dialog

    property bool rightToLeft: false
    property string message: ""
    // An empty password means in the open.
    signal accepted(string password)

    function accept() {
        if (sealed.checked && first.text === "")
            message = qsTr("Enter a password")
        else if (sealed.checked && first.text !== second.text)
            message = qsTr("The passwords differ")
        else {
            const password = sealed.checked ? first.text : ""
            close()
            accepted(password)
        }
    }

    anchors.centerIn: Overlay.overlay
    modal: true
    focus: true
    padding: 24
    closePolicy: Popup.CloseOnEscape
    onAboutToShow: { sealed.checked = true; message = "" }
    onOpened: first.forceActiveFocus()
    // Not kept around in a dialog nobody sees.
    onClosed: { first.text = ""; second.text = "" }
    background: Rectangle {
        color: theme.background
        border.color: theme.colors.selection
        radius: theme.radius
    }

    ColumnLayout {
        spacing: 12
        LayoutMirroring.enabled: dialog.rightToLeft
        LayoutMirroring.childrenInherit: true

        Label { text: qsTr("Export"); font.pixelSize: 20 }
        Label {
            Layout.preferredWidth: 420
            wrapMode: Text.Wrap
            text: qsTr("Hosts, tunnels, their passwords and the keys of known servers go into one file.")
        }
        RadioButton {
            id: sealed
            objectName: "exportSealed"
            checked: true
            text: qsTr("Encrypted with a password")
            onClicked: first.forceActiveFocus()
        }
        RadioButton {
            id: plain
            objectName: "exportPlain"
            text: qsTr("In the open")
            onClicked: dialog.message = ""
        }
        TextField {
            id: first
            objectName: "exportPassword"
            Layout.fillWidth: true
            visible: sealed.checked
            echoMode: TextInput.Password
            placeholderText: qsTr("Password for the export")
            onTextEdited: dialog.message = ""
            onAccepted: second.forceActiveFocus()
        }
        TextField {
            id: second
            objectName: "exportPasswordAgain"
            Layout.fillWidth: true
            visible: sealed.checked
            echoMode: TextInput.Password
            placeholderText: qsTr("The same password again")
            onTextEdited: dialog.message = ""
            onAccepted: dialog.accept()
        }
        Label {
            Layout.preferredWidth: 420
            wrapMode: Text.Wrap
            color: sealed.checked ? Qt.alpha(theme.foreground, 0.62) : theme.colors.red || theme.accent
            text: sealed.checked ? qsTr("Without this password the file can't be opened, and nobody can recover it.")
                                 : qsTr("Whoever gets the file can read the passwords to your servers.")
        }
        Label {
            objectName: "exportMessage"
            Layout.preferredWidth: 420
            visible: dialog.message !== ""
            text: dialog.message
            wrapMode: Text.Wrap
            color: theme.colors.red || theme.accent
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
                objectName: "exportButton"
                text: qsTr("Export")
                enabled: !backend.busy
                onClicked: dialog.accept()
            }
        }
    }
}
