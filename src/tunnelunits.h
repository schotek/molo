#pragma once

#include <QHash>
#include <QObject>
#include <QStringList>
#include <QTimer>
#include <functional>

class QDBusMessage;

// What runs the tunnels, so that they outlive the window. Tests put a map here
// instead of systemd.
class TunnelUnits : public QObject {
    Q_OBJECT

public:
    using QObject::QObject;

    virtual void start(const QString &tunnel) = 0;
    virtual void stop(const QString &tunnel) = 0;
    // The last thing ssh said, for a tunnel that failed.
    virtual QString lastWords(const QString &tunnel) const = 0;

    // Tunnel id to "starting", "running", "retrying" (it was up, and systemd is
    // getting it back) or "failed". One that is stopped isn't here.
    QHash<QString, QString> states;
    // Whether states has been filled in yet.
    bool known = false;

signals:
    void changed();
    // systemd has taken the job over; how it goes shows in states.
    void started(const QString &tunnel);
    void stopped(const QString &tunnel);
    void refused(const QString &tunnel, const QString &message);
};

// A transient systemd user service per tunnel, each running `molo tunnel run`.
class SystemdUnits : public TunnelUnits {
    Q_OBJECT

public:
    explicit SystemdUnits(const QString &program, QObject *parent = nullptr);

    void start(const QString &tunnel) override;
    void stop(const QString &tunnel) override;
    QString lastWords(const QString &tunnel) const override;

    // systemd names have few letters to pick from, and so do our ids.
    static bool validId(const QString &id);

private slots:
    void onUnitSignal(const QDBusMessage &message);

private:
    void refresh();
    void run(const QStringList &command, std::function<void(int code, const QString &output)> done);

    QString m_program;
    QTimer m_debounce;
};
