#pragma once

#include <QHash>
#include <QJsonObject>
#include <QObject>
#include <QQueue>
#include <QSet>
#include <atomic>
#include <functional>
#include <memory>

#include "store.h"

class Backend;
class QThread;
class Sftp;
class Tunnels;

// `molo mcp`: a Model Context Protocol server, by which AI uses the hosts it is
// allowed to. It never hands out a password, and has the user asked before
// anything that changes something. Speaks the protocol of 2026-07-28, where
// every request stands alone, and the older ones that start with initialize.
class Mcp : public QObject {
    Q_OBJECT

public:
    enum Answer { Allowed, Denied, Unanswered, Unasked };
    // Asks the user, and returns what takes the question back. The question:
    // action ("command", "write", "download", "upload", "startTunnel" or
    // "stopTunnel"), client, host, address, text, from, to, replace.
    using Ask = std::function<std::function<void()>(const QJsonObject &question, const std::function<void(Answer)> &answered)>;

    // program is what reaches the hosts: `molo`, or a stand-in for it.
    Mcp(Backend *backend, Tunnels *tunnels, const QString &program, const Ask &ask, QObject *parent = nullptr);
    ~Mcp() override;

    // One message, a line of JSON.
    void handle(const QByteArray &line);

signals:
    void reply(const QByteArray &line);

private:
    struct Call {
        QJsonValue id;
        bool modern = false;
        QString client;
        std::function<void()> stop;
    };
    struct Files {
        std::atomic<bool> abort = false, cancel = false;
    };
    struct Question {
        QString key;
        QJsonObject question;
        std::function<void()> allowed;
    };

    void send(const Call &call, QJsonObject result);
    void sendError(const QJsonValue &id, int code, const QString &message, const QJsonObject &data = {});
    void call(const QString &key, const QString &tool, const QJsonObject &arguments);
    // The end of a call, unless it was cancelled.
    void finish(const QString &key, const QString &text, bool failed = false);

    // The host by id or name, if AI may use it. Otherwise ends the call.
    const Host *allowed(const QString &key, const QString &host);
    void askThen(const QString &key, const Host &host, QJsonObject question, const std::function<void(const Host &)> &action);
    void askNext();

    void runCommand(const QString &key, const Host &host, const QString &command, int seconds);
    void withFiles(const QString &key, const Host &host, const std::function<bool(Sftp &, QString *text)> &work);
    void switchTunnel(const QString &key, const QString &id, bool on);

    Backend *m_backend;
    Tunnels *m_tunnels;
    QString m_program;
    Ask m_ask;
    // From initialize; later versions name it in every request.
    QString m_client;
    QHash<QString, Call> m_calls;
    QQueue<Question> m_questions;
    // The call whose question is up.
    QString m_asking;
    QHash<QThread *, std::shared_ptr<Files>> m_threads;
};
