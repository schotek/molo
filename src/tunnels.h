#pragma once

#include <QHash>
#include <QObject>
#include <QSet>
#include <QVariantList>

#include "keyedmodel.h"
#include "store.h"

class Backend;
class TunnelUnits;

// The tunnels, whether each one runs, and why one can't.
class Tunnels : public QObject {
    Q_OBJECT
    // Those that match the backend's filter: id, name, host, from, to, via,
    // folder (its host's), state ("stopped", "starting", "running", "retrying" or "failed"), on (any
    // but stopped and failed), error, unverified.
    Q_PROPERTY(QVariantList list READ list NOTIFY changed)
    // Those outside folders, then each folder with its own: a row with isFolder,
    // name, closed, on, trouble and tunnels, which are the ids, before them.
    Q_PROPERTY(QVariantList arranged READ arranged NOTIFY changed)
    // Folders whose tunnels are left out, unless there is a filter.
    Q_PROPERTY(QStringList closedFolders READ closedFolders WRITE setClosedFolders NOTIFY changed)
    // What is arranged as a model, whose rows stay while a tunnel changes state.
    Q_PROPERTY(QAbstractItemModel *rows READ rows CONSTANT)
    Q_PROPERTY(int count READ count NOTIFY changed)
    Q_PROPERTY(int runningCount READ runningCount NOTIFY changed)

public:
    Tunnels(Backend *backend, TunnelUnits *units, QObject *parent = nullptr);

    QVariantList list() const;
    QVariantList arranged() const;
    QStringList closedFolders() const { return m_closedFolders; }
    void setClosedFolders(const QStringList &folders);
    QAbstractItemModel *rows() { return &m_rows; }
    // All of them, whatever the filter.
    Q_INVOKABLE QVariantList all() const;
    int count() const;
    int runningCount() const;

    // An unverified tunnel starts only when confirmed: it may well open a
    // port on the wrong side. Answers with failed when it can't start.
    Q_INVOKABLE void start(const QString &id, bool confirmed);
    Q_INVOKABLE void stop(const QString &id);
    // After a change, so a running one takes it on.
    Q_INVOKABLE void restart(const QString &id);
    // Before a host is deleted, whose tunnels would otherwise run on unseen.
    Q_INVOKABLE void stopHost(const QString &host);

signals:
    void changed();
    void failed(const QString &id, const QString &message);

private:
    QVariantMap describe(const Tunnel &tunnel) const;
    QString state(const QString &id) const;
    const Tunnel *find(const QString &id) const;
    void fail(const QString &id, const QString &message);

    void update();

    Backend *m_backend;
    TunnelUnits *m_units;
    // Asked for, but not known to systemd yet.
    QSet<QString> m_pending;
    QSet<QString> m_restarting;
    // Why one wasn't even tried.
    QHash<QString, QString> m_errors;
    QStringList m_closedFolders;
    KeyedModel m_rows;
};
