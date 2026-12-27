import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts
import QtQuick.Shapes
import molo

ApplicationWindow {
    id: win
    width: 1100
    height: 720
    minimumWidth: 640
    minimumHeight: 400
    visible: true
    title: workspace.focusedPane ? (inTunnel ? tunnelName(tabInFront.tunnel, tabInFront.name) : hostName(workspace.focusedHost, workspace.focusedName)) + " – Molo" : "Molo"
    color: theme.background

    Material.theme: theme.light ? Material.Light : Material.Dark
    Material.accent: theme.accent
    Material.background: theme.background
    Material.foreground: theme.foreground

    readonly property bool rightToLeft: Qt.application.layoutDirection === Qt.RightToLeft
    // Themes pick their muted color for borders and comments; as small text it
    // can be too faint to read.
    readonly property color muted: Qt.alpha(theme.foreground, 0.62)

    // What a question about hanging up or deleting was asked for.
    property var pending: null
    property bool leaving: false
    // The list's width while its edge is dragged, and what is left for
    // terminals in a small window.
    property real draggedWidth: 0
    readonly property int sideWidth: Math.max(preferences.leastSideWidth, Math.min(draggedWidth > 0 ? draggedWidth : preferences.sideWidth, width - 340))
    // Between the export dialog and the one for the file.
    property string exportPassword: ""
    // What the side lists.
    property bool listsTunnels: false
    // Nothing is, until the arrows go for a row; what is typed picks its first
    // match, without marking it.
    readonly property var selectedTunnel: !listsTunnels || selectedFolder ? null : tunnelList.current >= 0 ? tunnels.arranged[tunnelList.current] || null
                                        : search.text !== "" ? tunnels.arranged.find(row => !row.isFolder) || null : null
    readonly property var tabInFront: workspace.tabs[workspace.currentTab]
    readonly property bool inFiles: tabInFront !== undefined && tabInFront.files
    readonly property bool inTunnel: tabInFront !== undefined && tabInFront.tunnel !== ""
    // A tunnel that is switched off, wherever that was, takes its tab along. One
    // that failed keeps it, which says why.
    property var tunnelsOn: ({})
    onTunnelsByIdChanged: {
        const before = tunnelsOn, now = {}
        for (const id in tunnelsById)
            now[id] = tunnelsById[id].on
        tunnelsOn = now
        for (const id in now)
            if (before[id] && tunnelsById[id].state === "stopped")
                workspace.closeTunnel(id)
    }
    readonly property var tunnelsById: {
        // Tells when any of them changes.
        tunnels.count
        const known = {}
        for (const tunnel of tunnels.all())
            known[tunnel.id] = tunnel
        return known
    }
    // Hosts outside folders, then each folder with its own. Searching looks into
    // closed ones too.
    readonly property var hostRows: {
        const hosts = backend.hosts, rows = hosts.filter(host => host.folder === "")
        for (const name of backend.folders) {
            const inside = hosts.filter(host => host.folder === name)
            if (inside.length === 0)
                continue
            const closed = backend.filter === "" && preferences.closedFolders.includes(name)
            rows.push({ id: "", isFolder: true, name: name, folder: name, closed: closed, hosts: inside.map(host => host.id) })
            if (!closed)
                rows.push(...inside)
        }
        return rows
    }
    readonly property var selectedFolder: { const row = listsTunnels ? tunnels.arranged[tunnelList.current] : hostRows[list.current]; return row && row.isFolder ? row : null }
    readonly property var selected: listsTunnels || selectedFolder ? null : list.current >= 0 ? hostRows[list.current] || null
                                  : search.text !== "" ? hostRows.find(row => !row.isFolder) || null : null
    function toggleFolder(folder) {
        // While searching all of them are open.
        if (backend.filter !== "")
            return
        if (listsTunnels) {
            preferences.closeTunnelFolder(folder.name, !folder.closed)
            return
        }
        // The list is made anew, and would start from the top.
        const before = list.contentY
        preferences.closeFolder(folder.name, !folder.closed)
        list.forceLayout()
        list.contentY = Math.max(list.originY, Math.min(before, list.originY + list.contentHeight - list.height))
    }
    function renameFolder(folder) {
        askName(qsTr("Rename folder"), folder, qsTr("Rename"), name => {
            const rename = () => {
                if (preferences.closedFolders.includes(folder)) {
                    preferences.closeFolder(folder, false)
                    preferences.closeFolder(name, true)
                }
                if (preferences.closedTunnelFolders.includes(folder)) {
                    preferences.closeTunnelFolder(folder, false)
                    preferences.closeTunnelFolder(name, true)
                }
                backend.renameFolder(folder, name)
            }
            const other = backend.folders.find(known => known !== folder && known.toLowerCase() === name.toLowerCase())
            if (name === folder)
                return
            if (other)
                ask(qsTr("There already is a folder %1. Put the hosts of both together?").arg(other), qsTr("Put together"), rename)
            else
                rename()
        })
    }
    function unmark() { list.current = -1; tunnelList.current = -1 }

    function size(bytes) {
        translator.language
        return bytes < 1024 ? Math.round(bytes).toLocaleString(Qt.locale(), "f", 0) + " B"
                            : Qt.locale().formattedDataSize(Math.round(bytes), 1)
    }
    function duration(seconds) {
        const all = Math.round(seconds), two = n => String(n).padStart(2, "0")
        const h = Math.floor(all / 3600), m = Math.floor(all / 60) % 60
        return h > 0 ? h + ":" + two(m) + ":" + two(all % 60) : m + ":" + two(all % 60)
    }

    // A terminal keeps the name it was opened under if its host is deleted.
    function hostName(id, otherwise) { return backend.names[id] || otherwise }
    function tunnelName(id, otherwise) { return tunnelsById[id] ? tunnelsById[id].name : otherwise }

    function pane() {
        for (let i = 0; i < panes.count; ++i) {
            const item = panes.itemAt(i)
            if (item && item.entry.focused)
                return item
        }
        return null
    }
    function focusPane() {
        const item = pane()
        if (item)
            item.takeFocus()
        else
            search.forceActiveFocus()
    }
    function show(host) {
        const before = workspace.focusedPane
        workspace.show(host.id, host.name)
        // Already in front, so nothing changed to move the keyboard there.
        if (workspace.focusedPane === before)
            focusPane()
    }
    // The files of the host the keyboard is on: the picked one while searching,
    // the terminal's otherwise.
    function showFiles() {
        if (search.activeFocus || workspace.focusedPane === 0) {
            if (selected)
                workspace.showFiles(selected.id, selected.name)
        } else {
            another((id, name) => workspace.showFiles(id, name))
        }
        focusPane()
    }
    function showTunnel(tunnel) {
        workspace.showTunnel(tunnel.id, tunnel.name)
        focusPane()
    }
    function askName(title, name, button, action) { nameDialog.ask(title, name, button, action) }
    function addOne() { listsTunnels ? tunnelDialog.edit("") : hostDialog.edit("") }
    function editOne() {
        if (selectedTunnel)
            tunnelDialog.edit(selectedTunnel.id)
        else if (selected)
            hostDialog.edit(selected.id)
        else if (!listsTunnels && backend.names[workspace.focusedHost])
            hostDialog.edit(workspace.focusedHost)
    }
    function find(inTunnels) {
        listsTunnels = inTunnels
        search.forceActiveFocus()
        search.selectAll()
    }
    function toggleTunnel(tunnel) {
        if (tunnel.on)
            tunnels.stop(tunnel.id)
        else if (tunnel.unverified)
            ask(qsTr("Nobody has confirmed which way this tunnel goes. It would open %1 on the server and lead it to %2 on this computer. Start it?")
                .arg(tunnel.from).arg(tunnel.to), qsTr("Start"), () => { showTunnel(tunnel); tunnels.start(tunnel.id, true) })
        else {
            showTunnel(tunnel)
            tunnels.start(tunnel.id, false)
        }
    }
    function splitPane(sideBySide) { another((id, name) => workspace.split(id, name, sideBySide)) }
    // Another terminal of the host that has the keyboard.
    function another(how) {
        const id = workspace.focusedHost
        if (id !== "" && backend.names[id])
            how(id, backend.names[id])
    }

    function ask(question, button, action) {
        pending = action
        confirm.question = question
        confirm.button = button
        confirm.open()
    }
    // Runs the action, after asking when it would cut live connections.
    function hangUpThen(live, name, transfers, action) {
        if (live === 0)
            action()
        else if (live === 1 && transfers)
            ask(qsTr("Files are still being transferred. Stop that?"), qsTr("Stop"), action)
        else if (live === 1)
            ask(qsTr("Disconnect from %1? Whatever is running in the terminal ends.").arg(name), qsTr("Disconnect"), action)
        else
            ask(qsTr("Close %Ln live terminals? Whatever is running in them ends.", "", live), qsTr("Disconnect"), action)
    }
    function closePane(item) {
        const id = item.entry.id
        hangUpThen(item.live ? 1 : 0, hostName(item.entry.host, item.entry.name), item.entry.files, () => workspace.closePane(id))
    }
    function closeTab(index) {
        const tab = workspace.tabs[index]
        hangUpThen(workspace.liveIn(index), hostName(tab.host, tab.name), workspace.transfersIn(index), () => workspace.closeTab(index))
    }

    onClosing: close => {
        if (workspace.liveCount > 0 && !leaving) {
            close.accepted = false
            const id = Object.keys(workspace.liveHosts)[0] || ""
            hangUpThen(workspace.liveCount, hostName(id, workspace.liveHosts[id] || ""), workspace.transfersIn(-1),
                       () => { leaving = true; win.close() })
        }
    }

    Binding { target: tunnels; property: "closedFolders"; value: preferences.closedTunnelFolders }
    Connections {
        target: hostKeys
        function reconnect(host) {
            for (let i = 0; i < panes.count; ++i) {
                const item = panes.itemAt(i)
                if (item && item.entry.host === host && item.keyChanged)
                    item.reconnect()
            }
        }
        function onFound(key) { keyDialog.show(key, win.hostName(key.host, key.name)) }
        function onUnchanged(host) { reconnect(host) }
        function onTrusted(host) { reconnect(host) }
        function onFailed(message) { notice.show(message) }
    }
    Binding { target: availability; property: "active"; value: preferences.showAvailability && win.active }
    Connections {
        target: preferences
        function onChanged() { if (!preferences.showAvailability) availability.forget() }
    }
    Connections {
        target: workspace
        // The last terminal is gone, and the keyboard with it.
        function onChanged() { if (workspace.focusedPane === 0 && win.free) search.forceActiveFocus() }
    }
    Connections {
        target: backend
        function onHostSaved(id) {
            const index = win.hostRows.findIndex(row => row.id === id)
            if (index >= 0)
                list.positionViewAtIndex(index, ListView.Contain)
        }
        function onFailed(message) { if (!hostDialog.opened && !tunnelDialog.opened && !importDialog.opened) notice.show(message) }
        function onExported(path) { notice.tell(qsTr("Exported to %1").arg(path)) }
        function onImported(outcome) {
            let text = qsTr("Imported. Added: %1, replaced: %2, kept as they were: %3").arg(outcome.added).arg(outcome.replaced).arg(outcome.kept)
            if (outcome.skipped > 0)
                text += "\n" + qsTr("Left out, because they make no sense: %1").arg(outcome.skipped)
            notice.tell(text)
            for (const tunnel of tunnels.all())
                if (tunnel.on && outcome.tunnels.includes(tunnel.id))
                    tunnels.restart(tunnel.id)
        }
        // One that is on takes the change on right away.
        function onTunnelSaved(id) {
            const saved = tunnels.all().find(tunnel => tunnel.id === id)
            if (saved && saved.on)
                tunnels.restart(id)
            const index = tunnels.arranged.findIndex(row => row.id === id)
            if (index >= 0)
                tunnelList.positionViewAtIndex(index, ListView.Contain)
        }
    }
    Connections {
        target: filePicker
        function onSaveSelected(path) {
            backend.exportTo(path, win.exportPassword)
            win.exportPassword = ""
        }
        function onOpenSelected(path) { if (win.free) importDialog.start(path) }
        function onFailed(message) { notice.show(message) }
    }
    Connections {
        target: remote
        function onRequested(host) {
            win.requestActivate()
            // Whatever a dialog is asking comes first.
            if (win.free && backend.names[host])
                win.show({ id: host, name: backend.names[host] })
        }
    }

    // The terminal needs the bare keys and Ctrl with a letter, so everything
    // here is on Ctrl+Shift, but for walking the tabs.
    readonly property bool free: !hostDialog.opened && !tunnelDialog.opened && !nameDialog.opened && !exportDialog.opened && !importDialog.opened && !confirm.opened && !help.opened && !settingsDialog.opened && !keyDialog.opened
    readonly property bool open: free && workspace.focusedPane !== 0
    Shortcut { sequence: "Ctrl+Shift+F"; enabled: win.free; onActivated: win.find(false) }
    Shortcut { sequence: "Ctrl+Shift+P"; enabled: win.free; onActivated: win.find(true) }
    Shortcut { sequence: "Ctrl+Shift+N"; enabled: win.free; onActivated: win.addOne() }
    Shortcut { sequence: "Ctrl+Shift+E"; enabled: win.free; onActivated: win.editOne() }
    Shortcut { sequence: "Ctrl+Shift+O"; enabled: win.free; onActivated: win.showFiles() }
    Shortcut { sequence: "Ctrl+,"; enabled: win.free; onActivated: settingsDialog.open() }
    Shortcut { sequence: "Ctrl+Shift+X"; enabled: win.free; onActivated: exportDialog.open() }
    Shortcut { sequence: "Ctrl+Shift+I"; enabled: win.free; onActivated: filePicker.openExport() }
    Shortcut { sequence: "Ctrl+Shift+T"; enabled: win.open; onActivated: win.another((id, name) => workspace.openTab(id, name)) }
    Shortcut { sequence: "Ctrl+Shift+D"; enabled: win.open; onActivated: win.splitPane(true) }
    Shortcut { sequence: "Ctrl+Shift+S"; enabled: win.open; onActivated: win.splitPane(false) }
    Shortcut { sequence: "Ctrl+Shift+Left"; enabled: win.open; onActivated: workspace.moveFocus(Workspace.Left) }
    Shortcut { sequence: "Ctrl+Shift+Right"; enabled: win.open; onActivated: workspace.moveFocus(Workspace.Right) }
    Shortcut { sequence: "Ctrl+Shift+Up"; enabled: win.open; onActivated: workspace.moveFocus(Workspace.Up) }
    Shortcut { sequence: "Ctrl+Shift+Down"; enabled: win.open; onActivated: workspace.moveFocus(Workspace.Down) }
    Shortcut { sequence: "Ctrl+Tab"; enabled: win.open; onActivated: workspace.stepTab(1) }
    Shortcut { sequence: "Ctrl+Shift+Tab"; enabled: win.open; onActivated: workspace.stepTab(-1) }
    Shortcut { sequence: "Ctrl+Shift+C"; enabled: win.open; onActivated: win.pane().copy() }
    Shortcut { sequence: "Ctrl+Shift+V"; enabled: win.open; onActivated: win.pane().paste() }
    Shortcut { sequence: "Ctrl+Shift+K"; enabled: win.open && !win.inFiles && !win.inTunnel; onActivated: win.pane().typePassword() }
    // As in every terminal, and with + where it takes Shift and where it doesn't.
    Shortcut { sequences: ["Ctrl++", "Ctrl+=", "Ctrl+Shift+="]; enabled: win.open; onActivated: preferences.fontSize += 1 }
    Shortcut { sequence: "Ctrl+-"; enabled: win.open; onActivated: preferences.fontSize -= 1 }
    Shortcut { sequence: "Ctrl+0"; enabled: win.open; onActivated: preferences.fontSize = preferences.usualFontSize }
    Shortcut { sequence: "Ctrl+Shift+R"; enabled: win.open; onActivated: if (win.inFiles || !win.pane().live) win.pane().reconnect() }
    Shortcut { sequence: "Ctrl+Shift+W"; enabled: win.open; onActivated: win.closePane(win.pane()) }
    Shortcut { sequence: "Ctrl+Shift+H"; enabled: win.free || help.opened; onActivated: help.opened ? help.close() : help.open() }
    Shortcut { sequence: "Ctrl+Shift+Q"; onActivated: win.close() }

    Item {
        anchors.fill: parent
        LayoutMirroring.enabled: win.rightToLeft
        LayoutMirroring.childrenInherit: true

        RowLayout {
            id: halves
            anchors.fill: parent
            spacing: 0

            ColumnLayout {
                objectName: "side"
                Layout.preferredWidth: win.sideWidth
                Layout.maximumWidth: win.sideWidth
                Layout.fillHeight: true
                spacing: 0

                RowLayout {
                    Layout.fillWidth: true
                    Layout.leftMargin: 12
                    Layout.rightMargin: 12
                    Layout.preferredHeight: 40
                    spacing: 4

                    Repeater {
                        model: [
                            { tunnels: false, text: qsTr("Hosts") },
                            { tunnels: true, text: tunnels.runningCount > 0 ? qsTr("Tunnels (%1 on)").arg(tunnels.runningCount) : qsTr("Tunnels") }
                        ]
                        delegate: Rectangle {
                            id: side
                            required property var modelData
                            readonly property bool current: win.listsTunnels === modelData.tunnels

                            objectName: modelData.tunnels ? "tunnelsSide" : "hostsSide"
                            Layout.fillWidth: true
                            Layout.preferredHeight: 40
                            // Equal halves, whatever they say.
                            Layout.preferredWidth: 1
                            color: "transparent"

                            Label {
                                anchors.centerIn: parent
                                width: Math.min(implicitWidth, parent.width)
                                elide: Text.ElideRight
                                text: side.modelData.text
                                color: side.current ? theme.foreground : win.muted
                            }
                            Rectangle {
                                anchors.left: parent.left
                                anchors.right: parent.right
                                anchors.bottom: parent.bottom
                                height: 2
                                color: side.current ? theme.accent : "transparent"
                            }
                            TapHandler { onTapped: win.find(side.modelData.tunnels) }
                        }
                    }
                }

                RowLayout {
                    Layout.fillWidth: true
                    Layout.margins: 12
                    spacing: 8

                    TextField {
                        id: search
                        objectName: "search"
                        Layout.fillWidth: true
                        Layout.preferredHeight: 44
                        focus: true
                        placeholderText: win.listsTunnels ? qsTr("Search tunnels") : qsTr("Search hosts")
                        onTextChanged: { backend.filter = text; win.unmark() }
                        onActiveFocusChanged: if (!activeFocus && win.free) win.unmark()
                        Keys.onDownPressed: win.listsTunnels ? tunnelList.step(1) : list.step(1)
                        Keys.onUpPressed: win.listsTunnels ? tunnelList.step(-1) : list.step(-1)
                        Keys.onEscapePressed: if (text !== "") text = ""; else win.focusPane()
                        Keys.onReturnPressed: event => connect(event)
                        Keys.onEnterPressed: event => connect(event)
                        function connect(event) {
                            if (win.listsTunnels) {
                                if (win.selectedFolder)
                                    win.toggleFolder(win.selectedFolder)
                                else if (win.selectedTunnel)
                                    win.toggleTunnel(win.selectedTunnel)
                                return
                            }
                            if (win.selectedFolder)
                                win.toggleFolder(win.selectedFolder)
                            if (!win.selected)
                                return
                            if (event.modifiers & Qt.ShiftModifier)
                                workspace.split(win.selected.id, win.selected.name, true)
                            else
                                win.show(win.selected)
                        }
                    }
                    ToolButton {
                        objectName: "addHost"
                        readonly property string says: win.listsTunnels ? qsTr("New tunnel") : qsTr("New host")
                        Layout.preferredWidth: 40
                        Layout.preferredHeight: 40
                        text: "+"
                        font.pixelSize: 22
                        focusPolicy: Qt.NoFocus
                        Accessible.name: says
                        ToolTip.visible: hovered
                        ToolTip.delay: 600
                        ToolTip.text: says
                        onClicked: win.addOne()
                    }
                    ToolButton {
                        objectName: "more"
                        Layout.preferredWidth: 32
                        Layout.preferredHeight: 40
                        Layout.leftMargin: -8
                        text: "⋮"
                        font.pixelSize: 20
                        focusPolicy: Qt.NoFocus
                        Accessible.name: qsTr("Settings, export and import")
                        ToolTip.visible: hovered && !moreMenu.visible
                        ToolTip.delay: 600
                        ToolTip.text: qsTr("Settings, export and import")
                        onClicked: moreMenu.open()

                        Menu {
                            id: moreMenu
                            objectName: "moreMenu"
                            y: parent.height
                            implicitWidth: 200
                            background: Rectangle {
                                color: theme.background
                                border.color: Qt.alpha(theme.foreground, 0.3)
                                radius: theme.radius
                            }
                            MenuItem { objectName: "settingsItem"; text: qsTr("Settings…"); onTriggered: settingsDialog.open() }
                            MenuItem { objectName: "exportItem"; text: qsTr("Export…"); onTriggered: exportDialog.open() }
                            MenuItem { objectName: "importItem"; text: qsTr("Import…"); onTriggered: filePicker.openExport() }
                        }
                    }
                }

                ListView {
                    id: list
                    objectName: "list"
                    // Brings the host of the tab in front into view.
                    readonly property string openHost: workspace.focusedHost
                    onOpenHostChanged: {
                        const index = openHost === "" ? -1 : win.hostRows.findIndex(row => row.id === openHost)
                        if (index >= 0)
                            positionViewAtIndex(index, ListView.Contain)
                    }
                    // The row the arrows are on, or -1.
                    property int current: -1
                    function step(by) {
                        current = Math.min(count - 1, Math.max(0, current + by))
                        if (current >= 0)
                            positionViewAtIndex(current, ListView.Contain)
                    }
                    visible: !win.listsTunnels
                    Layout.fillWidth: true
                    Layout.fillHeight: true
                    Layout.leftMargin: 12
                    Layout.rightMargin: 12
                    Layout.bottomMargin: 12
                    clip: true
                    spacing: 2
                    model: win.hostRows
                    highlightMoveDuration: 0
                    ScrollBar.vertical: ScrollBar {}

                    delegate: Item {
                        id: place
                        required property int index
                        required property var modelData
                        readonly property bool isFolder: modelData.isFolder === true
                        // Those in a folder stand in a little.
                        readonly property int inset: !isFolder && modelData.folder !== "" ? 14 : 0
                        width: ListView.view.width
                        height: isFolder ? 36 : 52
                        // The list keeps its rows at the edge, so it is what
                        // is in one that moves.
                        Loader {
                            x: win.rightToLeft ? 0 : place.inset
                            width: parent.width - place.inset
                            height: parent.height
                            sourceComponent: place.isFolder ? folderRow : hostRow
                        }

                        Component {
                            id: folderRow
                            FolderRow {
                                name: place.modelData.name
                                count: place.modelData.hosts.length
                                closed: place.modelData.closed
                                marked: place.index === list.current
                                open: closed && place.modelData.hosts.includes(workspace.focusedHost)
                                live: place.modelData.hosts.some(id => workspace.liveHosts[id] !== undefined)
                                rightToLeft: win.rightToLeft
                                onToggled: win.toggleFolder(place.modelData)
                                onMenuRequested: { folderMenu.folder = name; folderMenu.popup() }
                            }
                        }
                        Component {
                            id: hostRow
                            Rectangle {
                                id: row
                                readonly property int index: place.index
                                readonly property var modelData: place.modelData
                                readonly property bool live: workspace.liveHosts[modelData.id] !== undefined
                                // The one in front, in the tab that shows.
                                readonly property bool open: workspace.focusedHost === modelData.id

                                objectName: "host-" + modelData.id
                                radius: Math.min(4, theme.radius)
                                color: index === list.current ? Qt.alpha(theme.accent, 0.22)
                                     : open || hover.hovered ? Qt.alpha(theme.accent, 0.1) : "transparent"

                                HoverHandler { id: hover }
                                TapHandler {
                                    onTapped: {
                                        win.show(row.modelData)
                                    }
                                }
                                TapHandler {
                                    acceptedButtons: Qt.RightButton
                                    onTapped: hostMenu.show(row.modelData)
                                }

                                // Whether it answers: green, red, and hollow when that
                                // isn't known. Not the theme's colors, which in some
                                // themes are neither.
                                Rectangle {
                                    id: answers
                                    objectName: "available-" + row.modelData.id
                                    readonly property string answer: availability.states[row.modelData.id] || ""
                                    anchors.left: parent.left
                                    anchors.leftMargin: 10
                                    anchors.verticalCenter: parent.verticalCenter
                                    visible: preferences.showAvailability
                                    width: 8
                                    height: 8
                                    radius: 4
                                    color: answer === "up" ? (theme.light ? "#1a7f37" : "#3fb950")
                                         : answer === "down" ? (theme.light ? "#cf222e" : "#f85149") : "transparent"
                                    border.width: answer === "up" || answer === "down" ? 0 : 1
                                    border.color: win.muted
                                    HoverHandler { id: answersHover; margin: 8 }
                                    ToolTip.visible: answersHover.hovered
                                    ToolTip.delay: 400
                                    ToolTip.text: answer === "up" ? qsTr("Available") : answer === "down" ? qsTr("Doesn't answer")
                                                : answer === "unknown" ? qsTr("Can't be told: the way there leads through another server") : qsTr("Finding out…")
                                }

                                ColumnLayout {
                                    anchors.left: answers.visible ? answers.right : parent.left
                                    anchors.right: filesButton.opacity > 0 ? filesButton.left : editButton.left
                                    anchors.leftMargin: 12
                                    anchors.rightMargin: 8
                                    anchors.verticalCenter: parent.verticalCenter
                                    spacing: 1

                                    Row {
                                        id: title
                                        Layout.fillWidth: true
                                        spacing: 8
                                        Label {
                                            // As wide as the name, so the badge is right behind it.
                                            width: Math.min(Math.ceil(implicitWidth), title.width - (badge.visible ? badge.width + title.spacing : 0))
                                            text: row.modelData.name
                                            textFormat: Text.PlainText
                                            elide: Text.ElideRight
                                        }
                                        // AI may use this one.
                                        Rectangle {
                                            id: badge
                                            objectName: "ai-" + row.modelData.id
                                            anchors.verticalCenter: parent.verticalCenter
                                            visible: row.modelData.ai
                                            width: Math.ceil(aiText.implicitWidth) + 8
                                            height: 15
                                            radius: Math.min(4, theme.radius)
                                            color: "transparent"
                                            border.color: theme.accent
                                            Label {
                                                id: aiText
                                                anchors.centerIn: parent
                                                text: qsTr("AI")
                                                font.pixelSize: 10
                                                font.bold: true
                                            }
                                            HoverHandler { id: aiHover }
                                            ToolTip.visible: aiHover.hovered
                                            ToolTip.delay: 600
                                            ToolTip.text: qsTr("AI is allowed to use it")
                                        }
                                    }
                                    Label {
                                        Layout.fillWidth: true
                                        text: row.modelData.detail
                                        textFormat: Text.PlainText
                                        font.pixelSize: 12
                                        color: win.muted
                                        elide: Text.ElideRight
                                    }
                                }

                                ToolButton {
                                    id: filesButton
                                    objectName: "files-" + row.modelData.id
                                    anchors.right: editButton.left
                                    anchors.verticalCenter: parent.verticalCenter
                                    width: 32
                                    height: 36
                                    opacity: editButton.opacity
                                    focusPolicy: Qt.NoFocus
                                    Accessible.name: qsTr("Files")
                                    ToolTip.visible: hovered
                                    ToolTip.delay: 600
                                    ToolTip.text: qsTr("Files")
                                    contentItem: Item {
                                        // The outline of a folder.
                                        Shape {
                                            anchors.centerIn: parent
                                            width: 17
                                            height: 14
                                            preferredRendererType: Shape.CurveRenderer
                                            ShapePath {
                                                strokeColor: Qt.alpha(theme.foreground, 0.8)
                                                strokeWidth: 1.2
                                                fillColor: "transparent"
                                                joinStyle: ShapePath.RoundJoin
                                                PathSvg { path: "M1 2 L1 13 L16 13 L16 3.5 L8 3.5 L6.5 1.5 L1.5 1.5 Z" }
                                            }
                                        }
                                    }
                                    onClicked: {
                                        workspace.showFiles(row.modelData.id, row.modelData.name)
                                        win.focusPane()
                                    }
                                }
                                ToolButton {
                                    id: editButton
                                    objectName: "edit-" + row.modelData.id
                                    anchors.right: dot.left
                                    anchors.verticalCenter: parent.verticalCenter
                                    width: 32
                                    height: 36
                                    text: "⋯"
                                    opacity: row.open || hover.hovered || row.index === list.current ? 1 : 0
                                    focusPolicy: Qt.NoFocus
                                    Accessible.name: qsTr("Edit host")
                                    onClicked: {
                                        hostDialog.edit(row.modelData.id)
                                    }
                                }

                                Rectangle {
                                    id: dot
                                    anchors.right: parent.right
                                    // The buttons go all the way right without it.
                                    anchors.rightMargin: row.live ? 12 : 4
                                    anchors.verticalCenter: parent.verticalCenter
                                    width: row.live ? 8 : 0
                                    height: 8
                                    radius: 4
                                    color: theme.accent
                                    visible: row.live
                                }
                            }
                        }
                    }

                    Label {
                        objectName: "listMessage"
                        anchors.centerIn: parent
                        width: parent.width - 16
                        horizontalAlignment: Text.AlignHCenter
                        wrapMode: Text.Wrap
                        textFormat: Text.PlainText
                        color: win.muted
                        visible: list.count === 0
                        text: backend.error !== "" ? qsTr("The hosts can't be read: %1").arg(backend.error)
                            : backend.hostCount === 0 ? qsTr("No hosts yet. Add one with +")
                            : qsTr("No host matches")
                    }
                }

                ListView {
                    id: tunnelList
                    objectName: "tunnelList"
                    // Its own, because the view's starts over whenever a
                    // tunnel changes state and the list is made anew.
                    property int current: -1
                    function step(by) {
                        current = Math.min(count - 1, Math.max(0, current + by))
                        if (current >= 0)
                            positionViewAtIndex(current, ListView.Contain)
                    }

                    Layout.fillWidth: true
                    Layout.fillHeight: true
                    Layout.leftMargin: 12
                    Layout.rightMargin: 12
                    Layout.bottomMargin: 12
                    visible: win.listsTunnels
                    clip: true
                    spacing: 2
                    model: tunnels.rows
                    ScrollBar.vertical: ScrollBar {}

                    delegate: Item {
                        id: spot
                        required property int index
                        required property var entry
                        readonly property bool isFolder: entry.isFolder === true
                        // As in the list of hosts.
                        readonly property int inset: !isFolder && entry.folder !== "" ? 14 : 0
                        width: ListView.view.width
                        height: content.height
                        Loader {
                            id: content
                            x: win.rightToLeft ? 0 : spot.inset
                            width: parent.width - spot.inset
                            sourceComponent: spot.isFolder ? tunnelFolder : tunnelItself
                        }

                        Component {
                            id: tunnelFolder
                            FolderRow {
                                objectName: "tunnelFolder-" + name
                                name: spot.entry.name
                                count: spot.entry.tunnels.length
                                closed: spot.entry.closed
                                marked: spot.index === tunnelList.current
                                live: spot.entry.on
                                trouble: spot.entry.trouble
                                rightToLeft: win.rightToLeft
                                onToggled: win.toggleFolder(spot.entry)
                                onMenuRequested: { folderMenu.folder = name; folderMenu.popup() }
                            }
                        }
                        Component {
                            id: tunnelItself
                            Rectangle {
                                id: tunnelRow
                                readonly property int index: spot.index
                                readonly property var entry: spot.entry
                                readonly property bool on: entry.on
                                readonly property bool settling: entry.state === "starting" || entry.state === "retrying"

                                objectName: "tunnel-" + entry.id
                                implicitHeight: tunnelText.implicitHeight + 16
                                radius: Math.min(4, theme.radius)
                                color: index === tunnelList.current ? Qt.alpha(theme.accent, 0.22)
                                     : tunnelHover.hovered ? Qt.alpha(theme.accent, 0.1) : "transparent"

                                HoverHandler { id: tunnelHover }
                                TapHandler {
                                    // One that is on is shown; its switch turns it off.
                                    onTapped: tunnelRow.on ? win.showTunnel(tunnelRow.entry) : win.toggleTunnel(tunnelRow.entry)
                                }

                                ColumnLayout {
                                    id: tunnelText
                                    anchors.left: parent.left
                                    anchors.right: editTunnel.left
                                    anchors.leftMargin: 12
                                    anchors.rightMargin: 8
                                    anchors.verticalCenter: parent.verticalCenter
                                    spacing: 1

                                    Label {
                                        Layout.fillWidth: true
                                        text: tunnelRow.entry.name
                                        textFormat: Text.PlainText
                                        elide: Text.ElideRight
                                    }
                                    Label {
                                        Layout.fillWidth: true
                                        text: tunnelRow.entry.from + " → " + tunnelRow.entry.to
                                        textFormat: Text.PlainText
                                        font.pixelSize: 12
                                        color: win.muted
                                        elide: Text.ElideRight
                                    }
                                    Label {
                                        Layout.fillWidth: true
                                        text: tunnelRow.entry.state === "starting" ? qsTr("Connecting…")
                                            : tunnelRow.entry.state === "retrying" ? qsTr("Lost, connecting again…")
                                            : tunnelRow.entry.unverified ? qsTr("Direction not confirmed, via %1").arg(tunnelRow.entry.via)
                                            : qsTr("via %1").arg(tunnelRow.entry.via)
                                        textFormat: Text.PlainText
                                        font.pixelSize: 12
                                        color: win.muted
                                        elide: Text.ElideRight
                                    }
                                    Label {
                                        Layout.fillWidth: true
                                        visible: tunnelRow.entry.state === "failed" || (tunnelRow.entry.state === "retrying" && tunnelRow.entry.error !== "")
                                        text: tunnelRow.entry.error || qsTr("The connection failed")
                                        textFormat: Text.PlainText
                                        font.pixelSize: 12
                                        color: theme.colors.red || theme.accent
                                        wrapMode: Text.Wrap
                                        maximumLineCount: 4
                                        elide: Text.ElideRight
                                    }
                                }

                                ToolButton {
                                    id: editTunnel
                                    objectName: "editTunnel-" + tunnelRow.entry.id
                                    anchors.right: lamp.left
                                    anchors.rightMargin: 4
                                    anchors.verticalCenter: parent.verticalCenter
                                    width: 36
                                    height: 36
                                    text: "⋯"
                                    opacity: tunnelHover.hovered || tunnelRow.index === tunnelList.current ? 1 : 0
                                    focusPolicy: Qt.NoFocus
                                    Accessible.name: qsTr("Edit tunnel")
                                    onClicked: {
                                        tunnelDialog.edit(tunnelRow.entry.id)
                                    }
                                }

                                // On, off, and in between.
                                Rectangle {
                                    id: lamp
                                    objectName: "lamp"
                                    anchors.right: parent.right
                                    anchors.rightMargin: 12
                                    anchors.verticalCenter: parent.verticalCenter
                                    width: 34
                                    height: 18
                                    radius: theme.radius > 0 ? 9 : 0
                                    color: tunnelRow.on ? theme.accent : "transparent"
                                    border.color: tunnelRow.on ? theme.accent : win.muted
                                    opacity: tunnelRow.settling ? 0.5 : 1
                                    TapHandler {
                                        // Easier to hit, and not a click on the row too.
                                        margin: 8
                                        gesturePolicy: TapHandler.ReleaseWithinBounds
                                        onTapped: win.toggleTunnel(tunnelRow.entry)
                                    }
                                    Rectangle {
                                        x: tunnelRow.on ? parent.width - width - 3 : 3
                                        anchors.verticalCenter: parent.verticalCenter
                                        width: 12
                                        height: 12
                                        radius: theme.radius > 0 ? 6 : 0
                                        color: tunnelRow.on ? theme.accentForeground : win.muted
                                    }
                                }
                            }
                        }
                    }

                    Label {
                        anchors.centerIn: parent
                        width: parent.width - 16
                        horizontalAlignment: Text.AlignHCenter
                        wrapMode: Text.Wrap
                        color: win.muted
                        visible: tunnelList.count === 0
                        text: tunnels.count === 0 ? qsTr("No tunnels yet. Add one with +") : qsTr("No tunnel matches")
                    }
                }
            }

            Rectangle {
                Layout.preferredWidth: 1
                Layout.fillHeight: true
                // Its grip reaches over both sides.
                z: 1
                color: grip.pressed || grip.containsMouse ? theme.accent : Qt.alpha(win.muted, 0.4)
                MouseArea {
                    id: grip
                    objectName: "sideGrip"
                    anchors.fill: parent
                    anchors.margins: -4
                    anchors.topMargin: 0
                    anchors.bottomMargin: 0
                    hoverEnabled: true
                    preventStealing: true
                    cursorShape: Qt.SplitHCursor
                    onPositionChanged: mouse => {
                        if (!pressed)
                            return
                        const x = mapToItem(halves, mouse.x, mouse.y).x
                        win.draggedWidth = Math.max(1, win.rightToLeft ? halves.width - x : x)
                    }
                    onReleased: {
                        if (win.draggedWidth > 0)
                            preferences.sideWidth = win.sideWidth
                        win.draggedWidth = 0
                    }
                    onCanceled: win.draggedWidth = 0
                    onDoubleClicked: preferences.sideWidth = preferences.usualSideWidth
                }
            }

            ColumnLayout {
                Layout.fillWidth: true
                Layout.fillHeight: true
                spacing: 0

                RowLayout {
                    Layout.fillWidth: true
                    Layout.preferredHeight: 40
                    Layout.maximumHeight: 40
                    visible: tabBar.count > 0
                    spacing: 0

                    ListView {
                        id: tabBar
                        objectName: "tabBar"
                        Layout.fillWidth: true
                        Layout.fillHeight: true
                        orientation: ListView.Horizontal
                        boundsBehavior: Flickable.StopAtBounds
                        clip: true
                        model: workspace.tabs
                        currentIndex: workspace.currentTab
                        highlightMoveDuration: 0

                        delegate: Rectangle {
                            id: tab
                            required property int index
                            required property var modelData
                            readonly property bool current: index === workspace.currentTab

                            objectName: "tab-" + index
                            width: Math.max(120, Math.min(220, ListView.view.width / Math.max(1, ListView.view.count)))
                            height: ListView.view.height
                            color: current ? Qt.alpha(theme.accent, 0.22)
                                 : tabHover.hovered ? Qt.alpha(theme.accent, 0.1) : "transparent"

                            HoverHandler { id: tabHover }
                            TapHandler {
                                acceptedButtons: Qt.LeftButton
                                onTapped: { workspace.currentTab = tab.index; win.focusPane() }
                            }
                            TapHandler {
                                acceptedButtons: Qt.MiddleButton
                                onTapped: win.closeTab(tab.index)
                            }

                            Label {
                                anchors.left: parent.left
                                anchors.right: closeButton.left
                                anchors.leftMargin: 14
                                anchors.verticalCenter: parent.verticalCenter
                                readonly property bool traffic: tab.modelData.tunnel !== ""
                                readonly property string name: traffic ? win.tunnelName(tab.modelData.tunnel, tab.modelData.name) : win.hostName(tab.modelData.host, tab.modelData.name)
                                text: traffic ? qsTr("%1: traffic").arg(name) : tab.modelData.files ? qsTr("%1: files").arg(name) : name
                                textFormat: Text.PlainText
                                elide: Text.ElideRight
                                color: tab.modelData.live || tab.modelData.files || traffic ? theme.foreground : win.muted
                            }
                            ToolButton {
                                id: closeButton
                                objectName: "closeTab-" + tab.index
                                anchors.right: parent.right
                                anchors.verticalCenter: parent.verticalCenter
                                width: 36
                                height: 36
                                text: "×"
                                font.pixelSize: 18
                                focusPolicy: Qt.NoFocus
                                Accessible.name: qsTr("Close")
                                onClicked: win.closeTab(tab.index)
                            }
                        }
                    }

                    ToolButton {
                        id: menuButton
                        objectName: "terminalMenuButton"
                        Layout.preferredWidth: 40
                        Layout.preferredHeight: 40
                        focusPolicy: Qt.NoFocus
                        Accessible.name: qsTr("Terminal menu")
                        ToolTip.visible: hovered && !terminalMenu.visible
                        ToolTip.delay: 600
                        ToolTip.text: qsTr("Terminal menu")
                        onClicked: terminalMenu.popup(menuButton, win.rightToLeft ? 0 : menuButton.width - terminalMenu.width, menuButton.height)
                        contentItem: Item {
                            Column {
                                anchors.centerIn: parent
                                spacing: 4
                                Repeater {
                                    model: 3
                                    delegate: Rectangle { width: 16; height: 1.5; color: Qt.alpha(theme.foreground, 0.8) }
                                }
                            }
                        }
                    }
                }

                // Where the tabs end and the terminal begins.
                Rectangle {
                    Layout.fillWidth: true
                    Layout.preferredHeight: 1
                    visible: tabBar.count > 0
                    color: Qt.alpha(win.muted, 0.4)
                }

                Item {
                    id: area
                    objectName: "area"
                    Layout.fillWidth: true
                    Layout.fillHeight: true
                    // Terminals are laid out by position, the same way in
                    // every language, and so are the arrows between them.
                    LayoutMirroring.enabled: false

                    Label {
                        anchors.centerIn: parent
                        width: Math.min(implicitWidth, parent.width - 48)
                        horizontalAlignment: Text.AlignHCenter
                        wrapMode: Text.Wrap
                        visible: workspace.focusedPane === 0 && backend.hostCount > 0
                        color: win.muted
                        text: qsTr("Pick a host and press Enter")
                    }

                    Repeater {
                        id: panes
                        model: workspace.panes
                        delegate: PaneFrame {
                            id: frame
                            shell: win
                            onCloseRequested: win.closePane(frame)
                            onMenuRequested: terminalMenu.popup()
                        }
                    }

                    Repeater {
                        model: workspace.dividers
                        delegate: Item {
                            id: divider
                            required property var entry
                            readonly property bool wide: entry.sideBySide

                            objectName: "divider"
                            x: (wide ? entry.x + entry.width * entry.ratio : entry.x) * area.width - (wide ? width / 2 : 0)
                            y: (wide ? entry.y : entry.y + entry.height * entry.ratio) * area.height - (wide ? 0 : height / 2)
                            width: wide ? 9 : entry.width * area.width
                            height: wide ? entry.height * area.height : 9

                            Rectangle {
                                anchors.centerIn: parent
                                width: divider.wide ? 1 : parent.width
                                height: divider.wide ? parent.height : 1
                                color: Qt.alpha(win.muted, 0.6)
                            }
                            MouseArea {
                                anchors.fill: parent
                                preventStealing: true
                                cursorShape: divider.wide ? Qt.SplitHCursor : Qt.SplitVCursor
                                onPositionChanged: mouse => {
                                    const at = mapToItem(area, mouse.x, mouse.y)
                                    const e = divider.entry
                                    workspace.setRatio(e.id, divider.wide ? (at.x / area.width - e.x) / e.width
                                                                          : (at.y / area.height - e.y) / e.height)
                                }
                            }
                        }
                    }

                    // What went wrong outside of a dialog.
                    Rectangle {
                        id: notice
                        objectName: "notice"
                        anchors.horizontalCenter: parent.horizontalCenter
                        anchors.bottom: parent.bottom
                        // Above the buttons under a terminal that ended.
                        anchors.bottomMargin: 72
                        width: Math.min(noticeText.implicitWidth + 32, parent.width - 32)
                        height: noticeText.height + 24
                        visible: noticeText.text !== ""
                        color: theme.background
                        border.color: good ? theme.accent : theme.colors.red || theme.accent
                        radius: theme.radius
                        property bool good: false
                        function show(message) { good = false; noticeText.text = message }
                        // Good news doesn't wait to be clicked away.
                        function tell(message) { good = true; noticeText.text = message; goodbye.restart() }
                        Timer { id: goodbye; interval: 10000; onTriggered: if (notice.good) noticeText.text = "" }
                        Label {
                            id: noticeText
                            objectName: "noticeText"
                            anchors.centerIn: parent
                            width: Math.min(implicitWidth, area.width - 64)
                            wrapMode: Text.Wrap
                            textFormat: Text.PlainText
                        }
                        TapHandler { onTapped: noticeText.text = "" }
                    }
                }

                StatsBar {
                    objectName: "statsBar"
                    Layout.fillWidth: true
                    size: win.size
                    hostId: win.inFiles || workspace.liveHosts[workspace.focusedHost] !== undefined ? workspace.focusedHost : ""
                }
            }
        }
    }

    TerminalMenu {
        id: terminalMenu
        objectName: "terminalMenu"
        shell: win
    }

    HostDialog {
        id: hostDialog
        objectName: "hostDialog"
        rightToLeft: win.rightToLeft
        onClosed: win.focusPane()
        onRemoveRequested: host => win.ask(
            host.tunnels > 0 ? qsTr("Delete %1 and its %Ln tunnels? This can't be undone.", "", host.tunnels).arg(host.name)
                             : qsTr("Delete %1? This can't be undone.").arg(host.name),
            qsTr("Delete"), () => { hostDialog.close(); tunnels.all().filter(tunnel => tunnel.host === host.id).forEach(tunnel => workspace.closeTunnel(tunnel.id)); tunnels.stopHost(host.id); backend.removeHost(host.id) })
    }

    TunnelDialog {
        id: tunnelDialog
        objectName: "tunnelDialog"
        rightToLeft: win.rightToLeft
        onClosed: win.focusPane()
        onRemoveRequested: tunnel => win.ask(
            qsTr("Delete the tunnel %1? This can't be undone.").arg(tunnel.label || tunnel.bindPort),
            qsTr("Delete"), () => { tunnelDialog.close(); workspace.closeTunnel(tunnel.id); tunnels.stop(tunnel.id); backend.removeTunnel(tunnel.id) })
    }

    ExportDialog {
        id: exportDialog
        objectName: "exportDialog"
        rightToLeft: win.rightToLeft
        onClosed: win.focusPane()
        onAccepted: password => {
            win.exportPassword = password
            filePicker.saveExport("molo-" + new Date().toISOString().slice(0, 10) + ".molo")
        }
    }

    ImportDialog {
        id: importDialog
        objectName: "importDialog"
        rightToLeft: win.rightToLeft
        onClosed: win.focusPane()
    }

    HostMenu {
        id: hostMenu
        objectName: "hostMenu"
        rightToLeft: win.rightToLeft
        onConnectRequested: host => win.show(host)
        onFilesRequested: host => {
            workspace.showFiles(host.id, host.name)
            win.focusPane()
        }
        onEditRequested: host => hostDialog.edit(host.id)
        onNewFolderRequested: host => win.askName(qsTr("New folder"), "", qsTr("Create"), name => backend.moveHost(host.id, name))
    }

    Menu {
        id: folderMenu
        objectName: "folderMenu"
        property string folder: ""
        width: 240
        background: Rectangle {
            color: theme.background
            border.color: Qt.alpha(theme.foreground, 0.3)
            radius: theme.radius
        }
        MenuItem { objectName: "renameFolder"; text: qsTr("Rename…"); onTriggered: win.renameFolder(folderMenu.folder) }
        MenuItem {
            objectName: "removeFolder"
            text: qsTr("Remove folder…")
            onTriggered: {
                const folder = folderMenu.folder
                win.ask(qsTr("Remove the folder %1? Its hosts stay in the list, outside folders.").arg(folder), qsTr("Remove folder"),
                        () => backend.renameFolder(folder, ""))
            }
        }
    }

    KeyDialog {
        id: keyDialog
        objectName: "keyDialog"
        rightToLeft: win.rightToLeft
        onClosed: win.focusPane()
    }

    SettingsDialog {
        id: settingsDialog
        objectName: "settingsDialog"
        rightToLeft: win.rightToLeft
        onClosed: win.focusPane()
    }

    NameDialog {
        id: nameDialog
        objectName: "nameDialog"
        rightToLeft: win.rightToLeft
        onClosed: win.focusPane()
    }

    // Dismissing it keeps everything as it is.
    Popup {
        id: confirm
        objectName: "confirm"
        property string question: ""
        property string button: ""
        anchors.centerIn: Overlay.overlay
        modal: true
        focus: true
        padding: 24
        onOpened: hangUp.forceActiveFocus()
        onClosed: {
            win.pending = null
            if (!win.leaving && !hostDialog.opened && !tunnelDialog.opened)
                win.focusPane()
        }
        background: Rectangle {
            color: theme.background
            border.color: theme.colors.selection
            radius: theme.radius
        }

        ColumnLayout {
            spacing: 20
            LayoutMirroring.enabled: win.rightToLeft
            LayoutMirroring.childrenInherit: true

            Label {
                Layout.preferredWidth: 340
                wrapMode: Text.Wrap
                textFormat: Text.PlainText
                text: confirm.question
            }
            RowLayout {
                Layout.alignment: Qt.AlignRight
                spacing: 8
                Button {
                    text: qsTr("Cancel")
                    flat: true
                    Material.roundedScale: theme.radius
                    onClicked: confirm.close()
                }
                AccentButton {
                    id: hangUp
                    objectName: "hangUp"
                    text: confirm.button
                    onClicked: {
                        const action = win.pending
                        confirm.close()
                        if (action)
                            action()
                    }
                }
            }
        }
    }

    Popup {
        id: help
        objectName: "help"
        anchors.centerIn: Overlay.overlay
        modal: true
        focus: true
        padding: 24
        onClosed: win.focusPane()
        background: Rectangle {
            color: theme.background
            border.color: theme.colors.selection
            radius: theme.radius
        }

        ColumnLayout {
            spacing: 8
            // A popup is not an Item and doesn't inherit the window's
            // mirroring, so its content opts in.
            LayoutMirroring.enabled: win.rightToLeft
            LayoutMirroring.childrenInherit: true

            Repeater {
                // Files have keys of their own, and none of the terminal's.
                model: win.inFiles ? [
                    { keys: "Tab", action: qsTr("The other panel") },
                    { keys: "Enter", action: qsTr("Open the folder") },
                    { keys: "Backspace", action: qsTr("Folder above") },
                    { keys: "/", action: qsTr("Type a path") },
                    { keys: "Space, Insert", action: qsTr("Pick out, for more files at once") },
                    { keys: "F2", action: qsTr("Rename") },
                    { keys: "F3", action: qsTr("View the file") },
                    { keys: "F5", action: qsTr("Copy to the other panel") },
                    { keys: "F7", action: qsTr("New folder") },
                    { keys: "F8, Delete", action: qsTr("Delete") },
                    { keys: "Ctrl+R", action: qsTr("Read the folder again") },
                    { keys: "Ctrl+Shift+T", action: qsTr("Terminal of the host in a new tab") },
                    { keys: "Ctrl+Shift+F", action: qsTr("Search hosts") },
                    { keys: "Ctrl+Tab", action: qsTr("Next tab (with Shift, the previous one)") },
                    { keys: "Ctrl+Shift+W", action: qsTr("Close the files") },
                    { keys: "Ctrl+Shift+H", action: qsTr("Show or hide the shortcuts") },
                    { keys: "Ctrl+Shift+Q", action: qsTr("Quit") }
                ] : [
                    { keys: "Ctrl+Shift+F", action: qsTr("Search hosts") },
                    { keys: "Ctrl+Shift+P", action: qsTr("Search tunnels") },
                    { keys: "Enter", action: qsTr("Connect to the host, or switch the tunnel") },
                    { keys: "Shift+Enter", action: qsTr("Connect beside the current terminal") },
                    { keys: "Ctrl+Shift+N", action: qsTr("New host or tunnel") },
                    { keys: "Ctrl+Shift+E", action: qsTr("Edit the selected host or tunnel") },
                    { keys: "Ctrl+Shift+O", action: qsTr("Files of the host") },
                    { keys: "Ctrl+Shift+X / I", action: qsTr("Export / import") },
                    { keys: "Ctrl+,", action: qsTr("Settings") },
                    { keys: "Ctrl+Shift+T", action: qsTr("Same host in a new tab") },
                    { keys: "Ctrl+Shift+D", action: qsTr("Split side by side") },
                    { keys: "Ctrl+Shift+S", action: qsTr("Split top and bottom") },
                    { keys: "Ctrl+Shift+←↑↓→", action: qsTr("Move between split terminals") },
                    { keys: "Ctrl+Tab", action: qsTr("Next tab (with Shift, the previous one)") },
                    { keys: "Ctrl+Shift+C", action: qsTr("Copy from the terminal") },
                    { keys: "Ctrl+Shift+V", action: qsTr("Paste into the terminal") },
                    { keys: "Ctrl+Shift+K", action: qsTr("Type the stored password") },
                    { keys: "Ctrl++ / − / 0", action: qsTr("Bigger, smaller, usual text") },
                    { keys: "Ctrl+Shift+R", action: qsTr("Connect again") },
                    { keys: "Ctrl+Shift+W", action: qsTr("Close the terminal") },
                    { keys: "Ctrl+Shift+H", action: qsTr("Show or hide the shortcuts") },
                    { keys: "Ctrl+Shift+Q", action: qsTr("Quit") }
                ]
                delegate: RowLayout {
                    required property var modelData
                    spacing: 24

                    Label {
                        Layout.preferredWidth: 140
                        text: modelData.keys
                        color: theme.accent
                        font.bold: true
                    }
                    Label { text: modelData.action }
                }
            }
        }
    }
}
