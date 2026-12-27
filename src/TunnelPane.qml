import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts
import molo

// What goes through a tunnel. The tunnel runs on its own: closing this leaves
// it as it is.
FocusScope {
    id: pane

    required property string tunnelId
    required property string tunnelName
    // As the list of tunnels has it; undefined once it is deleted.
    required property var tunnel
    required property var shell
    // Nothing is lost by closing it.
    readonly property bool running: false
    readonly property bool on: tunnel !== undefined && tunnel.on

    signal entered()

    onActiveFocusChanged: if (activeFocus) entered()
    function takeFocus() { forceActiveFocus() }

    TapHandler { onTapped: pane.takeFocus() }

    Traffic {
        id: traffic
        program: backend.program
        kind: "tunnel"
        of: pane.on ? pane.tunnelId : ""
    }

    ColumnLayout {
        anchors.fill: parent
        anchors.margins: 20
        spacing: 14
        LayoutMirroring.enabled: pane.shell.rightToLeft
        LayoutMirroring.childrenInherit: true

        RowLayout {
            Layout.fillWidth: true
            spacing: 16
            ColumnLayout {
                Layout.fillWidth: true
                spacing: 2
                Label {
                    Layout.fillWidth: true
                    text: pane.tunnelName
                    textFormat: Text.PlainText
                    elide: Text.ElideRight
                    font.pixelSize: 20
                }
                Label {
                    Layout.fillWidth: true
                    visible: pane.tunnel !== undefined
                    text: pane.tunnel ? pane.tunnel.from + " → " + pane.tunnel.to + "  ·  " + qsTr("via %1").arg(pane.tunnel.via) : ""
                    textFormat: Text.PlainText
                    elide: Text.ElideRight
                    color: pane.shell.muted
                }
            }
            ColumnLayout {
                visible: traffic.received >= 0
                spacing: 2
                Label { Layout.alignment: Qt.AlignRight; text: qsTr("Transferred in all"); font.pixelSize: 12; color: pane.shell.muted }
                Label {
                    objectName: "transferred"
                    Layout.alignment: Qt.AlignRight
                    text: pane.shell.size(traffic.received + traffic.sent)
                    font.pixelSize: 20
                }
            }
        }

        Label {
            objectName: "trafficNote"
            Layout.fillWidth: true
            visible: text !== ""
            text: !pane.on ? pane.tunnel && pane.tunnel.state === "failed" ? pane.tunnel.error || qsTr("The connection failed") : qsTr("The tunnel is off")
                : pane.tunnel.state === "retrying" ? qsTr("Lost, connecting again…")
                : pane.tunnel.state === "starting" ? qsTr("Connecting…")
                : traffic.unavailable ? qsTr("The way there leads through another server, so the traffic can't be measured.")
                : !traffic.known ? qsTr("Waiting for the numbers…") : ""
            textFormat: Text.PlainText
            wrapMode: Text.Wrap
            color: pane.tunnel && pane.tunnel.state === "failed" ? theme.colors.red || theme.accent : theme.foreground
        }

        TrafficGraph {
            objectName: "received"
            Layout.fillWidth: true
            Layout.fillHeight: true
            title: "↓ " + qsTr("Received")
            samples: traffic.samples
            part: "down"
            speed: traffic.known ? traffic.down : -1
            total: traffic.received
            size: pane.shell.size
        }
        TrafficGraph {
            objectName: "sent"
            Layout.fillWidth: true
            Layout.fillHeight: true
            title: "↑ " + qsTr("Sent")
            samples: traffic.samples
            part: "up"
            speed: traffic.known ? traffic.up : -1
            total: traffic.sent
            size: pane.shell.size
        }

        Label {
            Layout.fillWidth: true
            text: qsTr("With what SSH itself adds. The graphs start when this is opened, the totals when the tunnel connected.")
            wrapMode: Text.Wrap
            font.pixelSize: 11
            color: pane.shell.muted
        }
    }
}
