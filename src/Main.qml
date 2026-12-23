import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts

ApplicationWindow {
    id: win
    width: 1100
    height: 720
    minimumWidth: 640
    minimumHeight: 400
    visible: true
    title: current ? current.name + " – Molo" : "Molo"
    color: theme.background

    Material.theme: theme.light ? Material.Light : Material.Dark
    Material.accent: theme.accent
    Material.background: theme.background
    Material.foreground: theme.foreground

    readonly property bool rightToLeft: Qt.application.layoutDirection === Qt.RightToLeft
    readonly property color muted: theme.colors.muted || theme.foreground

    // The host in the terminal, connected or just disconnected.
    property var current: null
    readonly property bool connected: pane.item !== null && pane.item.running
    // What a question about hanging up was asked for.
    property var pending: null
    property bool leaving: false

    function connectTo(host) {
        if (connected && current.id === host.id) {
            pane.item.focusTerminal()
            return
        }
        hangUpThen(() => {
            pane.active = false
            current = host
            pane.active = true
        })
    }

    function disconnect() {
        pane.active = false
        current = null
        search.forceActiveFocus()
    }

    // Runs the action, after asking when it would cut a live connection.
    function hangUpThen(action) {
        if (!connected) {
            action()
            return
        }
        pending = action
        confirm.open()
    }

    onClosing: close => {
        if (connected && !leaving) {
            close.accepted = false
            hangUpThen(() => { leaving = true; win.close() })
        }
    }

    // The terminal needs the bare keys and Ctrl with a letter, so everything
    // here is on Ctrl+Shift.
    Shortcut { sequence: "Ctrl+Shift+F"; onActivated: { search.forceActiveFocus(); search.selectAll() } }
    Shortcut { sequence: "Ctrl+Shift+C"; enabled: pane.item !== null; onActivated: pane.item.copy() }
    Shortcut { sequence: "Ctrl+Shift+V"; enabled: pane.item !== null; onActivated: pane.item.paste() }
    Shortcut { sequence: "Ctrl+Shift+R"; enabled: win.current !== null && !win.connected; onActivated: win.connectTo(win.current) }
    Shortcut { sequence: "Ctrl+Shift+W"; enabled: win.current !== null; onActivated: win.hangUpThen(win.disconnect) }
    Shortcut { sequence: "Ctrl+Shift+H"; onActivated: help.opened ? help.close() : help.open() }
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

                TextField {
                    id: search
                    objectName: "search"
                    Layout.fillWidth: true
                    Layout.margins: 12
                    Layout.preferredHeight: 44
                    focus: true
                    placeholderText: qsTr("Search hosts")
                    onTextChanged: { backend.filter = text; list.currentIndex = 0 }
                    Keys.onDownPressed: list.incrementCurrentIndex()
                    Keys.onUpPressed: list.decrementCurrentIndex()
                    Keys.onEscapePressed: text = ""
                    onAccepted: if (list.currentItem) win.connectTo(list.currentItem.modelData)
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
                        readonly property bool live: win.connected && win.current.id === modelData.id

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
                                win.connectTo(row.modelData)
                            }
                        }

                        ColumnLayout {
                            anchors.left: parent.left
                            anchors.right: dot.left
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
                            : backend.hostCount === 0 ? qsTr("No hosts yet. Import them in a terminal: %1").arg("molo import <export>")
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

                Item {
                    Layout.fillWidth: true
                    Layout.fillHeight: true

                    Label {
                        anchors.centerIn: parent
                        width: Math.min(implicitWidth, parent.width - 48)
                        horizontalAlignment: Text.AlignHCenter
                        wrapMode: Text.Wrap
                        visible: win.current === null && backend.hostCount > 0
                        color: win.muted
                        text: qsTr("Pick a host and press Enter")
                    }

                    Loader {
                        id: pane
                        objectName: "pane"
                        anchors.fill: parent
                        active: false
                        sourceComponent: TerminalPane {
                            hostId: win.current.id
                            onEnded: reconnect.forceActiveFocus()
                        }
                    }
                }

                // Under the terminal, so what ssh said last stays readable.
                Rectangle {
                    objectName: "ended"
                    Layout.fillWidth: true
                    Layout.preferredHeight: 56
                    visible: win.current !== null && !win.connected
                    color: Qt.alpha(theme.accent, 0.12)

                    RowLayout {
                        anchors.fill: parent
                        anchors.leftMargin: 16
                        anchors.rightMargin: 12
                        spacing: 8

                        Label {
                            Layout.fillWidth: true
                            text: qsTr("Disconnected")
                            elide: Text.ElideRight
                        }
                        Button {
                            text: qsTr("Close")
                            flat: true
                            Material.roundedScale: theme.radius
                            onClicked: win.disconnect()
                        }
                        AccentButton {
                            id: reconnect
                            text: qsTr("Connect again")
                            onClicked: win.connectTo(win.current)
                        }
                    }
                }
            }
        }
    }

    // Dismissing it keeps the connection.
    Popup {
        id: confirm
        objectName: "confirm"
        anchors.centerIn: Overlay.overlay
        modal: true
        focus: true
        padding: 24
        onOpened: hangUp.forceActiveFocus()
        onClosed: {
            win.pending = null
            if (win.connected && !win.leaving)
                pane.item.focusTerminal()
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
                text: win.current ? qsTr("Disconnect from %1? Whatever is running in the terminal ends.").arg(win.current.name) : ""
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
                    text: qsTr("Disconnect")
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
        onClosed: if (win.connected) pane.item.focusTerminal()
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
                    { keys: "Ctrl+Shift+C", action: qsTr("Copy from the terminal") },
                    { keys: "Ctrl+Shift+V", action: qsTr("Paste into the terminal") },
                    { keys: "Ctrl+Shift+R", action: qsTr("Connect again") },
                    { keys: "Ctrl+Shift+W", action: qsTr("Disconnect") },
                    { keys: "Ctrl+Shift+H", action: qsTr("Show or hide the shortcuts") },
                    { keys: "Ctrl+Shift+Q", action: qsTr("Quit") }
                ]
                delegate: RowLayout {
                    required property var modelData
                    spacing: 24

                    Label {
                        Layout.preferredWidth: 120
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
