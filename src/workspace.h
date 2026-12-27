#pragma once

#include <QHash>
#include <QObject>
#include <QRectF>
#include <QVariantList>
#include <memory>
#include <vector>

#include "keyedmodel.h"

// The open terminals: tabs, and how each tab is split. It knows where every
// terminal goes, as fractions of the window's terminal area, and nothing about
// what runs in one beyond whether it still does.
class Workspace : public QObject {
    Q_OBJECT
    // Every terminal of every tab: id, host, name, x, y, width, height, and
    // whether it is shown (its tab is in front), focused, alone in its tab, and
    // whether it has the host's files instead of a terminal, or the traffic of
    // the tunnel whose id it has.
    Q_PROPERTY(QAbstractItemModel *panes READ panes CONSTANT)
    // The dividers of the tab in front.
    Q_PROPERTY(QAbstractItemModel *dividers READ dividers CONSTANT)
    Q_PROPERTY(QVariantList tabs READ tabs NOTIFY changed)
    Q_PROPERTY(int currentTab READ currentTab WRITE setCurrentTab NOTIFY changed)
    Q_PROPERTY(int focusedPane READ focusedPane NOTIFY changed)
    Q_PROPERTY(QString focusedHost READ focusedHost NOTIFY changed)
    Q_PROPERTY(int liveCount READ liveCount NOTIFY changed)
    // The name it was opened under.
    Q_PROPERTY(QString focusedName READ focusedName NOTIFY changed)
    // Host id to name, for the hosts with a live terminal.
    Q_PROPERTY(QVariantMap liveHosts READ liveHosts NOTIFY changed)

public:
    enum Direction { Left, Right, Up, Down };
    Q_ENUM(Direction)

    explicit Workspace(QObject *parent = nullptr) : QObject(parent) {}

    // Lets QML name the directions, after "import molo".
    static void registerType();

    QAbstractItemModel *panes() { return &m_paneModel; }
    QAbstractItemModel *dividers() { return &m_dividerModel; }
    QVariantList tabs() const;
    int currentTab() const { return m_current; }
    void setCurrentTab(int index);
    int focusedPane() const { return m_current < 0 ? 0 : m_tabs[size_t(m_current)].focused; }
    QString focusedHost() const { return m_panes.value(focusedPane()).host; }
    QString focusedName() const { return m_panes.value(focusedPane()).name; }
    int liveCount() const;
    QVariantMap liveHosts() const;

    Q_INVOKABLE void openTab(const QString &host, const QString &name);
    // Brings a terminal of the host to the front, or opens one.
    Q_INVOKABLE void show(const QString &host, const QString &name);
    // Brings the host's files to the front, or opens them in a tab.
    Q_INVOKABLE void showFiles(const QString &host, const QString &name);
    // Brings the traffic of a tunnel to the front, or opens it in a tab.
    Q_INVOKABLE void showTunnel(const QString &tunnel, const QString &name);
    // For one that is switched off or deleted.
    Q_INVOKABLE void closeTunnel(const QString &tunnel);
    // Splits the focused terminal and puts the host in the new half.
    Q_INVOKABLE void split(const QString &host, const QString &name, bool sideBySide);
    Q_INVOKABLE void closePane(int pane);
    Q_INVOKABLE void closeTab(int index);
    Q_INVOKABLE void focusPane(int pane);
    Q_INVOKABLE void moveFocus(Workspace::Direction direction);
    Q_INVOKABLE void stepTab(int by);
    Q_INVOKABLE void setRatio(int divider, double ratio);
    Q_INVOKABLE void setLive(int pane, bool live);
    // Whether files are being transferred in the tab, or with -1 in any.
    Q_INVOKABLE bool transfersIn(int tab) const;
    // Live terminals in one tab. Files count as live during a transfer.
    Q_INVOKABLE int liveIn(int tab) const;

signals:
    void changed();

private:
    struct Pane {
        int id = 0;
        QString host;
        QString name;
        bool live = true;
        bool files = false;
        // Such a pane has no host, so nothing takes it for one of the host's.
        QString tunnel = {};
    };
    // Either a terminal (pane is set) or a split of two nodes.
    struct Node {
        int id = 0;
        int pane = 0;
        bool sideBySide = true;
        double ratio = 0.5;
        std::unique_ptr<Node> first;
        std::unique_ptr<Node> second;
    };
    struct Tab {
        int id = 0;
        std::unique_ptr<Node> root;
        int focused = 0;
    };
    struct Placed {
        int pane = 0;
        QRectF area;
    };

    void open(const QString &host, const QString &name, bool files, const QString &tunnel = {});
    void bring(const QString &host, const QString &name, bool files, const QString &tunnel = {});
    std::unique_ptr<Node> leaf(const QString &host, const QString &name);
    static std::unique_ptr<Node> *find(std::unique_ptr<Node> &node, int pane);
    static bool detach(std::unique_ptr<Node> &node, int pane, int *neighbour);
    static int firstPane(const Node &node) { return node.pane ? node.pane : firstPane(*node.first); }
    static Node *divider(Node *node, int id);
    static void place(const Node &node, const QRectF &area, QList<Placed> *panes, QList<QVariantMap> *dividers);
    int tabOf(int pane) const;
    void update();

    std::vector<Tab> m_tabs;
    QHash<int, Pane> m_panes;
    int m_current = -1;
    int m_nextId = 1;
    KeyedModel m_paneModel;
    KeyedModel m_dividerModel;
};
