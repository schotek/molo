#pragma once

#include <QFileSystemWatcher>
#include <QObject>
#include <QTimer>
#include <QVariantList>

#include "store.h"

// The host list the window shows, and what it runs to connect to one.
class Backend : public QObject {
    Q_OBJECT
    Q_PROPERTY(QVariantList hosts READ hosts NOTIFY hostsChanged)
    Q_PROPERTY(int hostCount READ hostCount NOTIFY hostsChanged)
    Q_PROPERTY(QString filter READ filter WRITE setFilter NOTIFY hostsChanged)
    // Why the hosts can't be read; empty when they can.
    Q_PROPERTY(QString error READ error NOTIFY hostsChanged)
    Q_PROPERTY(QString program READ program CONSTANT)

public:
    // Tests pass a temp directory and a stand-in for the molo binary.
    explicit Backend(const QString &directory = {}, const QString &program = {}, QObject *parent = nullptr);

    QVariantList hosts() const;
    int hostCount() const { return int(m_store.hosts.size()); }
    QString filter() const { return m_filter; }
    void setFilter(const QString &filter);
    QString error() const { return m_error; }
    QString program() const { return m_program; }

signals:
    void hostsChanged();

private:
    void reload();

    QString m_directory;
    QString m_program;
    Store m_store;
    QString m_filter;
    QString m_error;
    QFileSystemWatcher m_watcher;
    QTimer m_debounce;
};
