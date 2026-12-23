import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts

// Opens an export, asking for its password if it has one, and says what is in
// it before anything is taken in.
Popup {
    id: dialog

    property bool rightToLeft: false
    property string path: ""
    property string message: ""
    // What the file has, once it is open.
    property var found: null

    function start(path) {
        dialog.path = path
        found = null
        message = ""
        backend.openExport(path, "")
    }
    function accept() {
        if (backend.busy)
            return
        message = ""
        if (found)
            backend.importOpened(found.known > 0 && replace.checked)
        else if (password.text !== "")
            backend.openExport(path, password.text)
    }

    Connections {
        target: backend
        function onExportLocked(wrong) {
            dialog.message = wrong ? qsTr("The password is wrong, or the file is damaged") : ""
            dialog.open()
            password.forceActiveFocus()
            password.selectAll()
        }
        function onExportOpened(found) {
            password.text = ""
            replace.checked = false
            dialog.found = found
            dialog.open()
            importButton.forceActiveFocus()
        }
        function onImported() { dialog.close() }
        function onFailed(message) { dialog.message = message }
    }

    anchors.centerIn: Overlay.overlay
    modal: true
    focus: true
    padding: 24
    closePolicy: Popup.CloseOnEscape
    onClosed: { password.text = ""; found = null; backend.forgetOpened() }
    background: Rectangle {
        color: theme.background
        border.color: theme.colors.selection
        radius: theme.radius
    }

    ColumnLayout {
        spacing: 16
        LayoutMirroring.enabled: dialog.rightToLeft
        LayoutMirroring.childrenInherit: true

        Label { text: qsTr("Import"); font.pixelSize: 20 }
        Label {
            Layout.preferredWidth: 420
            text: dialog.path.split("/").pop()
            textFormat: Text.PlainText
            elide: Text.ElideMiddle
            color: Qt.alpha(theme.foreground, 0.62)
        }
        TextField {
            id: password
            objectName: "importPassword"
            Layout.fillWidth: true
            visible: !dialog.found
            echoMode: TextInput.Password
            placeholderText: qsTr("Password of the export")
            onAccepted: dialog.accept()
        }
        Label {
            objectName: "importSummary"
            visible: dialog.found !== null
            text: dialog.found ? qsTr("Hosts: %1, tunnels: %2, passwords: %3").arg(dialog.found.hosts).arg(dialog.found.tunnels).arg(dialog.found.passwords) : ""
        }
        CheckBox {
            id: replace
            objectName: "importReplace"
            Layout.preferredWidth: 420
            visible: dialog.found !== null && dialog.found.known > 0
            text: qsTr("Replace those that are here already (%1)").arg(dialog.found ? dialog.found.known : 0)
        }
        Label {
            objectName: "importMessage"
            Layout.preferredWidth: 420
            visible: dialog.message !== ""
            text: dialog.message
            textFormat: Text.PlainText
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
                id: importButton
                objectName: "importButton"
                text: dialog.found ? qsTr("Import") : qsTr("Open")
                enabled: !backend.busy && (dialog.found !== null || password.text !== "")
                Keys.onReturnPressed: dialog.accept()
                onClicked: dialog.accept()
            }
        }
    }
}
