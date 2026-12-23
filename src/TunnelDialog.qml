import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts

// Adds a tunnel, or changes or deletes one.
Popup {
    id: dialog

    property var tunnel: ({ id: "", label: "", host: "", remote: false, bindAddress: "", bindPort: 0, targetAddress: "", targetPort: 0, unverified: false, browser: true })
    property string message: ""
    property bool rightToLeft: false
    readonly property string hostName: hostBox.currentText

    signal removeRequested(var tunnel)

    function edit(id) {
        tunnel = backend.tunnel(id)
        message = ""
        nameField.text = tunnel.label
        hostBox.currentIndex = backend.choices.findIndex(host => host.id === tunnel.host)
        directionBox.currentIndex = tunnel.remote ? 1 : 0
        bindAddress.text = tunnel.bindAddress
        bindPort.text = tunnel.bindPort || ""
        targetAddress.text = tunnel.targetAddress
        targetPort.text = tunnel.targetPort || ""
        browserBox.checked = tunnel.browser
        open()
    }
    function save() {
        message = ""
        backend.saveTunnel({ id: tunnel.id, label: nameField.text,
                             host: hostBox.currentIndex < 0 ? "" : backend.choices[hostBox.currentIndex].id,
                             remote: directionBox.currentIndex === 1, browser: browserBox.checked,
                             bindAddress: bindAddress.text, bindPort: bindPort.text,
                             targetAddress: targetAddress.text, targetPort: targetPort.text })
    }

    anchors.centerIn: Overlay.overlay
    modal: true
    focus: true
    padding: 24
    closePolicy: Popup.CloseOnEscape
    onOpened: nameField.forceActiveFocus()
    background: Rectangle {
        color: theme.background
        border.color: theme.colors.selection
        radius: theme.radius
    }

    Connections {
        target: backend
        function onFailed(message) { dialog.message = message }
        function onTunnelSaved() { dialog.close() }
    }

    component PortField: TextField {
        Layout.preferredWidth: 96
        placeholderText: qsTr("Port")
        validator: RegularExpressionValidator { regularExpression: /[0-9]{0,5}/ }
        onAccepted: dialog.save()
    }

    ColumnLayout {
        spacing: 14
        LayoutMirroring.enabled: dialog.rightToLeft
        LayoutMirroring.childrenInherit: true

        Label {
            text: dialog.tunnel.id === "" ? qsTr("New tunnel") : qsTr("Edit tunnel")
            font.pixelSize: 20
        }
        TextField {
            id: nameField
            objectName: "tunnelName"
            Layout.preferredWidth: 420
            placeholderText: qsTr("Name")
            onAccepted: dialog.save()
        }
        Label { text: qsTr("Through the host"); font.pixelSize: 12 }
        ComboBox {
            id: hostBox
            objectName: "tunnelHost"
            Layout.fillWidth: true
            Layout.topMargin: -8
            model: backend.choices.map(host => host.name)
            Material.roundedScale: theme.radius
        }
        ComboBox {
            id: directionBox
            objectName: "tunnelDirection"
            Layout.fillWidth: true
            model: [qsTr("Opens on this computer, leads to the server's side"), qsTr("Opens on the server, leads to this computer's side")]
            Material.roundedScale: theme.radius
        }
        Label {
            Layout.fillWidth: true
            Layout.maximumWidth: 420
            visible: dialog.tunnel.unverified
            text: qsTr("Nobody has confirmed which way this one goes. Saving it settles that.")
            wrapMode: Text.Wrap
            color: theme.colors.yellow || theme.accent
        }
        Label {
            text: directionBox.currentIndex === 1 ? qsTr("Opens on the server at") : qsTr("Opens on this computer at")
            font.pixelSize: 12
        }
        RowLayout {
            spacing: 12
            TextField {
                id: bindAddress
                objectName: "bindAddress"
                Layout.fillWidth: true
                placeholderText: qsTr("Address")
                onAccepted: dialog.save()
            }
            PortField { id: bindPort; objectName: "bindPort" }
        }
        Label {
            text: directionBox.currentIndex === 1 ? qsTr("Leads to, as seen from this computer") : qsTr("Leads to, as seen from the server")
            font.pixelSize: 12
        }
        RowLayout {
            spacing: 12
            TextField {
                id: targetAddress
                objectName: "targetAddress"
                Layout.fillWidth: true
                placeholderText: qsTr("Address")
                onAccepted: dialog.save()
            }
            PortField { id: targetPort; objectName: "targetPort" }
        }
        CheckBox {
            id: browserBox
            objectName: "tunnelBrowser"
            Layout.fillWidth: true
            // The other way, there is nothing on this computer to open.
            visible: directionBox.currentIndex !== 1
            text: qsTr("Open it in the browser once it is on")
        }
        Label {
            objectName: "tunnelMessage"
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
                objectName: "deleteTunnel"
                text: qsTr("Delete")
                flat: true
                visible: dialog.tunnel.id !== ""
                enabled: !backend.busy
                Material.roundedScale: theme.radius
                onClicked: dialog.removeRequested(dialog.tunnel)
            }
            Item { Layout.fillWidth: true }
            Button {
                text: qsTr("Cancel")
                flat: true
                Material.roundedScale: theme.radius
                onClicked: dialog.close()
            }
            AccentButton {
                objectName: "saveTunnel"
                text: qsTr("Save")
                enabled: !backend.busy
                onClicked: dialog.save()
            }
        }
    }
}
