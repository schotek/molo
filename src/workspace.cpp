#include "workspace.h"

#include <QtQml>
#include <algorithm>

void Workspace::registerType() {
    qmlRegisterUncreatableType<Workspace>("molo", 1, 0, "Workspace", "the window has one already");
}

std::unique_ptr<Workspace::Node> Workspace::leaf(const QString &host, const QString &name) {
    auto node = std::make_unique<Node>();
    node->pane = m_nextId++;
    m_panes.insert(node->pane, Pane{node->pane, host, name, true});
    return node;
}

std::unique_ptr<Workspace::Node> *Workspace::find(std::unique_ptr<Node> &node, int pane) {
    if (node->pane)
        return node->pane == pane ? &node : nullptr;
    auto *found = find(node->first, pane);
    return found ? found : find(node->second, pane);
}

// Takes the pane out of a split, whose other half then fills the space.
bool Workspace::detach(std::unique_ptr<Node> &node, int pane, int *neighbour) {
    if (node->pane)
        return false;
    for (auto *half : {&node->first, &node->second}) {
        if ((*half)->pane == pane) {
            std::unique_ptr<Node> rest = std::move(half == &node->first ? node->second : node->first);
            *neighbour = firstPane(*rest);
            node = std::move(rest);
            return true;
        }
    }
    return detach(node->first, pane, neighbour) || detach(node->second, pane, neighbour);
}

Workspace::Node *Workspace::divider(Node *node, int id) {
    if (node->pane)
        return nullptr;
    if (node->id == id)
        return node;
    auto *found = divider(node->first.get(), id);
    return found ? found : divider(node->second.get(), id);
}

void Workspace::place(const Node &node, const QRectF &area, QList<Placed> *panes, QList<QVariantMap> *dividers) {
    if (node.pane) {
        *panes << Placed{node.pane, area};
        return;
    }
    QRectF first = area, second = area;
    if (node.sideBySide) {
        first.setWidth(area.width() * node.ratio);
        second.setLeft(first.right());
    } else {
        first.setHeight(area.height() * node.ratio);
        second.setTop(first.bottom());
    }
    if (dividers)
        *dividers << QVariantMap{{"id", node.id}, {"sideBySide", node.sideBySide}, {"ratio", node.ratio},
                                 {"x", area.x()}, {"y", area.y()}, {"width", area.width()}, {"height", area.height()}};
    place(*node.first, first, panes, dividers);
    place(*node.second, second, panes, dividers);
}

int Workspace::tabOf(int pane) const {
    for (size_t i = 0; i < m_tabs.size(); ++i) {
        QList<Placed> placed;
        place(*m_tabs[i].root, {0, 0, 1, 1}, &placed, nullptr);
        for (const Placed &p : placed)
            if (p.pane == pane)
                return int(i);
    }
    return -1;
}

void Workspace::update() {
    QList<QVariantMap> panes, dividers;
    for (size_t i = 0; i < m_tabs.size(); ++i) {
        const bool shown = int(i) == m_current;
        QList<Placed> placed;
        place(*m_tabs[i].root, {0, 0, 1, 1}, &placed, shown ? &dividers : nullptr);
        for (const Placed &p : placed) {
            const Pane &pane = m_panes[p.pane];
            panes << QVariantMap{{"id", p.pane}, {"host", pane.host}, {"name", pane.name},
                                 {"x", p.area.x()}, {"y", p.area.y()}, {"width", p.area.width()}, {"height", p.area.height()},
                                 {"shown", shown}, {"focused", shown && p.pane == m_tabs[i].focused},
                                 {"alone", placed.size() == 1}, {"files", pane.files}, {"tunnel", pane.tunnel}};
        }
    }
    // The properties are read while the models change, so tell of them last.
    m_paneModel.sync(panes);
    m_dividerModel.sync(dividers);
    emit changed();
}

QVariantList Workspace::tabs() const {
    QVariantList list;
    for (size_t i = 0; i < m_tabs.size(); ++i) {
        const Pane pane = m_panes.value(m_tabs[i].focused);
        list << QVariantMap{{"id", m_tabs[i].id}, {"host", pane.host}, {"name", pane.name}, {"live", liveIn(int(i)) > 0}, {"files", pane.files}, {"tunnel", pane.tunnel}};
    }
    return list;
}

void Workspace::setCurrentTab(int index) {
    if (index < 0 || index >= int(m_tabs.size()) || index == m_current)
        return;
    m_current = index;
    update();
}

int Workspace::liveCount() const {
    return int(std::count_if(m_panes.begin(), m_panes.end(), [](const Pane &pane) { return pane.live; }));
}

int Workspace::liveIn(int tab) const {
    if (tab < 0 || tab >= int(m_tabs.size()))
        return 0;
    QList<Placed> placed;
    place(*m_tabs[size_t(tab)].root, {0, 0, 1, 1}, &placed, nullptr);
    return int(std::count_if(placed.begin(), placed.end(), [&](const Placed &p) { return m_panes[p.pane].live; }));
}

QVariantMap Workspace::liveHosts() const {
    QVariantMap hosts;
    for (const Pane &pane : m_panes)
        if (pane.live && !pane.files)
            hosts.insert(pane.host, pane.name);
    return hosts;
}

void Workspace::openTab(const QString &host, const QString &name) { open(host, name, false); }

void Workspace::open(const QString &host, const QString &name, bool files, const QString &tunnel) {
    Tab tab;
    tab.id = m_nextId++;
    tab.root = leaf(host, name);
    tab.focused = tab.root->pane;
    m_panes[tab.focused].files = files;
    m_panes[tab.focused].tunnel = tunnel;
    m_panes[tab.focused].live = !files && tunnel.isEmpty();
    m_tabs.push_back(std::move(tab));
    m_current = int(m_tabs.size()) - 1;
    update();
}

void Workspace::show(const QString &host, const QString &name) { bring(host, name, false); }
void Workspace::showFiles(const QString &host, const QString &name) { bring(host, name, true); }
void Workspace::showTunnel(const QString &tunnel, const QString &name) { bring({}, name, false, tunnel); }

void Workspace::closeTunnel(const QString &tunnel) {
    const QList<int> ids = m_panes.keys();
    for (const int id : ids)
        if (!tunnel.isEmpty() && m_panes.value(id).tunnel == tunnel)
            closePane(id);
}

bool Workspace::transfersIn(int tab) const {
    return std::any_of(m_panes.begin(), m_panes.end(), [&](const Pane &pane) {
        return pane.files && pane.live && (tab < 0 || tabOf(pane.id) == tab);
    });
}

void Workspace::bring(const QString &host, const QString &name, bool files, const QString &tunnel) {
    const auto wanted = [&](const Pane &pane) { return pane.host == host && pane.files == files && pane.tunnel == tunnel; };
    // The focused one first, then the lowest id, so it is always the same one.
    if (m_current >= 0 && wanted(m_panes[focusedPane()]))
        return;
    QList<int> ids = m_panes.keys();
    std::sort(ids.begin(), ids.end());
    for (const int id : ids) {
        if (wanted(m_panes[id])) {
            focusPane(id);
            return;
        }
    }
    open(host, name, files, tunnel);
}

void Workspace::split(const QString &host, const QString &name, bool sideBySide) {
    if (m_current < 0) {
        openTab(host, name);
        return;
    }
    Tab &tab = m_tabs[size_t(m_current)];
    auto *spot = find(tab.root, tab.focused);
    auto node = std::make_unique<Node>();
    node->id = m_nextId++;
    node->sideBySide = sideBySide;
    node->first = std::move(*spot);
    node->second = leaf(host, name);
    tab.focused = node->second->pane;
    *spot = std::move(node);
    update();
}

void Workspace::closePane(int pane) {
    const int index = tabOf(pane);
    if (index < 0)
        return;
    Tab &tab = m_tabs[size_t(index)];
    if (tab.root->pane == pane) {
        closeTab(index);
        return;
    }
    int neighbour = 0;
    detach(tab.root, pane, &neighbour);
    m_panes.remove(pane);
    if (tab.focused == pane)
        tab.focused = neighbour;
    update();
}

void Workspace::closeTab(int index) {
    if (index < 0 || index >= int(m_tabs.size()))
        return;
    QList<Placed> placed;
    place(*m_tabs[size_t(index)].root, {0, 0, 1, 1}, &placed, nullptr);
    for (const Placed &p : placed)
        m_panes.remove(p.pane);
    m_tabs.erase(m_tabs.begin() + index);
    if (index < m_current || m_current == int(m_tabs.size()))
        --m_current;
    update();
}

void Workspace::focusPane(int pane) {
    const int index = tabOf(pane);
    if (index < 0 || (index == m_current && focusedPane() == pane))
        return;
    m_tabs[size_t(index)].focused = pane;
    m_current = index;
    update();
}

void Workspace::moveFocus(Direction direction) {
    if (m_current < 0)
        return;
    QList<Placed> placed;
    place(*m_tabs[size_t(m_current)].root, {0, 0, 1, 1}, &placed, nullptr);
    QRectF from;
    for (const Placed &p : placed)
        if (p.pane == focusedPane())
            from = p.area;

    // The nearest terminal that way which shares some of the edge, and of
    // those the one that shares the most.
    constexpr double slack = 1e-6;
    int best = 0;
    double bestDistance = 2, bestShared = 0;
    for (const Placed &p : placed) {
        const QRectF to = p.area;
        const double distance = direction == Left ? from.left() - to.right() : direction == Right ? to.left() - from.right()
                              : direction == Up   ? from.top() - to.bottom() : to.top() - from.bottom();
        const double shared = direction == Left || direction == Right
                                  ? std::min(from.bottom(), to.bottom()) - std::max(from.top(), to.top())
                                  : std::min(from.right(), to.right()) - std::max(from.left(), to.left());
        if (p.pane == focusedPane() || distance < -slack || shared <= slack)
            continue;
        if (distance < bestDistance - slack || (distance < bestDistance + slack && shared > bestShared + slack)) {
            best = p.pane;
            bestDistance = distance;
            bestShared = shared;
        }
    }
    if (best)
        focusPane(best);
}

void Workspace::stepTab(int by) {
    const int count = int(m_tabs.size());
    if (count > 1)
        setCurrentTab(((m_current + by) % count + count) % count);
}

void Workspace::setRatio(int id, double ratio) {
    if (m_current < 0)
        return;
    if (Node *node = divider(m_tabs[size_t(m_current)].root.get(), id)) {
        node->ratio = std::clamp(ratio, 0.1, 0.9);
        update();
    }
}

void Workspace::setLive(int pane, bool live) {
    const auto found = m_panes.find(pane);
    if (found == m_panes.end() || found->live == live)
        return;
    found->live = live;
    emit changed();
}
