import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts

// One side of the file manager: a folder, its path and what is picked in it.
FocusScope {
    id: panel

    // A LocalFolder or a FileBrowser.
    required property var folder
    required property string title
    required property var shell
    // Whether this is the side that commands go to.
    required property bool active
    // Asks before deleting, in words that fit the side.
    required property var removeQuestion
    property string removeButton: qsTr("Delete")

    signal copyRequested()
    signal switchRequested()
    signal terminalRequested()

    // Names picked out with Space, Insert or Ctrl; without any, the current row
    // counts.
    property var marked: ({})
    property string lastPath: ""
    property string lastName: ""
    readonly property var current: list.currentIndex >= 0 && list.currentIndex < folder.entries.length
                                   ? folder.entries[list.currentIndex] : null
    readonly property var picked: {
        const names = folder.entries.filter(entry => entry.usable && marked[entry.name]).map(entry => entry.name)
        return names.length > 0 ? names : current && current.usable ? [current.name] : []
    }
    readonly property bool ready: !folder.busy && folder.path !== ""

    function takeFocus() { list.forceActiveFocus() }
    function refresh() { if (!folder.busy) folder.refresh() }
    function mark(name) {
        const next = Object.assign({}, marked)
        if (next[name])
            delete next[name]
        else
            next[name] = true
        marked = next
    }
    function enter(entry) {
        if (!ready || !entry)
            return
        if (entry.up)
            folder.up()
        else if (entry.folder && entry.usable)
            folder.enter(entry.name)
    }
    function makeFolder() {
        if (ready)
            shell.askName(qsTr("New folder"), "", qsTr("Create"), name => folder.makeFolder(name))
    }
    function rename() {
        const entry = current
        if (ready && entry && entry.usable)
            shell.askName(qsTr("Rename"), entry.name, qsTr("Rename"), name => folder.rename(entry.name, name))
    }
    // A file only: a folder is looked at by opening it.
    readonly property bool viewable: ready && current !== null && current.usable && !current.folder
    function view() {
        if (viewable)
            folder.view(current.name)
    }
    function remove() {
        const names = picked
        if (ready && names.length > 0)
            shell.ask(removeQuestion(names, folder.entries.find(entry => entry.name === names[0])), removeButton,
                      () => folder.remove(names))
    }

    Connections {
        target: panel.folder
        function onOpened(select) {
            const same = panel.folder.path === panel.lastPath
            const name = select !== "" ? select : same ? panel.lastName : ""
            if (!same)
                panel.marked = {}
            panel.lastPath = panel.folder.path
            const index = panel.folder.entries.findIndex(entry => entry.name === name)
            list.currentIndex = Math.max(0, index)
            list.positionViewAtIndex(list.currentIndex, ListView.Contain)
            pathField.text = panel.folder.path
        }
    }

    ColumnLayout {
        anchors.fill: parent
        spacing: 8

        RowLayout {
            Layout.fillWidth: true
            Layout.preferredHeight: 24
            spacing: 8
            Label {
                Layout.fillWidth: true
                text: panel.title
                textFormat: Text.PlainText
                elide: Text.ElideRight
                font.bold: true
                color: panel.active ? theme.foreground : panel.shell.muted
            }
            BusyIndicator {
                Layout.preferredWidth: 24
                Layout.preferredHeight: 24
                padding: 0
                running: panel.folder.busy
                opacity: running ? 1 : 0
            }
        }
        // Says which side the keys and buttons work on.
        Rectangle {
            Layout.fillWidth: true
            Layout.preferredHeight: 2
            color: panel.active ? theme.accent : Qt.alpha(theme.foreground, 0.15)
        }

        TextField {
            id: pathField
            objectName: "path"
            Layout.fillWidth: true
            Layout.preferredHeight: 40
            Layout.topMargin: 6
            placeholderText: qsTr("Folder")
            // A path reads left to right in every language.
            LayoutMirroring.enabled: false
            onAccepted: if (!panel.folder.busy) { panel.folder.open(text); list.forceActiveFocus() }
            Keys.onEscapePressed: { text = panel.folder.path; list.forceActiveFocus() }
            Keys.onTabPressed: panel.switchRequested()
        }

        ColumnLayout {
            Layout.fillWidth: true
            visible: panel.folder.error !== ""
            spacing: 0
            Label {
                objectName: "filesError"
                Layout.fillWidth: true
                text: panel.folder.error
                textFormat: Text.PlainText
                wrapMode: Text.Wrap
                color: theme.colors.red || theme.accent
            }
            // A new server or a one-time code needs someone to answer.
            Flow {
                Layout.fillWidth: true
                visible: panel.folder.path === ""
                Button {
                    text: qsTr("Connect in a terminal")
                    flat: true
                    Material.roundedScale: theme.radius
                    onClicked: panel.terminalRequested()
                }
                Button {
                    text: qsTr("Try again")
                    flat: true
                    Material.roundedScale: theme.radius
                    onClicked: panel.refresh()
                }
            }
        }

        ListView {
            id: list
            objectName: "files"
            Layout.fillWidth: true
            Layout.fillHeight: true
            focus: true
            clip: true
            model: panel.folder.entries
            highlightMoveDuration: 0
            ScrollBar.vertical: ScrollBar {}
            onCurrentIndexChanged: if (panel.current && panel.folder.path === panel.lastPath) panel.lastName = panel.current.name

            Keys.onPressed: event => {
                if (event.modifiers & (Qt.ControlModifier | Qt.AltModifier | Qt.MetaModifier)) {
                    if (event.modifiers === Qt.ControlModifier && event.key === Qt.Key_R) {
                        panel.refresh()
                        event.accepted = true
                    }
                    return
                }
                event.accepted = true
                switch (event.key) {
                case Qt.Key_Tab:
                case Qt.Key_Backtab: panel.switchRequested(); break
                case Qt.Key_Return:
                case Qt.Key_Enter: panel.enter(panel.current); break
                case Qt.Key_Backspace: if (panel.ready) panel.folder.up(); break
                case Qt.Key_Space:
                case Qt.Key_Insert:
                    if (panel.current && panel.current.usable)
                        panel.mark(panel.current.name)
                    list.incrementCurrentIndex()
                    break
                case Qt.Key_Escape: panel.marked = {}; break
                case Qt.Key_Home: list.currentIndex = 0; break
                case Qt.Key_End: list.currentIndex = list.count - 1; break
                case Qt.Key_PageDown: list.currentIndex = Math.min(list.count - 1, list.currentIndex + 10); break
                case Qt.Key_PageUp: list.currentIndex = Math.max(0, list.currentIndex - 10); break
                case Qt.Key_F2: panel.rename(); break
                case Qt.Key_F3: panel.view(); break
                case Qt.Key_F5: panel.copyRequested(); break
                case Qt.Key_F7: panel.makeFolder(); break
                case Qt.Key_F8:
                case Qt.Key_Delete: panel.remove(); break
                case Qt.Key_Slash: pathField.forceActiveFocus(); pathField.selectAll(); break
                default: event.accepted = false
                }
            }

            delegate: Rectangle {
                id: row
                required property int index
                required property var modelData
                readonly property bool marked: panel.marked[modelData.name] === true

                objectName: "file-" + modelData.name
                width: ListView.view.width
                height: 32
                radius: Math.min(4, theme.radius)
                color: ListView.isCurrentItem ? Qt.alpha(theme.accent, panel.active ? 0.22 : 0.08)
                     : row.marked || fileHover.hovered ? Qt.alpha(theme.accent, 0.08) : "transparent"

                HoverHandler { id: fileHover }
                TapHandler {
                    acceptedModifiers: Qt.NoModifier
                    onTapped: { list.forceActiveFocus(); list.currentIndex = row.index }
                    onDoubleTapped: panel.enter(row.modelData)
                }
                TapHandler {
                    acceptedModifiers: Qt.ControlModifier
                    onTapped: {
                        list.forceActiveFocus()
                        list.currentIndex = row.index
                        if (row.modelData.usable)
                            panel.mark(row.modelData.name)
                    }
                }

                Rectangle {
                    anchors.left: parent.left
                    width: 4
                    height: parent.height
                    visible: row.marked
                    color: theme.accent
                }
                RowLayout {
                    anchors.fill: parent
                    anchors.leftMargin: 12
                    anchors.rightMargin: 16
                    spacing: 16
                    Label {
                        Layout.fillWidth: true
                        text: row.modelData.name + (row.modelData.folder && !row.modelData.up ? "/" : "") + (row.modelData.link ? " →" : "")
                        textFormat: Text.PlainText
                        elide: Text.ElideMiddle
                        font.bold: row.modelData.folder
                        color: row.modelData.usable || row.modelData.up ? theme.foreground : panel.shell.muted
                    }
                    Label {
                        visible: !row.modelData.folder && row.width > 260
                        text: panel.shell.size(row.modelData.size)
                        font.pixelSize: 12
                        color: panel.shell.muted
                    }
                    Label {
                        Layout.preferredWidth: 110
                        visible: !row.modelData.up && row.width > 400
                        horizontalAlignment: Text.AlignRight
                        text: translator.language, row.modelData.modified.toLocaleString(Qt.locale(), Locale.ShortFormat)
                        font.pixelSize: 12
                        color: panel.shell.muted
                    }
                }
            }


            Connecting {
                objectName: "connecting"
                anchors.fill: parent
                hostName: panel.title
                phase: panel.folder.phase
                active: panel.folder.path === "" && panel.folder.busy
            }
        }
    }
}
