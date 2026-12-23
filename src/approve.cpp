#include "approve.h"

#include <QFile>
#include <QGuiApplication>
#include <QJsonDocument>
#include <QProcess>
#include <QQmlApplicationEngine>
#include <QQmlContext>
#include <QQuickStyle>
#include <QTimer>

#include "theme.h"
#include "translator.h"

namespace {
// Apart from what a crash or a missing display ends with.
constexpr int approvedCode = 40, deniedCode = 41, unansweredCode = 42;
constexpr int patience = 5 * 60 * 1000;
} // namespace

Approval::Approval(const QJsonObject &question, QObject *parent) : QObject(parent), m_question(question.toVariantMap()) {
    for (auto it = m_question.begin(); it != m_question.end(); ++it) {
        if (it->typeId() != QMetaType::QString)
            continue;
        QString shown = visible(it->toString());
        // Only a command or a file has lines. Elsewhere they would push the
        // rest out of sight.
        if (it.key() != "text" || (m_question["action"] != "command" && m_question["action"] != "write"))
            shown.replace('\n', "⟨U+000A⟩").replace('\t', "⟨U+0009⟩");
        *it = shown;
    }
}

QString Approval::visible(const QString &text) {
    QString shown;
    for (const char32_t c : text.toStdU32String()) {
        const QChar::Category category = QChar::category(c);
        const bool hidden = category == QChar::Other_Control || category == QChar::Other_Format || category == QChar::Other_Surrogate
                            || category == QChar::Other_PrivateUse || category == QChar::Other_NotAssigned
                            || category == QChar::Separator_Line || category == QChar::Separator_Paragraph
                            || (category == QChar::Separator_Space && c != ' ');
        if (c == '\n' || c == '\t' || !hidden)
            shown += QString::fromUcs4(&c, 1);
        else
            shown += QString("⟨U+%1⟩").arg(uint(c), 4, 16, QChar('0')).toUpper();
    }
    return shown;
}

int runApproval(int argc, char *argv[]) {
    QGuiApplication app(argc, argv);
    app.setApplicationName("molo");
    app.setDesktopFileName("molo-approve");
    QQuickStyle::setStyle("Material");
    QFile in;
    if (!in.open(stdin, QIODevice::ReadOnly))
        return 1;
    const QJsonObject question = QJsonDocument::fromJson(in.readAll()).object();
    if (question.isEmpty())
        return 1;

    Translator translator;
    app.installTranslator(&translator);
    Theme theme;
    Approval approval(question);
    QObject::connect(&approval, &Approval::answered, &app, [](bool allowed) { QCoreApplication::exit(allowed ? approvedCode : deniedCode); });
    QQmlApplicationEngine engine;
    engine.rootContext()->setContextProperty("translator", &translator);
    engine.rootContext()->setContextProperty("theme", &theme);
    engine.rootContext()->setContextProperty("approval", &approval);
    engine.load(QUrl("qrc:/Approve.qml"));
    if (engine.rootObjects().isEmpty())
        return 1;
    QTimer::singleShot(patience, &app, [] { QCoreApplication::exit(unansweredCode); });
    return app.exec();
}

Mcp::Ask askInWindow(const QString &program) {
    return [program](const QJsonObject &question, const std::function<void(Mcp::Answer)> &answered) -> std::function<void()> {
        auto *window = new QProcess;
        // Said once, however it ends.
        const auto end = [=](Mcp::Answer answer) {
            const auto tell = answered;
            window->disconnect();
            window->deleteLater();
            tell(answer);
        };
        QObject::connect(window, &QProcess::finished, window, [=](int code, QProcess::ExitStatus status) {
            const auto finish = end;
            finish(status != QProcess::NormalExit ? Mcp::Unasked
                   : code == approvedCode         ? Mcp::Allowed
                   : code == deniedCode           ? Mcp::Denied
                   : code == unansweredCode       ? Mcp::Unanswered
                                                  : Mcp::Unasked);
        });
        QObject::connect(window, &QProcess::errorOccurred, window, [=](QProcess::ProcessError error) {
            const auto finish = end;
            if (error == QProcess::FailedToStart)
                finish(Mcp::Unasked);
        });
        window->setStandardOutputFile(QProcess::nullDevice());
        window->setStandardErrorFile(QProcess::nullDevice());
        window->start(program, {"approve"});
        window->write(QJsonDocument(question).toJson(QJsonDocument::Compact));
        window->closeWriteChannel();
        return [window] {
            window->disconnect();
            window->kill();
            window->waitForFinished(1000);
            window->deleteLater();
        };
    };
}
