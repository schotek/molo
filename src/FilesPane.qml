import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts
import molo

// A two-panel file manager: this computer on the left, the host on the right,
// and under them what is on its way between the two.
FocusScope {
    id: pane

    required property string hostId
    required property string hostName
    // The window: asks questions and names.
    required property var shell
    readonly property bool running: remote.transferring
    property bool onRemote: false
    readonly property var side: onRemote ? there : here
    readonly property bool canCopy: here.ready && there.ready && side.picked.length > 0

    signal entered()
    signal terminalRequested()

    onActiveFocusChanged: if (activeFocus) entered()

    function takeFocus() { side.takeFocus() }
    function refresh() { here.refresh(); there.refresh() }
    function switchSide() { (onRemote ? here : there).takeFocus() }

    // Goes ahead when nothing is in the way, and asks otherwise.
    function replacing(taken, action) {
        if (taken.length === 0)
            action(false)
        else
            shell.ask(taken.length === 1 ? qsTr("%1 exists there already. Replace it?").arg(taken[0])
                                         : qsTr("%Ln of them exist there already. Replace them?", "", taken.length),
                      qsTr("Replace"), () => action(true))
    }
    function send(files) {
        if (there.ready && files.length > 0)
            replacing(remote.taken(remote.namesOf(files)), replace => remote.upload(files, replace))
    }
    // From the side with the keyboard to the folder open on the other.
    function copy() {
        if (!canCopy)
            return
        const names = side.picked
        const from = side
        if (onRemote) {
            const folder = local.path
            replacing(local.taken(names), replace => { from.marked = {}; remote.download(names, folder, replace) })
        } else {
            const files = local.urls(names)
            replacing(remote.taken(names), replace => { from.marked = {}; remote.upload(files, replace) })
        }
    }

    LocalFolder {
        id: local
        Component.onCompleted: start()
    }
    FileBrowser {
        id: remote
        program: backend.program
        host: pane.hostId
        Component.onCompleted: start()
        onDownloaded: folder => local.touched(folder)
    }

    ColumnLayout {
        anchors.fill: parent
        anchors.margins: 12
        spacing: 8

        RowLayout {
            Layout.fillWidth: true
            Layout.fillHeight: true
            spacing: 12
            // This computer stays on the left in every language.
            LayoutMirroring.enabled: false

            FilePanel {
                id: here
                objectName: "here"
                Layout.fillWidth: true
                Layout.fillHeight: true
                // Equal halves, whatever is in them.
                Layout.preferredWidth: 1
                focus: true
                folder: local
                title: qsTr("This computer")
                shell: pane.shell
                active: !pane.onRemote
                removeButton: qsTr("Move to the trash")
                removeQuestion: names => names.length > 1 ? qsTr("Move %Ln items to the trash?", "", names.length)
                                                          : qsTr("Move %1 to the trash?").arg(names[0])
                onActiveFocusChanged: if (activeFocus) pane.onRemote = false
                onCopyRequested: pane.copy()
                onSwitchRequested: pane.switchSide()
            }
            FilePanel {
                id: there
                objectName: "there"
                Layout.fillWidth: true
                Layout.fillHeight: true
                Layout.preferredWidth: 1
                folder: remote
                title: pane.hostName
                shell: pane.shell
                active: pane.onRemote
                removeQuestion: (names, entry) =>
                    names.length > 1 ? qsTr("Delete %Ln items from %1, folders with everything in them? This can't be undone.", "", names.length).arg(pane.hostName)
                    : entry.folder && !entry.link ? qsTr("Delete the folder %1 and everything in it from %2? This can't be undone.").arg(names[0]).arg(pane.hostName)
                    : qsTr("Delete %1 from %2? This can't be undone.").arg(names[0]).arg(pane.hostName)
                onActiveFocusChanged: if (activeFocus) pane.onRemote = true
                onCopyRequested: pane.copy()
                onSwitchRequested: pane.switchSide()
                onTerminalRequested: pane.terminalRequested()

                // Files from another program.
                DropArea {
                    anchors.fill: parent
                    enabled: there.ready
                    onDropped: drop => {
                        if (!drop.hasUrls)
                            return
                        drop.accept(Qt.CopyAction)
                        pane.send(drop.urls)
                    }
                    Rectangle {
                        anchors.fill: parent
                        visible: parent.containsDrag
                        color: Qt.alpha(theme.accent, 0.12)
                        border.color: theme.accent
                    }
                }
            }
        }

        ListView {
            id: transfers
            objectName: "transfers"
            Layout.fillWidth: true
            // As much as they need, but the panels keep the better part.
            Layout.preferredHeight: Math.min(contentHeight, pane.height * 0.38)
            visible: count > 0
            clip: true
            model: remote.transfers
            ScrollBar.vertical: ScrollBar {}

            // Keeps the running one in sight, also as it grows by a line.
            function follow() {
                if (remote.runningRow >= 0)
                    positionViewAtIndex(remote.runningRow, ListView.Contain)
            }
            onContentHeightChanged: Qt.callLater(follow)
            Connections {
                target: remote
                function onRunningRowChanged() { Qt.callLater(transfers.follow) }
            }

            delegate: Item {
                id: transfer
                required property var entry
                readonly property bool runs: entry.state === "running"
                readonly property bool over: !runs && entry.state !== "waiting"
                readonly property bool broken: entry.state === "failed"
                // Goes away by itself, so there is nothing to close.
                readonly property bool leaves: entry.state === "done" && entry.error === ""
                readonly property color tint: broken ? theme.colors.red || theme.accent : theme.accent
                readonly property real share: entry.state === "done" ? 1 : entry.total > 0 ? Math.min(1, entry.done / entry.total) : 0
                // What there is to say about it now.
                readonly property var facts: {
                    const says = []
                    if (entry.state === "waiting")
                        return says
                    says.push(entry.state === "done" ? shellOf.size(entry.done)
                                                     : qsTr("%1 of %2").arg(shellOf.size(entry.done)).arg(shellOf.size(entry.total)))
                    if (runs) {
                        says.push(qsTr("%1/s").arg(shellOf.size(entry.speed)))
                        if (entry.left >= 0)
                            says.push(qsTr("%1 left").arg(shellOf.duration(entry.left)))
                        says.push(qsTr("running %1").arg(shellOf.duration(entry.elapsed / 1000)))
                    } else {
                        says.push(entry.elapsed < 1000 ? qsTr("under a second") : qsTr("took %1").arg(shellOf.duration(entry.elapsed / 1000)))
                        if (entry.elapsed >= 1000 && entry.done > 0)
                            says.push(qsTr("%1/s on average").arg(shellOf.size(entry.speed)))
                    }
                    if (entry.filesTotal > 1)
                        says.push(qsTr("%1 of %2 files").arg(entry.files).arg(entry.filesTotal))
                    return says
                }
                readonly property var shellOf: pane.shell

                objectName: "transfer-" + entry.id
                width: ListView.view.width
                height: transferColumn.implicitHeight + 16

                ColumnLayout {
                    id: transferColumn
                    anchors.left: parent.left
                    anchors.right: transfer.leaves ? parent.right : dismiss.left
                    anchors.leftMargin: 12
                    anchors.rightMargin: transfer.leaves ? 12 : 8
                    anchors.verticalCenter: parent.verticalCenter
                    spacing: 4
                    RowLayout {
                        Layout.fillWidth: true
                        spacing: 12
                        Label {
                            Layout.fillWidth: true
                            text: (transfer.entry.up ? "↑ " : "↓ ") + transfer.entry.name
                            textFormat: Text.PlainText
                            elide: Text.ElideMiddle
                            font.bold: transfer.runs
                        }
                        Label {
                            text: transfer.runs ? Math.floor(transfer.share * 100) + " %"
                                : transfer.entry.state === "waiting" ? qsTr("Waiting")
                                : transfer.entry.state === "stopped" ? qsTr("Stopped")
                                : transfer.broken ? qsTr("Failed") : qsTr("Done")
                            font.pixelSize: transfer.runs ? 22 : 14
                            font.bold: transfer.runs
                            color: transfer.broken ? transfer.tint : transfer.runs ? theme.foreground : pane.shell.muted
                        }
                    }
                    Rectangle {
                        Layout.fillWidth: true
                        Layout.preferredHeight: transfer.runs ? 8 : 3
                        color: Qt.alpha(theme.foreground, 0.15)
                        Rectangle {
                            anchors.left: parent.left
                            width: parent.width * transfer.share
                            height: parent.height
                            color: transfer.tint
                        }
                    }
                    Label {
                        objectName: "transferFacts"
                        Layout.fillWidth: true
                        visible: text !== ""
                        text: transfer.facts.join("  ·  ")
                        textFormat: Text.PlainText
                        wrapMode: Text.Wrap
                        color: transfer.runs ? theme.foreground : pane.shell.muted
                        font.pixelSize: transfer.runs ? 14 : 12
                    }
                    // Which file of a folder is on its way.
                    Label {
                        Layout.fillWidth: true
                        visible: transfer.runs && transfer.entry.current !== ""
                        text: transfer.entry.current
                        textFormat: Text.PlainText
                        elide: Text.ElideMiddle
                        color: pane.shell.muted
                        font.pixelSize: 12
                    }
                    Label {
                        Layout.fillWidth: true
                        visible: transfer.over && transfer.entry.state !== "stopped" && transfer.entry.error !== ""
                        text: transfer.entry.error
                        textFormat: Text.PlainText
                        wrapMode: Text.Wrap
                        color: transfer.broken ? transfer.tint : pane.shell.muted
                        font.pixelSize: 12
                    }
                }
                ToolButton {
                    id: dismiss
                    objectName: "dismiss"
                    visible: !transfer.leaves
                    anchors.right: parent.right
                    anchors.verticalCenter: parent.verticalCenter
                    width: 36
                    height: 36
                    text: "×"
                    font.pixelSize: 18
                    focusPolicy: Qt.NoFocus
                    Accessible.name: transfer.over ? qsTr("Close") : qsTr("Stop")
                    ToolTip.visible: hovered
                    ToolTip.delay: 600
                    ToolTip.text: transfer.over ? qsTr("Close") : qsTr("Stop")
                    onClicked: remote.dismiss(transfer.entry.id)
                }
            }
        }

        Flow {
            Layout.fillWidth: true
            spacing: 4
            Repeater {
                model: [
                    { name: "rename", key: "F2", text: qsTr("Rename"), can: pane.side.ready && pane.side.current !== null && pane.side.current.usable, run: () => pane.side.rename() },
                    { name: "view", key: "F3", text: qsTr("View"), can: pane.side.viewable, run: () => pane.side.view() },
                    { name: "copy", key: "F5", text: pane.onRemote ? qsTr("Copy to this computer") : qsTr("Copy to the server"), can: pane.canCopy, run: () => pane.copy() },
                    { name: "newFolder", key: "F7", text: qsTr("New folder"), can: pane.side.ready, run: () => pane.side.makeFolder() },
                    { name: "delete", key: "F8", text: qsTr("Delete"), can: pane.side.ready && pane.side.picked.length > 0, run: () => pane.side.remove() }
                ]
                delegate: Button {
                    required property var modelData
                    objectName: modelData.name
                    text: modelData.key + "  " + modelData.text
                    flat: true
                    height: 40
                    focusPolicy: Qt.NoFocus
                    enabled: modelData.can
                    Material.roundedScale: theme.radius
                    onClicked: modelData.run()
                }
            }
        }
    }
}
