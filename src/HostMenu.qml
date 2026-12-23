import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material

// Under the right button on a host: which folder it goes to.
Menu {
    id: hostMenu

    property var host: ({ id: "", name: "", folder: "" })
    property bool rightToLeft: false

    signal connectRequested(var host)
    signal filesRequested(var host)
    signal editRequested(var host)
    signal newFolderRequested(var host)

    function show(host) { hostMenu.host = host; popup() }

    width: 260
    Material.roundedScale: theme.radius
    background: Rectangle {
        color: theme.background
        border.color: Qt.alpha(theme.foreground, 0.3)
        radius: theme.radius
    }

    component Act: MenuItem {
        implicitHeight: 38
        LayoutMirroring.enabled: hostMenu.rightToLeft
        LayoutMirroring.childrenInherit: true
    }

    Act { text: qsTr("Connect"); onTriggered: hostMenu.connectRequested(hostMenu.host) }
    Act { text: qsTr("Files"); onTriggered: hostMenu.filesRequested(hostMenu.host) }
    Act { text: qsTr("Edit host"); onTriggered: hostMenu.editRequested(hostMenu.host) }
    MenuSeparator {}
    Menu {
        id: folders
        objectName: "foldersMenu"
        title: qsTr("Move to folder")
        width: 240
        Material.roundedScale: theme.radius
        background: Rectangle {
            color: theme.background
            border.color: Qt.alpha(theme.foreground, 0.3)
            radius: theme.radius
        }
        Instantiator {
            model: backend.folders
            delegate: Act {
                required property string modelData
                objectName: "into-" + modelData
                // Without an access key: an & in a name is part of it.
                text: modelData.replace(/&/g, "&&")
                enabled: modelData !== hostMenu.host.folder
                onTriggered: backend.moveHost(hostMenu.host.id, modelData)
            }
            onObjectAdded: (index, object) => folders.insertItem(index, object)
            onObjectRemoved: (index, object) => folders.removeItem(object)
        }
        Act { objectName: "newFolder"; text: qsTr("New folder…"); onTriggered: hostMenu.newFolderRequested(hostMenu.host) }
    }
    Act {
        objectName: "outOfFolder"
        text: qsTr("Take out of the folder")
        enabled: hostMenu.host.folder !== ""
        onTriggered: backend.moveHost(hostMenu.host.id, "")
    }
}
