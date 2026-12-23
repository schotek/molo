import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts

// Shows what AI wants to do, and asks.
ApplicationWindow {
    id: win

    readonly property var question: approval.question
    readonly property bool rightToLeft: Qt.application.layoutDirection === Qt.RightToLeft
    readonly property color muted: Qt.alpha(theme.foreground, 0.62)
    // It comes up on its own, maybe under somebody's typing.
    property bool ready: false
    readonly property var titles: ({
        command: qsTr("Run a command on the server?"),
        write: question.replace ? qsTr("Write a file on the server, over the one that may be there?") : qsTr("Write a new file on the server?"),
        download: question.replace ? qsTr("Download to this computer, over what may be there?") : qsTr("Download to this computer?"),
        upload: question.replace ? qsTr("Upload to the server, over what may be there?") : qsTr("Upload to the server?"),
        startTunnel: qsTr("Switch the tunnel on?"),
        stopTunnel: qsTr("Switch the tunnel off?")
    })
    readonly property bool hasText: question.action === "command" || question.action === "write"

    // The same least and greatest size has Hyprland float it.
    width: 640
    // With room for long paths, which are never cut short.
    height: (hasText ? 460 : 300) + 20 * (rowsOf(question.from) + rowsOf(question.to))
    function rowsOf(path) { return Math.floor((path || "").length / 50) }
    minimumWidth: width
    maximumWidth: width
    minimumHeight: height
    maximumHeight: height
    visible: true
    title: qsTr("AI asks – Molo")
    color: theme.background

    Material.theme: theme.light ? Material.Light : Material.Dark
    Material.accent: theme.accent
    Material.background: theme.background
    Material.foreground: theme.foreground

    onClosing: approval.answer(false)
    Timer { interval: 800; running: true; onTriggered: win.ready = true }
    Shortcut { sequence: "Escape"; onActivated: approval.answer(false) }
    Shortcut { sequences: ["Ctrl+Return", "Ctrl+Enter"]; enabled: win.ready; onActivated: approval.answer(true) }

    component Line: RowLayout {
        id: line
        property string name: ""
        property string value: ""
        visible: value !== ""
        spacing: 12
        Layout.fillWidth: true
        Label { Layout.preferredWidth: 90; Layout.alignment: Qt.AlignTop; text: line.name; color: win.muted }
        Label {
            Layout.fillWidth: true
            text: line.value
            textFormat: Text.PlainText
            wrapMode: Text.WrapAnywhere
        }
    }

    ColumnLayout {
        anchors.fill: parent
        anchors.margins: 24
        spacing: 12
        LayoutMirroring.enabled: win.rightToLeft
        LayoutMirroring.childrenInherit: true

        Label {
            Layout.fillWidth: true
            text: win.titles[win.question.action] || ""
            wrapMode: Text.Wrap
            font.pixelSize: 20
        }
        Line { name: qsTr("Host"); value: win.question.host + " (" + win.question.address + ")" }
        // What the client says of itself.
        Line { name: qsTr("Asked by"); value: win.question.client || "" }
        Line { name: qsTr("Tunnel"); value: win.hasText ? "" : win.question.text || "" }
        Line { name: qsTr("From"); value: win.question.from || "" }
        Line { name: qsTr("To"); value: win.question.to || "" }

        Rectangle {
            Layout.fillWidth: true
            Layout.fillHeight: true
            visible: win.hasText
            color: "transparent"
            border.color: Qt.alpha(win.muted, 0.4)
            radius: theme.radius

            ScrollView {
                anchors.fill: parent
                anchors.margins: 1
                // Shows when there is more than fits.
                ScrollBar.vertical.policy: content.contentHeight + content.topPadding + content.bottomPadding > height ? ScrollBar.AlwaysOn : ScrollBar.AlwaysOff

                TextArea {
                    id: content
                    objectName: "text"
                    readOnly: true
                    // A command reads from left to right in every language.
                    LayoutMirroring.enabled: false
                    horizontalAlignment: Text.AlignLeft
                    text: win.hasText ? win.question.text : ""
                    textFormat: Text.PlainText
                    wrapMode: TextArea.WrapAnywhere
                    font.family: "monospace"
                    background: null
                }
            }
        }
        Label {
            visible: win.hasText
            color: win.muted
            text: qsTr("Lines: %1").arg((win.question.text || "").split("\n").length)
        }
        Item { Layout.fillHeight: true; visible: !win.hasText }

        RowLayout {
            Layout.fillWidth: true
            spacing: 8
            Label {
                Layout.fillWidth: true
                text: qsTr("Esc denies, Ctrl+Enter allows")
                color: win.muted
                font.pixelSize: 12
                elide: Text.ElideRight
            }
            Button {
                objectName: "deny"
                text: qsTr("Deny")
                flat: true
                focusPolicy: Qt.NoFocus
                Material.roundedScale: theme.radius
                onClicked: approval.answer(false)
            }
            AccentButton {
                objectName: "allow"
                text: qsTr("Allow")
                enabled: win.ready
                focusPolicy: Qt.NoFocus
                onClicked: approval.answer(true)
            }
        }
    }
}
