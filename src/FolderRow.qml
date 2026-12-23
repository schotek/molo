import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Shapes

// A folder in the list of hosts or tunnels: how many are in it, and whether
// they show.
Rectangle {
    id: row

    property string name
    property int count: 0
    property bool closed: false
    // The arrows are on it.
    property bool marked: false
    // For what a closed one hides: the host in front, any connected or on, and
    // any that failed.
    property bool open: false
    property bool live: false
    property bool trouble: false
    property bool rightToLeft: false

    signal toggled()
    signal menuRequested()

    objectName: "folder-" + name
    implicitHeight: 36
    radius: Math.min(4, theme.radius)
    color: marked ? Qt.alpha(theme.accent, 0.22) : open || hover.hovered ? Qt.alpha(theme.accent, 0.1) : "transparent"
    Accessible.role: Accessible.Button
    Accessible.name: name

    HoverHandler { id: hover }
    TapHandler { onTapped: row.toggled() }
    TapHandler { acceptedButtons: Qt.RightButton; onTapped: row.menuRequested() }

    // Points down at the hosts, or aside when they are out of sight.
    Shape {
        id: arrow
        anchors.left: parent.left
        anchors.leftMargin: 10
        anchors.verticalCenter: parent.verticalCenter
        width: 10
        height: 10
        rotation: !row.closed ? 90 : row.rightToLeft ? 180 : 0
        preferredRendererType: Shape.CurveRenderer
        ShapePath {
            strokeColor: Qt.alpha(theme.foreground, 0.62)
            strokeWidth: 1.4
            fillColor: "transparent"
            PathSvg { path: "M3 1 L7 5 L3 9" }
        }
    }
    Label {
        id: title
        anchors.left: arrow.right
        anchors.leftMargin: 8
        anchors.verticalCenter: parent.verticalCenter
        width: Math.min(Math.ceil(implicitWidth), row.width - 28 - 8 - number.width - 12 - more.width - (dot.visible ? 20 : 4))
        text: row.name
        textFormat: Text.PlainText
        font.pixelSize: 13
        font.bold: true
        elide: Text.ElideRight
    }
    Label {
        id: number
        anchors.left: title.right
        anchors.leftMargin: 8
        anchors.verticalCenter: parent.verticalCenter
        text: { translator.language; return row.count.toLocaleString(Qt.locale(), "f", 0) }
        font.pixelSize: 12
        color: Qt.alpha(theme.foreground, 0.62)
    }
    ToolButton {
        id: more
        objectName: "folderMore-" + row.name
        anchors.right: dot.left
        anchors.verticalCenter: parent.verticalCenter
        width: 32
        height: 34
        text: "⋯"
        opacity: hover.hovered || row.marked ? 1 : 0
        focusPolicy: Qt.NoFocus
        Accessible.name: qsTr("Folder menu")
        onClicked: row.menuRequested()
    }
    Rectangle {
        id: dot
        anchors.right: parent.right
        anchors.rightMargin: visible ? 12 : 4
        anchors.verticalCenter: parent.verticalCenter
        visible: row.closed && (row.live || row.trouble)
        width: visible ? 8 : 0
        height: 8
        radius: 4
        color: row.trouble ? theme.colors.red || theme.accent : theme.accent
    }
}
