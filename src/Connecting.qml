import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts

// Fills the place of what isn't there yet, and says how far it is.
Rectangle {
    id: connecting

    required property string hostName
    // As SshTalk has it; empty before ssh has said anything.
    required property string phase
    property bool active: true
    readonly property int step: phase === "connect" ? 1 : phase === "verify" ? 2 : phase.startsWith("login") ? 3 : phase === "ready" ? 4 : 0

    color: theme.background
    visible: active && patience.over

    // A connection that is there already takes no time, and would only flash.
    Timer {
        id: patience
        property bool over: false
        interval: 150
        running: connecting.active
        onTriggered: over = true
    }

    ColumnLayout {
        anchors.centerIn: parent
        width: Math.min(parent.width - 48, 360)
        spacing: 16

        BusyIndicator {
            Layout.alignment: Qt.AlignHCenter
            Layout.preferredWidth: 56
            Layout.preferredHeight: 56
            running: connecting.visible
        }
        Label {
            Layout.fillWidth: true
            horizontalAlignment: Text.AlignHCenter
            text: connecting.hostName
            textFormat: Text.PlainText
            elide: Text.ElideRight
            font.pixelSize: 20
        }
        Label {
            objectName: "phase"
            Layout.fillWidth: true
            horizontalAlignment: Text.AlignHCenter
            wrapMode: Text.Wrap
            color: Qt.alpha(theme.foreground, 0.75)
            text: connecting.step === 0 ? qsTr("Looking the server up…")
                : connecting.step === 1 ? qsTr("Reaching the server…")
                : connecting.step === 2 ? qsTr("Checking that it is the right server…")
                : connecting.step === 4 ? qsTr("Opening…")
                : connecting.phase === "login:publickey" ? qsTr("Logging in with a key…")
                : connecting.phase === "login:password" || connecting.phase === "login:keyboard-interactive" ? qsTr("Logging in with a password…")
                : qsTr("Logging in…")
        }
        // One piece for each step: done, under way, to come.
        RowLayout {
            Layout.alignment: Qt.AlignHCenter
            spacing: 6
            Repeater {
                model: 4
                delegate: Rectangle {
                    id: piece
                    required property int index
                    readonly property bool now: index === connecting.step
                    Layout.preferredWidth: 44
                    Layout.preferredHeight: 4
                    radius: Math.min(2, theme.radius)
                    color: index <= connecting.step ? theme.accent : Qt.alpha(theme.foreground, 0.18)
                    SequentialAnimation on opacity {
                        running: piece.now && connecting.visible
                        loops: Animation.Infinite
                        alwaysRunToEnd: true
                        NumberAnimation { to: 0.35; duration: 600; easing.type: Easing.InOutSine }
                        NumberAnimation { to: 1; duration: 600; easing.type: Easing.InOutSine }
                    }
                }
            }
        }
    }
}
