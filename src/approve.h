#pragma once

#include <QObject>
#include <QVariantMap>

#include "mcp.h"

// The window that asks whether AI may do something.
class Approval : public QObject {
    Q_OBJECT
    // As Mcp::Ask has it, with what can't be seen made visible.
    Q_PROPERTY(QVariantMap question READ question CONSTANT)

public:
    explicit Approval(const QJsonObject &question, QObject *parent = nullptr);
    QVariantMap question() const { return m_question; }
    Q_INVOKABLE void answer(bool allowed) { emit answered(allowed); }

    // Control characters and those that turn the direction of text around, as
    // their codes: what is read has to be what is run.
    static QString visible(const QString &text);

signals:
    void answered(bool allowed);

private:
    QVariantMap m_question;
};

// `molo approve`: reads a question from stdin, shows it, and ends with
// approvedCode or deniedCode.
int runApproval(int argc, char *argv[]);
// Asks by running that.
Mcp::Ask askInWindow(const QString &program);
