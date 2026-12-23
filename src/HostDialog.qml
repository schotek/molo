import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts

// Adds a host, or changes or deletes one.
Popup {
    id: dialog

    // The host as it was when the dialog opened; its id is empty for a new one.
    property var host: ({ id: "", label: "", address: "", port: 22, username: "", hasPassword: false, sharedWith: 0, tunnels: 0, ai: false })
    property string message: ""
    property bool rightToLeft: false

    signal removeRequested(var host)

    function edit(id) {
        host = backend.host(id)
        message = ""
        nameField.text = host.label
        addressField.text = host.address
        portField.text = host.port
        userField.text = host.username
        passwordField.text = ""
        everywhere.checked = false
        aiBox.checked = host.ai
        open()
    }
    function save() {
        message = ""
        backend.saveHost({ id: host.id, label: nameField.text, address: addressField.text,
                           port: portField.text, username: userField.text, ai: aiBox.checked },
                         passwordField.text, everywhere.visible && everywhere.checked)
    }

    anchors.centerIn: Overlay.overlay
    modal: true
    focus: true
    padding: 24
    // A click beside it would throw away what is typed; Escape and Cancel say so.
    closePolicy: Popup.CloseOnEscape
    onOpened: nameField.forceActiveFocus()
    // The password isn't kept around in a closed dialog.
    onClosed: passwordField.text = ""
    background: Rectangle {
        color: theme.background
        border.color: theme.colors.selection
        radius: theme.radius
    }

    Connections {
        target: backend
        function onFailed(message) { dialog.message = message }
        function onHostSaved() { dialog.close() }
    }

    ColumnLayout {
        spacing: 16
        LayoutMirroring.enabled: dialog.rightToLeft
        LayoutMirroring.childrenInherit: true

        Label {
            text: dialog.host.id === "" ? qsTr("New host") : qsTr("Edit host")
            font.pixelSize: 20
        }
        TextField {
            id: nameField
            objectName: "nameField"
            Layout.preferredWidth: 420
            placeholderText: qsTr("Name")
            onAccepted: dialog.save()
        }
        RowLayout {
            Layout.fillWidth: true
            spacing: 12
            TextField {
                id: addressField
                objectName: "addressField"
                Layout.fillWidth: true
                placeholderText: qsTr("Address")
                onAccepted: dialog.save()
            }
            TextField {
                id: portField
                objectName: "portField"
                Layout.preferredWidth: 96
                placeholderText: qsTr("Port")
                validator: RegularExpressionValidator { regularExpression: /[0-9]{0,5}/ }
                onAccepted: dialog.save()
            }
        }
        TextField {
            id: userField
            objectName: "userField"
            Layout.fillWidth: true
            placeholderText: qsTr("User")
            onAccepted: dialog.save()
        }
        TextField {
            id: passwordField
            objectName: "passwordField"
            Layout.fillWidth: true
            echoMode: TextInput.Password
            placeholderText: dialog.host.hasPassword ? qsTr("New password (empty keeps the stored one)") : qsTr("Password")
            onAccepted: dialog.save()
        }
        CheckBox {
            id: everywhere
            objectName: "everywhere"
            Layout.fillWidth: true
            visible: dialog.host.sharedWith > 0 && passwordField.text !== ""
            text: qsTr("Change it for %Ln other hosts with the same login too", "", dialog.host.sharedWith)
        }
        CheckBox {
            id: aiBox
            objectName: "allowAi"
            Layout.fillWidth: true
            text: qsTr("Allow AI to use it (MCP)")
        }
        Label {
            objectName: "dialogMessage"
            Layout.fillWidth: true
            Layout.maximumWidth: 420
            visible: dialog.message !== ""
            text: dialog.message
            textFormat: Text.PlainText
            wrapMode: Text.Wrap
            color: theme.colors.red || theme.accent
        }
        RowLayout {
            Layout.fillWidth: true
            spacing: 8
            Button {
                objectName: "deleteHost"
                text: qsTr("Delete")
                flat: true
                visible: dialog.host.id !== ""
                enabled: !backend.busy
                Material.roundedScale: theme.radius
                onClicked: dialog.removeRequested(dialog.host)
            }
            Item { Layout.fillWidth: true }
            Button {
                text: qsTr("Cancel")
                flat: true
                Material.roundedScale: theme.radius
                onClicked: dialog.close()
            }
            AccentButton {
                objectName: "saveHost"
                text: qsTr("Save")
                enabled: !backend.busy
                onClicked: dialog.save()
            }
        }
    }
}
