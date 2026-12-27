import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts
import molo

// How busy the server in front is and how fast the connection to it goes, in a
// thin line under its terminal. The line keeps its place while the numbers are
// on their way, so the terminal doesn't change its size twice.
Item {
    id: bar

    // The one in front, once there is a connection to ask over.
    property string hostId
    // Says bytes the way the window does.
    required property var size

    readonly property var now: stats.values
    readonly property bool known: now.memoryTotal !== undefined
    readonly property var disks: now.disks || []
    // What fits: first the amounts go, then disks, then the bars.
    readonly property real room: width - rates.width
    readonly property bool roomy: room >= 780
    readonly property int most: room >= 1230 ? 3 : room >= 1010 ? 2 : room >= 300 ? 1 : 0

    // A server that can't say how busy it is still has a speed.
    visible: hostId !== ""
    implicitHeight: 26

    function of(used, total) { return qsTr("%1 of %2").arg(size(used)).arg(size(total)) }

    // The same in little room, in the unit of the bigger one: "4.4 / 7.7 GiB".
    function brief(used, total) {
        translator.language
        const units = ["KiB", "MiB", "GiB", "TiB", "PiB"]
        let unit = 0, step = 1024
        for (; total / step >= 1024 && unit < units.length - 1; ++unit)
            step *= 1024
        const digits = total / step < 10 ? 1 : 0
        const shown = bytes => (bytes / step).toLocaleString(Qt.locale(), "f", digits)
        return shown(used) + " / " + shown(total) + " " + units[unit]
    }

    ServerStats {
        id: stats
        program: backend.program
        host: bar.hostId
    }
    Traffic {
        id: traffic
        program: backend.program
        kind: "host"
        of: bar.hostId
    }

    Rectangle {
        anchors.left: parent.left
        anchors.right: parent.right
        height: 1
        color: Qt.alpha(theme.foreground, 0.25)
    }

    RowLayout {
        objectName: "stats"
        anchors.left: parent.left
        anchors.right: rates.left
        anchors.top: parent.top
        anchors.bottom: parent.bottom
        anchors.leftMargin: 12
        anchors.rightMargin: 16
        spacing: bar.roomy ? 16 : 12
        clip: true
        visible: bar.known && !stats.unsupported
        opacity: stats.stale ? 0.4 : 1

        Gauge {
            objectName: "cpu"
            name: qsTr("CPU")
            barred: bar.room >= 480
            share: bar.now.cpu === undefined ? -1 : bar.now.cpu
            more: [bar.now.model || "", qsTr("Cores: %1").arg(bar.now.cores || "–"), qsTr("Load: %1").arg(bar.now.load || "–")]
                  .filter(line => line !== "").join("\n")
        }
        Gauge {
            objectName: "memory"
            name: qsTr("Memory")
            barred: bar.room >= 480
            roomy: bar.roomy
            share: bar.known && bar.now.memoryTotal > 0 ? bar.now.memoryUsed / bar.now.memoryTotal : -1
            amount: share < 0 ? "" : bar.brief(bar.now.memoryUsed, bar.now.memoryTotal)
            more: share < 0 ? "" : bar.of(bar.now.memoryUsed, bar.now.memoryTotal)
        }
        Gauge {
            objectName: "swap"
            visible: bar.room >= 300
            name: qsTr("Swap")
            barred: bar.room >= 480
            roomy: bar.roomy
            share: bar.known && bar.now.swapTotal > 0 ? bar.now.swapUsed / bar.now.swapTotal : -1
            amount: share < 0 ? "" : bar.brief(bar.now.swapUsed, bar.now.swapTotal)
            more: share < 0 ? qsTr("The server has no swap") : bar.of(bar.now.swapUsed, bar.now.swapTotal)
        }
        Repeater {
            model: Math.min(bar.most, bar.disks.length)
            delegate: Gauge {
                required property int index
                readonly property var disk: bar.disks[index] || ({ place: "", used: 0, total: 0, share: -1 })
                objectName: "disk-" + index
                name: qsTr("Disk %1").arg(disk.place)
                barred: bar.room >= 480
                roomy: bar.roomy
                share: disk.share
                amount: bar.brief(disk.used, disk.total)
                more: disk.place + "\n" + bar.of(disk.used, disk.total)
            }
        }
        // The disks there is no room for.
        Label {
            visible: bar.disks.length > bar.most && bar.most > 0
            text: "+" + (bar.disks.length - bar.most)
            font.pixelSize: 11
            // One of them nearly full wants to be seen too.
            color: bar.disks.slice(bar.most).some(disk => disk.share >= 0.9) ? theme.colors.red || theme.accent : Qt.alpha(theme.foreground, 0.62)
            HoverHandler { id: rest }
            ToolTip.visible: rest.hovered
            ToolTip.delay: 400
            ToolTip.text: bar.disks.slice(bar.most).map(disk => disk.place + "  " + bar.of(disk.used, disk.total)).join("\n")
        }
        Label {
            Layout.fillWidth: true
            horizontalAlignment: Text.AlignRight
            // Only where there is room left for more than its beginning.
            opacity: width >= 90 ? 1 : 0
            text: (bar.now.cores ? bar.now.cores + " × " : "") + (bar.now.model || qsTr("CPU"))
            textFormat: Text.PlainText
            elide: Text.ElideRight
            font.pixelSize: 11
            color: Qt.alpha(theme.foreground, 0.62)
        }
    }

    RowLayout {
        id: rates
        objectName: "rates"
        anchors.right: parent.right
        anchors.rightMargin: 12
        anchors.top: parent.top
        anchors.bottom: parent.bottom
        spacing: 10

        HoverHandler { id: ratesHover }
        ToolTip.visible: ratesHover.hovered
        ToolTip.delay: 400
        ToolTip.text: traffic.unavailable ? qsTr("The way there leads through another server, so the traffic can't be measured.")
                                          : qsTr("Received and sent over the connection that this server's terminals and files share")

        Repeater {
            model: ["↓", "↑"]
            delegate: Label {
                required property int index
                required property string modelData
                objectName: index === 0 ? "down" : "up"
                // As wide as it gets, so its neighbours stay put, where there is room.
                Layout.preferredWidth: bar.width >= 480 ? Math.ceil(widest.advanceWidth) : implicitWidth
                horizontalAlignment: Text.AlignRight
                text: modelData + " " + (traffic.known ? qsTr("%1/s").arg(bar.size(index === 0 ? traffic.down : traffic.up)) : "–")
                font.pixelSize: 11
                color: Qt.alpha(theme.foreground, 0.62)
                TextMetrics { id: widest; font.pixelSize: 11; text: "↓ " + qsTr("%1/s").arg(bar.size(1023.9 * 1024 * 1024)) }
            }
        }
    }
}
