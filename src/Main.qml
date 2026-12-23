import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts
import molo

ApplicationWindow {
    id: win
    width: 1100
    height: 720
    minimumWidth: 640
    minimumHeight: 400
    visible: true
    title: workspace.focusedPane ? hostName(workspace.focusedHost, workspace.focusedName) + " – Molo" : "Molo"
    color: theme.background

    Material.theme: theme.light ? Material.Light : Material.Dark
    Material.accent: theme.accent
    Material.background: theme.background
    Material.foreground: theme.foreground

    readonly property bool rightToLeft: Qt.application.layoutDirection === Qt.RightToLeft
    readonly property color muted: theme.colors.muted || theme.foreground

    // What a question about hanging up or deleting was asked for.
    property var pending: null
    property bool leaving: false
    readonly property var selected: list.currentItem ? list.currentItem.modelData : null

    // A terminal keeps the name it was opened under if its host is deleted.
    function hostName(id, otherwise) { return backend.names[id] || otherwise }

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
    function hangUpThen(live, name, action) {
        if (live === 0)
            action()
        else if (live === 1)
            ask(qsTr("Disconnect from %1? Whatever is running in the terminal ends.").arg(name), qsTr("Disconnect"), action)
        else
            ask(qsTr("Close %Ln live terminals? Whatever is running in them ends.", "", live), qsTr("Disconnect"), action)
    }
    function closePane(item) {
        const id = item.entry.id
        hangUpThen(item.live ? 1 : 0, hostName(item.entry.host, item.entry.name), () => workspace.closePane(id))
    }
    function closeTab(index) {
        const tab = workspace.tabs[index]
        hangUpThen(workspace.liveIn(index), hostName(tab.host, tab.name), () => workspace.closeTab(index))
    }

    onClosing: close => {
        if (workspace.liveCount > 0 && !leaving) {
            close.accepted = false
            const id = Object.keys(workspace.liveHosts)[0]
            hangUpThen(workspace.liveCount, hostName(id, workspace.liveHosts[id]),
                       () => { leaving = true; win.close() })
        }
    }

    Connections {
        target: workspace
        // The last terminal is gone, and the keyboard with it.
        function onChanged() { if (workspace.focusedPane === 0 && !hostDialog.opened) search.forceActiveFocus() }
    }
    Connections {
        target: backend
        function onHostSaved(id) {
            const index = backend.hosts.findIndex(host => host.id === id)
            if (index >= 0)
                list.currentIndex = index
        }
        function onFailed(message) { if (!hostDialog.opened) notice.show(message) }
    }

    // The terminal needs the bare keys and Ctrl with a letter, so everything
    // here is on Ctrl+Shift, but for walking the tabs.
    readonly property bool free: !hostDialog.opened && !confirm.opened && !help.opened
    readonly property bool open: free && workspace.focusedPane !== 0
    Shortcut { sequence: "Ctrl+Shift+F"; enabled: win.free; onActivated: { search.forceActiveFocus(); search.selectAll() } }
    Shortcut { sequence: "Ctrl+Shift+N"; enabled: win.free; onActivated: hostDialog.edit("") }
    Shortcut { sequence: "Ctrl+Shift+E"; enabled: win.free && win.selected !== null; onActivated: hostDialog.edit(win.selected.id) }
    Shortcut { sequence: "Ctrl+Shift+T"; enabled: win.open; onActivated: win.another((id, name) => workspace.openTab(id, name)) }
    Shortcut { sequence: "Ctrl+Shift+D"; enabled: win.open; onActivated: win.another((id, name) => workspace.split(id, name, true)) }
    Shortcut { sequence: "Ctrl+Shift+S"; enabled: win.open; onActivated: win.another((id, name) => workspace.split(id, name, false)) }
    Shortcut { sequence: "Ctrl+Shift+Left"; enabled: win.open; onActivated: workspace.moveFocus(Workspace.Left) }
    Shortcut { sequence: "Ctrl+Shift+Right"; enabled: win.open; onActivated: workspace.moveFocus(Workspace.Right) }
    Shortcut { sequence: "Ctrl+Shift+Up"; enabled: win.open; onActivated: workspace.moveFocus(Workspace.Up) }
    Shortcut { sequence: "Ctrl+Shift+Down"; enabled: win.open; onActivated: workspace.moveFocus(Workspace.Down) }
    Shortcut { sequence: "Ctrl+Tab"; enabled: win.open; onActivated: workspace.stepTab(1) }
    Shortcut { sequence: "Ctrl+Shift+Tab"; enabled: win.open; onActivated: workspace.stepTab(-1) }
    Shortcut { sequence: "Ctrl+Shift+C"; enabled: win.open; onActivated: win.pane().copy() }
    Shortcut { sequence: "Ctrl+Shift+V"; enabled: win.open; onActivated: win.pane().paste() }
    Shortcut { sequence: "Ctrl+Shift+R"; enabled: win.open; onActivated: if (!win.pane().live) win.pane().reconnect() }
    Shortcut { sequence: "Ctrl+Shift+W"; enabled: win.open; onActivated: win.closePane(win.pane()) }
    Shortcut { sequence: "Ctrl+Shift+H"; enabled: win.free || help.opened; onActivated: help.opened ? help.close() : help.open() }
    Shortcut { sequence: "Ctrl+Shift+Q"; onActivated: win.close() }

    Item {
        anchors.fill: parent
        LayoutMirroring.enabled: win.rightToLeft
        LayoutMirroring.childrenInherit: true

        RowLayout {
            anchors.fill: parent
            spacing: 0

            ColumnLayout {
                Layout.preferredWidth: 300
                Layout.maximumWidth: 300
                Layout.fillHeight: true
                spacing: 0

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
                        placeholderText: qsTr("Search hosts")
                        onTextChanged: { backend.filter = text; list.currentIndex = 0 }
                        Keys.onDownPressed: list.incrementCurrentIndex()
                        Keys.onUpPressed: list.decrementCurrentIndex()
                        Keys.onEscapePressed: if (text !== "") text = ""; else win.focusPane()
                        Keys.onReturnPressed: event => connect(event)
                        Keys.onEnterPressed: event => connect(event)
                        function connect(event) {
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
                        Layout.preferredWidth: 40
                        Layout.preferredHeight: 40
                        text: "+"
                        font.pixelSize: 22
                        focusPolicy: Qt.NoFocus
                        Accessible.name: qsTr("New host")
                        ToolTip.visible: hovered
                        ToolTip.delay: 600
                        ToolTip.text: qsTr("New host")
                        onClicked: hostDialog.edit("")
                    }
                }

                ListView {
                    id: list
                    objectName: "list"
                    Layout.fillWidth: true
                    Layout.fillHeight: true
                    Layout.leftMargin: 12
                    Layout.rightMargin: 12
                    Layout.bottomMargin: 12
                    clip: true
                    spacing: 2
                    model: backend.hosts
                    highlightMoveDuration: 0
                    ScrollBar.vertical: ScrollBar {}

                    delegate: Rectangle {
                        id: row
                        required property int index
                        required property var modelData
                        readonly property bool live: workspace.liveHosts[modelData.id] !== undefined

                        objectName: "host-" + modelData.id
                        width: ListView.view.width
                        height: 52
                        radius: Math.min(4, theme.radius)
                        color: ListView.isCurrentItem ? Qt.alpha(theme.accent, 0.22)
                             : hover.hovered ? Qt.alpha(theme.accent, 0.1) : "transparent"

                        HoverHandler { id: hover }
                        TapHandler {
                            onTapped: {
                                list.currentIndex = row.index
                                win.show(row.modelData)
                            }
                        }

                        ColumnLayout {
                            anchors.left: parent.left
                            anchors.right: editButton.left
                            anchors.leftMargin: 12
                            anchors.rightMargin: 8
                            anchors.verticalCenter: parent.verticalCenter
                            spacing: 1

                            Label {
                                Layout.fillWidth: true
                                text: row.modelData.name
                                textFormat: Text.PlainText
                                elide: Text.ElideRight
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
                            id: editButton
                            objectName: "edit-" + row.modelData.id
                            anchors.right: dot.left
                            anchors.verticalCenter: parent.verticalCenter
                            width: 36
                            height: 36
                            text: "⋯"
                            opacity: hover.hovered || row.ListView.isCurrentItem ? 1 : 0
                            focusPolicy: Qt.NoFocus
                            Accessible.name: qsTr("Edit host")
                            onClicked: {
                                list.currentIndex = row.index
                                hostDialog.edit(row.modelData.id)
                            }
                        }

                        Rectangle {
                            id: dot
                            anchors.right: parent.right
                            anchors.rightMargin: 12
                            anchors.verticalCenter: parent.verticalCenter
                            width: 8
                            height: 8
                            radius: 4
                            color: theme.accent
                            visible: row.live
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
            }

            Rectangle {
                Layout.preferredWidth: 1
                Layout.fillHeight: true
                color: Qt.alpha(win.muted, 0.4)
            }

            ColumnLayout {
                Layout.fillWidth: true
                Layout.fillHeight: true
                spacing: 0

                ListView {
                    id: tabBar
                    objectName: "tabBar"
                    Layout.fillWidth: true
                    Layout.preferredHeight: 40
                    visible: count > 0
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
                            text: win.hostName(tab.modelData.host, tab.modelData.name)
                            textFormat: Text.PlainText
                            elide: Text.ElideRight
                            color: tab.modelData.live ? theme.foreground : win.muted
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
                            onCloseRequested: win.closePane(frame)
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
                        anchors.horizontalCenter: parent.horizontalCenter
                        anchors.bottom: parent.bottom
                        anchors.bottomMargin: 16
                        width: Math.min(noticeText.implicitWidth + 32, parent.width - 32)
                        height: noticeText.height + 24
                        visible: noticeText.text !== ""
                        color: theme.background
                        border.color: theme.colors.red || theme.accent
                        radius: theme.radius
                        function show(message) { noticeText.text = message }
                        Label {
                            id: noticeText
                            anchors.centerIn: parent
                            width: Math.min(implicitWidth, area.width - 64)
                            wrapMode: Text.Wrap
                            textFormat: Text.PlainText
                        }
                        TapHandler { onTapped: noticeText.text = "" }
                    }
                }
            }
        }
    }

    HostDialog {
        id: hostDialog
        objectName: "hostDialog"
        rightToLeft: win.rightToLeft
        onClosed: win.focusPane()
        onRemoveRequested: host => win.ask(
            host.tunnels > 0 ? qsTr("Delete %1 and its %Ln tunnels? This can't be undone.", "", host.tunnels).arg(host.name)
                             : qsTr("Delete %1? This can't be undone.").arg(host.name),
            qsTr("Delete"), () => { hostDialog.close(); backend.removeHost(host.id) })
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
            if (!win.leaving && !hostDialog.opened)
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
                model: [
                    { keys: "Ctrl+Shift+F", action: qsTr("Search hosts") },
                    { keys: "Enter", action: qsTr("Connect to the selected host") },
                    { keys: "Shift+Enter", action: qsTr("Connect beside the current terminal") },
                    { keys: "Ctrl+Shift+N", action: qsTr("New host") },
                    { keys: "Ctrl+Shift+E", action: qsTr("Edit the selected host") },
                    { keys: "Ctrl+Shift+T", action: qsTr("Same host in a new tab") },
                    { keys: "Ctrl+Shift+D", action: qsTr("Split side by side") },
                    { keys: "Ctrl+Shift+S", action: qsTr("Split top and bottom") },
                    { keys: "Ctrl+Shift+←↑↓→", action: qsTr("Move between split terminals") },
                    { keys: "Ctrl+Tab", action: qsTr("Next tab (with Shift, the previous one)") },
                    { keys: "Ctrl+Shift+C", action: qsTr("Copy from the terminal") },
                    { keys: "Ctrl+Shift+V", action: qsTr("Paste into the terminal") },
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
