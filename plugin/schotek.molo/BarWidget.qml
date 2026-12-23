import QtQuick
import Quickshell
import Quickshell.Io
import qs.Commons
import qs.Commons as Commons
import qs.Ui

// Molo's hosts and tunnels. The icon counts the tunnels that are on; the panel
// under it searches both, connects to a host in Molo's window and switches
// tunnels.
//
// "molo watch" prints everything as a line of JSON whenever something changes,
// so nothing here polls. Tunnels run as systemd services, whatever becomes of
// this widget or the window.
BarWidget {
  id: root
  moduleName: "schotek.molo"
  implicitWidth: button.implicitWidth
  implicitHeight: button.implicitHeight

  // The package puts molo in /usr/bin, a build of one's own in ~/.local/bin,
  // which the shell's PATH may lack. The latter wins.
  property var program: ["env", "PATH=" + Quickshell.env("HOME") + "/.local/bin:" + (Quickshell.env("PATH") || "/usr/bin"), "molo"]

  property var hosts: []
  property var tunnels: []
  property string problem: ""
  property string query: ""
  // The row the arrows are on, or -1.
  property int current: -1

  readonly property int runningCount: tunnels.filter(function(t) { return t.state === "running" }).length
  readonly property bool anyFailed: tunnels.some(function(t) { return t.state === "failed" })

  property bool popupOpen: false
  function close() { popupOpen = false }
  onPopupOpenChanged: if (popupOpen) { query = ""; current = -1; problem = "" }

  Translations { id: strings; directory: Qt.resolvedUrl("i18n") }

  // --- what Molo says -------------------------------------------------------

  // Names come from the user's own list, but errors also from servers. All of
  // it is shown as plain text only.
  function plain(text, max) {
    return String(text === undefined || text === null ? "" : text).replace(/[\x00-\x1f\x7f]/g, " ").trim().slice(0, max || 160)
  }
  // Goes into a command, so only what Molo makes ids of.
  function validId(id) { return typeof id === "string" && /^[A-Za-z0-9-]{1,64}$/.test(id) }

  function ingest(line) {
    if (line.length > 1048576) return
    try {
      var data = JSON.parse(line)
      var list = Array.isArray(data.hosts) ? data.hosts.slice(0, 1000) : []
      root.hosts = list.filter(function(h) { return h && root.validId(h.id) }).map(function(h) {
        return { id: h.id, name: root.plain(h.name), detail: root.plain(h.detail) }
      })
      list = Array.isArray(data.tunnels) ? data.tunnels.slice(0, 1000) : []
      root.tunnels = list.filter(function(t) { return t && root.validId(t.id) }).map(function(t) {
        return {
          id: t.id, name: root.plain(t.name), from: root.plain(t.from), to: root.plain(t.to), via: root.plain(t.via),
          state: ["running", "starting", "retrying", "failed"].indexOf(t.state) >= 0 ? t.state : "stopped",
          error: root.plain(t.error, 300), unverified: t.unverified === true
        }
      })
      restart.interval = 2500
    } catch (error) {
      console.warn("schotek.molo: unreadable line from molo watch")
    }
  }

  Process {
    id: watcher
    command: root.program.concat(["watch"])
    running: true
    stdout: SplitParser { onRead: function(data) { root.ingest(data) } }
    onExited: function(exitCode) {
      root.tunnels = []
      restart.start()
    }
  }
  // An update replaces the program. Without one, it tries ever less often.
  Timer {
    id: restart
    interval: 2500
    onTriggered: {
      interval = Math.min(interval * 2, 300000)
      watcher.running = true
    }
  }

  // --- what it is asked -----------------------------------------------------

  // One at a time is plenty; the state of a tunnel shows by itself.
  Process {
    id: job
    property string said: ""
    stderr: SplitParser { onRead: function(data) { job.said = root.plain(String(data).replace(/^molo: /, ""), 300) } }
    onExited: function(exitCode) { root.problem = exitCode === 0 ? "" : (job.said || strings.t("failed")) }
  }

  function isOn(state) { return state === "running" || state === "starting" || state === "retrying" }

  function toggle(tunnel) {
    if (job.running) return
    var on = root.isOn(tunnel.state)
    job.said = ""
    job.command = root.program.concat(["tunnel", on ? "stop" : "start", tunnel.id])
    job.running = true
  }

  // Starts the window, or uses the one that is open.
  function openHost(id) {
    root.close()
    Util.execArgv(["uwsm-app", "--"].concat(root.program, ["open"], id ? [id] : []))
  }

  function activate(row) {
    if (!row) return
    if (row.kind === "host") root.openHost(row.item.id)
    else root.toggle(row.item)
  }

  // --- the list -------------------------------------------------------------

  // The combining accents, which NFD splits off their letters.
  readonly property var accents: new RegExp("[" + String.fromCharCode(768) + "-" + String.fromCharCode(879) + "]", "g")
  function folded(text) { return String(text).normalize("NFD").replace(accents, "").toLowerCase() }
  readonly property var words: folded(query).split(/\s+/).filter(function(w) { return w !== "" })
  function matches(text) {
    var plainText = folded(text)
    return words.every(function(w) { return plainText.indexOf(w) >= 0 })
  }

  // Built only while the panel shows it.
  readonly property var rows: {
    if (!popupOpen) return []
    var out = []
    for (var i = 0; i < tunnels.length; i++) {
      var t = tunnels[i]
      if (matches(t.name + " " + t.from + " " + t.to + " " + t.via)) out.push({ kind: "tunnel", item: t })
    }
    for (var j = 0; j < hosts.length; j++)
      if (matches(hosts[j].name + " " + hosts[j].detail)) out.push({ kind: "host", item: hosts[j] })
    return out
  }
  readonly property int row: Math.min(current, rows.length - 1)
  // Without the arrows, Enter takes the first match of what is typed.
  function enter() { root.activate(root.rows[root.row >= 0 ? root.row : words.length > 0 ? 0 : -1]) }
  function follow() { if (root.row >= 0) list.positionViewAtIndex(root.row, ListView.Contain) }

  WidgetButton {
    id: button
    anchors.fill: parent
    bar: root.bar
    text: root.runningCount > 0 ? "\u{F183D} " + Commons.I18n.formatNumber(root.runningCount) : "\u{F183D}"
    active: root.anyFailed
    tooltipText: root.runningCount > 0
      ? strings.tn("tooltip.running", root.runningCount).arg(Commons.I18n.formatNumber(root.runningCount)) : strings.t("tooltip")
    onPressed: function(mouseButton) {
      if (mouseButton === Qt.RightButton) root.openHost("")
      else root.popupOpen = !root.popupOpen
    }
  }

  component Caption: Text {
    textFormat: Text.PlainText
    color: Commons.Color.popups.text
    opacity: 0.65
    font.family: Style.font.family
    font.pixelSize: Style.font.caption
    elide: Text.ElideRight
  }

  KeyboardPanel {
    id: panel
    anchorItem: root
    bar: root.bar
    owner: root
    open: root.popupOpen
    focusTarget: search
    contentWidth: panel.fittedContentWidth(Style.space(340))
    contentHeight: panel.fittedContentHeight(column.implicitHeight)

    Column {
      id: column
      width: parent.width
      spacing: Style.space(8)

      TextField {
        id: search
        width: parent.width
        foreground: Commons.Color.popups.text
        placeholderText: strings.t("search")
        text: root.query
        onTextEdited: { root.query = text; root.current = -1 }
        Keys.onDownPressed: { root.current = Math.min(root.rows.length - 1, root.row + 1); root.follow() }
        Keys.onUpPressed: { root.current = Math.min(root.rows.length - 1, Math.max(0, root.row - 1)); root.follow() }
        Keys.onReturnPressed: root.enter()
        Keys.onEnterPressed: root.enter()
        Keys.onEscapePressed: root.close()
      }

      Text {
        width: parent.width
        visible: root.problem !== ""
        textFormat: Text.PlainText
        text: root.problem
        wrapMode: Text.Wrap
        color: Commons.Color.urgent
        font.family: Style.font.family
        font.pixelSize: Style.font.caption
      }

      ListView {
        id: list
        width: parent.width
        height: Math.min(contentHeight, Style.space(420))
        clip: true
        model: root.rows
        spacing: Style.space(2)
        boundsBehavior: Flickable.StopAtBounds
        // A tunnel that changes state makes the list anew, from the top.
        onModelChanged: Qt.callLater(root.follow)

        delegate: Column {
          id: entry
          required property int index
          required property var modelData
          readonly property var item: modelData.item
          readonly property bool tunnel: modelData.kind === "tunnel"
          readonly property bool on: tunnel && root.isOn(item.state)
          width: ListView.view.width

          Caption {
            visible: entry.index === 0 || (root.rows[entry.index - 1] || entry.modelData).kind !== entry.modelData.kind
            topPadding: entry.index === 0 ? 0 : Style.space(8)
            bottomPadding: Style.space(4)
            text: entry.tunnel ? strings.t("tunnels") : strings.t("hosts")
            font.bold: true
          }

          Rectangle {
            width: parent.width
            height: Math.max(info.implicitHeight, Style.space(18)) + Style.space(10)
            radius: Style.cornerRadius
            color: entry.index === root.row || mouse.containsMouse
              ? Style.selectionFillFor(Commons.Color.popups.text, Commons.Color.accent) : "transparent"

            MouseArea {
              id: mouse
              anchors.fill: parent
              hoverEnabled: true
              cursorShape: Qt.PointingHandCursor
              onClicked: root.activate(entry.modelData)
            }

            Column {
              id: info
              anchors.left: parent.left
              anchors.right: lamp.visible ? lamp.left : parent.right
              anchors.leftMargin: Style.space(8)
              anchors.rightMargin: Style.space(8)
              anchors.verticalCenter: parent.verticalCenter
              spacing: Style.space(1)

              Text {
                width: parent.width
                textFormat: Text.PlainText
                text: entry.item.name
                color: Commons.Color.popups.text
                font.family: Style.font.family
                font.pixelSize: Style.font.body
                elide: Text.ElideRight
              }
              Caption {
                width: parent.width
                text: !entry.tunnel ? entry.item.detail
                  : entry.item.state === "starting" ? strings.t("connecting")
                  : entry.item.state === "retrying" ? strings.t("retrying")
                  : entry.item.unverified && !entry.on ? strings.t("unverified")
                  : entry.item.from + " → " + entry.item.to
              }
              Caption {
                width: parent.width
                visible: entry.tunnel && entry.item.state === "failed"
                text: entry.tunnel ? (entry.item.error || strings.t("failed")) : ""
                color: Commons.Color.urgent
                opacity: 1
                wrapMode: Text.Wrap
                maximumLineCount: 3
              }
            }

            ToggleSwitch {
              id: lamp
              visible: entry.tunnel
              anchors.right: parent.right
              anchors.rightMargin: Style.space(8)
              anchors.verticalCenter: parent.verticalCenter
              trackHeight: Style.space(16)
              interactive: false
              foreground: Commons.Color.popups.text
              checked: entry.on
              busy: entry.tunnel && (entry.item.state === "starting" || entry.item.state === "retrying")
            }
          }
        }
      }

      Caption {
        width: parent.width
        visible: root.rows.length === 0
        horizontalAlignment: Text.AlignHCenter
        text: root.hosts.length === 0 && root.tunnels.length === 0 ? strings.t("empty") : strings.t("none")
      }

      Button {
        text: strings.t("open")
        fontSize: Style.font.caption
        foreground: Commons.Color.popups.text
        onClicked: root.openHost("")
      }
    }
  }
}
