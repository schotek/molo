import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts
import QtQuick.Shapes

// One direction of a connection over the last minute.
ColumnLayout {
    id: graph

    required property string title
    // What Traffic has, and which of its numbers this is about.
    required property var samples
    required property string part
    // Now, in bytes a second; below 0 when it isn't known.
    required property real speed
    // Since the connection was made; below 0 when it isn't known.
    required property real total
    // Says bytes the way the window does.
    required property var size

    readonly property real span: 60000
    readonly property real most: Math.max(1024, ...samples.map(sample => sample[part])) * 1.1
    readonly property var points: {
        if (samples.length === 0)
            return []
        const end = samples[samples.length - 1].at
        return samples.map(sample => Qt.point(plot.width * (1 + (sample.at - end) / span), plot.height * (1 - sample[part] / most)))
    }

    spacing: 6

    RowLayout {
        Layout.fillWidth: true
        spacing: 12
        Label { text: graph.title; color: Qt.alpha(theme.foreground, 0.62) }
        Label {
            objectName: "speed"
            Layout.fillWidth: true
            text: graph.speed < 0 ? "–" : qsTr("%1/s").arg(graph.size(graph.speed))
            font.pixelSize: 20
            font.bold: true
        }
        Label {
            objectName: "total"
            visible: graph.total >= 0
            text: qsTr("%1 in all").arg(graph.size(graph.total))
            color: Qt.alpha(theme.foreground, 0.62)
        }
    }

    Rectangle {
        Layout.fillWidth: true
        Layout.fillHeight: true
        Layout.minimumHeight: 60
        color: Qt.alpha(theme.foreground, 0.05)
        radius: Math.min(4, theme.radius)
        clip: true
        // Time goes to the right in every language.
        LayoutMirroring.enabled: false
        LayoutMirroring.childrenInherit: true

        Repeater {
            model: 3
            delegate: Rectangle {
                required property int index
                y: Math.round(plot.height * (index + 1) / 4)
                width: plot.width
                height: 1
                color: Qt.alpha(theme.foreground, 0.1)
            }
        }
        Shape {
            id: plot
            anchors.fill: parent
            visible: graph.points.length > 1
            preferredRendererType: Shape.CurveRenderer
            ShapePath {
                strokeWidth: -1
                fillColor: Qt.alpha(theme.accent, 0.2)
                PathPolyline {
                    path: graph.points.length < 2 ? []
                        : [Qt.point(graph.points[0].x, plot.height), ...graph.points, Qt.point(plot.width, plot.height), Qt.point(graph.points[0].x, plot.height)]
                }
            }
            ShapePath {
                strokeWidth: 2
                strokeColor: theme.accent
                fillColor: "transparent"
                joinStyle: ShapePath.RoundJoin
                PathPolyline { path: graph.points.length < 2 ? [] : graph.points }
            }
        }
        Label {
            anchors.left: parent.left
            anchors.top: parent.top
            anchors.margins: 6
            text: qsTr("%1/s").arg(graph.size(graph.most))
            font.pixelSize: 11
            color: Qt.alpha(theme.foreground, 0.62)
        }
    }

    RowLayout {
        Layout.fillWidth: true
        LayoutMirroring.enabled: false
        Label { Layout.fillWidth: true; text: qsTr("60 seconds ago"); font.pixelSize: 11; color: Qt.alpha(theme.foreground, 0.62) }
        Label { text: qsTr("now"); font.pixelSize: 11; color: Qt.alpha(theme.foreground, 0.62) }
    }
}
