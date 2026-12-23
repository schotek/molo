import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts

// A name, a bar and a number, in one line of small text.
RowLayout {
    id: gauge

    property string name
    // From 0 to 1; below 0 when there is nothing to show.
    property real share: -1
    // Beside the share, where there is room.
    property string amount
    property bool roomy: true
    property bool barred: true
    property string more

    spacing: 6

    HoverHandler { id: hover }
    ToolTip.visible: hover.hovered && more !== ""
    ToolTip.delay: 400
    ToolTip.text: more

    Label {
        Layout.maximumWidth: 120
        text: gauge.name
        textFormat: Text.PlainText
        elide: Text.ElideMiddle
        font.pixelSize: 11
        color: Qt.alpha(theme.foreground, 0.62)
    }
    Rectangle {
        visible: gauge.barred
        Layout.preferredWidth: 44
        Layout.preferredHeight: 6
        radius: Math.min(3, theme.radius)
        color: Qt.alpha(theme.foreground, 0.16)
        Rectangle {
            objectName: "level"
            anchors.left: parent.left
            width: parent.width * Math.max(0, Math.min(1, gauge.share))
            height: parent.height
            radius: parent.radius
            // Nearly full wants to be seen.
            color: gauge.share >= 0.9 ? theme.colors.red || theme.accent : theme.accent
            Behavior on width { NumberAnimation { duration: 200; easing.type: Easing.OutCubic } }
        }
    }
    Label {
        objectName: "share"
        // As wide as it gets, so its neighbours stay put.
        Layout.preferredWidth: widest.advanceWidth
        text: gauge.share < 0 ? "–" : shown(gauge.share)
        font.pixelSize: 11
        function shown(share) {
            translator.language
            return qsTr("%1%").arg(Math.round(share * 100).toLocaleString(Qt.locale(), "f", 0))
        }
        TextMetrics { id: widest; font.pixelSize: 11; font.family: gauge.children[0].font.family; text: qsTr("%1%").arg(100) }
    }
    Label {
        visible: gauge.roomy && gauge.amount !== ""
        text: gauge.amount
        font.pixelSize: 11
        color: Qt.alpha(theme.foreground, 0.62)
    }
}
