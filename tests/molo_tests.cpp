#include <QDir>
#include <QFile>
#include <QJsonDocument>
#include <QJsonObject>
#include <QLocalServer>
#include <QLocalSocket>
#include <QQmlApplicationEngine>
#include <QQmlContext>
#include <QQuickItem>
#include <QQuickStyle>
#include <QQuickWindow>
#include <QRegularExpression>
#include <QTemporaryDir>
#include <QtTest>

#include "backend.h"
#include "importer.h"
#include "ssh.h"
#include "store.h"
#include "terminalcolors.h"
#include "theme.h"
#include "translator.h"

namespace {

bool write(const QString &path, const QByteArray &contents) {
    QFile file(path);
    return file.open(QIODevice::WriteOnly) && file.write(contents) == contents.size();
}

int lines(const QString &path) {
    QFile file(path);
    return file.open(QIODevice::ReadOnly) ? file.readAll().count('\n') : 0;
}

// The window's item with this objectName. What a Repeater, ListView or Loader
// makes isn't a QObject child of the window, so findChild never finds it; walk
// the items instead. Popups aren't items: find those with findChild.
QQuickItem *item(QQuickItem *from, const QString &name) {
    for (auto *child : from->childItems()) {
        if (child->objectName() == name)
            return child;
        if (auto *found = item(child, name))
            return found;
    }
    return nullptr;
}

// A hyprctl that answers with response.json beside it and counts its calls.
QString fakeHyprctl(const QString &directory) {
    const QString command = directory + "/hyprctl";
    write(command, "#!/bin/bash\necho >> '" + directory.toUtf8() + "/calls'\ncat '" + directory.toUtf8()
                       + "/response.json'\n");
    QFile::setPermissions(command, QFile::ReadOwner | QFile::WriteOwner | QFile::ExeOwner);
    return command;
}

QJsonObject readCatalog(const QString &path) {
    QFile file(path);
    return file.open(QIODevice::ReadOnly) ? QJsonDocument::fromJson(file.readAll()).object() : QJsonObject();
}

// The placeholders in a text, sorted: %1 to %99, and the count (%n, %Ln).
QStringList placeholders(const QString &text) {
    static const QRegularExpression placeholder("%L?(?:[1-9][0-9]?|n)");
    QStringList found;
    for (auto it = placeholder.globalMatch(text); it.hasNext();)
        found << it.next().captured();
    found.sort();
    return found;
}

// Every text the sources hand to qsTr() or tr(), and whether a call passes it
// a count. It walks the code a token at a time, so a string never hides a
// comment or the other way round, C++'s adjacent literals join, and QML's
// single quotes count. A text that isn't a literal can't be in a catalog.
QMap<QString, bool> translatables(const QString &folder, QStringList *problems) {
    QMap<QString, bool> found;
    for (const QFileInfo &info : QDir(folder).entryInfoList({"*.qml", "*.js", "*.cpp", "*.h"}, QDir::Files)) {
        QFile file(info.filePath());
        if (!file.open(QIODevice::ReadOnly))
            continue;
        const QString code = QString::fromUtf8(file.readAll());
        qsizetype i = 0;
        auto literal = [&](QString *text) {
            const QChar quote = code[i++];
            for (; i < code.size() && code[i] != quote; ++i) {
                if (code[i] == '\\' && i + 1 < code.size()) {
                    const QChar escaped = code[++i];
                    const int digits = escaped == 'u' ? 4 : escaped == 'x' ? 2 : 0;
                    bool hex = false;
                    const ushort unit = code.mid(i + 1, digits).toUShort(&hex, 16);
                    if (digits && hex) {
                        *text += QChar(unit);
                        i += digits;
                    } else {
                        *text += escaped == 'n' ? QChar('\n') : escaped == 't' ? QChar('\t') : escaped;
                    }
                } else {
                    *text += code[i];
                }
            }
            ++i;
        };
        auto skipSpace = [&] {
            while (i < code.size() && code[i].isSpace())
                ++i;
        };
        while (i < code.size()) {
            const QChar c = code[i];
            if (code.mid(i, 2) == "//") {
                i = code.indexOf('\n', i);
                if (i < 0)
                    break;
            } else if (code.mid(i, 2) == "/*") {
                i = code.indexOf("*/", i + 2);
                if (i < 0)
                    break;
                i += 2;
            } else if (c == '"' || c == '\'') {
                QString skipped;
                literal(&skipped);
            } else if (c.isLetter() || c == '_') {
                const qsizetype start = i;
                while (i < code.size() && (code[i].isLetterOrNumber() || code[i] == '_'))
                    ++i;
                const QString word = code.mid(start, i - start);
                skipSpace();
                if ((word != "qsTr" && word != "tr") || i >= code.size() || code[i] != '(')
                    continue;
                ++i;
                skipSpace();
                if (i >= code.size() || (code[i] != '"' && code[i] != '\'')) {
                    *problems << info.fileName() + ": not a literal: " + code.mid(start, 40);
                    continue;
                }
                QString text;
                do {
                    literal(&text);
                    skipSpace();
                } while (i < code.size() && code[i] == '"');
                // The arguments after the text, to the call's closing parenthesis.
                int depth = 0, commas = 0;
                while (i < code.size()) {
                    const QChar d = code[i];
                    if (d == '"' || d == '\'') {
                        QString skipped;
                        literal(&skipped);
                        continue;
                    }
                    if (d == '(' || d == '[' || d == '{')
                        ++depth;
                    else if ((d == ')' || d == ']' || d == '}') && depth-- == 0)
                        break;
                    else if (d == ',' && depth == 0)
                        ++commas;
                    ++i;
                }
                found[text] = found.value(text) || commas >= 2;
            } else {
                ++i;
            }
        }
    }
    return found;
}

} // namespace

class MoloTests : public QObject {
    Q_OBJECT

private slots:
    void initTestCase() { QQuickStyle::setStyle("Material"); }

    void themeFallsBack() {
        QTemporaryDir dir;
        Theme theme(dir.path());
        QCOMPARE(theme.accent(), QColor("#FFD60A"));
        QCOMPARE(theme.accentForeground(), QColor("black"));
        QVERIFY(!theme.light());
        QCOMPARE(theme.radius(), 0);
    }

    void themeReadsThePalette() {
        QTemporaryDir dir;
        QVERIFY(QDir(dir.path()).mkpath("theme"));
        QVERIFY(write(dir.path() + "/theme/colors.toml", "mode = \"light\"\n"
                                                         "theme_type = \"dark\"\n"
                                                         "accent = \"#112233\"\n"
                                                         "bg = #fafafa # paper\n"
                                                         "foreground = '#202020'\n"
                                                         "color1 = \"#aa0000\"\n"));

        Theme theme(dir.path());
        QCOMPARE(theme.accent(), QColor("#112233"));
        QCOMPARE(theme.accentForeground(), QColor("white"));
        QCOMPARE(theme.background(), QColor("#fafafa"));
        QCOMPARE(theme.foreground(), QColor("#202020"));
        QCOMPARE(theme.colors().value("red").value<QColor>(), QColor("#aa0000"));
        QVERIFY(theme.light());
    }

    void themeAsksHyprlandAgainOnlyWhenItReloads() {
        // The fake Hyprland lives outside the theme directory, whose changes
        // the Theme also follows.
        QTemporaryDir dir, hypr;
        const QString command = fakeHyprctl(hypr.path());
        QVERIFY(write(hypr.filePath("response.json"), "{\"int\":4}"));
        QLocalServer events;
        QVERIFY(events.listen(hypr.filePath("events.sock")));

        // Once on start, and once more when the event socket connects.
        Theme theme(dir.path(), nullptr, command, events.fullServerName());
        QTRY_VERIFY(events.hasPendingConnections());
        QLocalSocket *hyprland = events.nextPendingConnection();
        QTRY_COMPARE(lines(hypr.filePath("calls")), 2);
        QTRY_COMPARE(theme.radius(), 4);

        QVERIFY(write(hypr.filePath("response.json"), "{\"int\":10}"));
        QTest::qWait(300);
        QCOMPARE(lines(hypr.filePath("calls")), 2);
        // Events arrive in pieces; only a whole configreloaded line counts.
        hyprland->write("activewindow>>kitty,~\nconfigrel");
        hyprland->flush();
        QTest::qWait(100);
        QCOMPARE(lines(hypr.filePath("calls")), 2);
        hyprland->write("oaded>>\n");
        QTRY_COMPARE(theme.radius(), 10);
        QCOMPARE(lines(hypr.filePath("calls")), 3);
    }

    void themeReachesHyprlandOnceItListens() {
        QTemporaryDir dir, hypr;
        const QString command = fakeHyprctl(hypr.path());
        QVERIFY(write(hypr.filePath("response.json"), "{\"int\":4}"));
        Theme theme(dir.path(), nullptr, command, hypr.filePath("events.sock"));
        QTRY_COMPARE(theme.radius(), 4);

        QVERIFY(write(hypr.filePath("response.json"), "{\"int\":8}"));
        QLocalServer events;
        QVERIFY(events.listen(hypr.filePath("events.sock")));
        QTRY_VERIFY_WITH_TIMEOUT(events.hasPendingConnections(), 5000);
        QTRY_COMPARE(theme.radius(), 8);
    }

    void translatorFallsBackToEnglish() {
        QTemporaryDir dir;
        Translator translator(dir.path() + "/language", dir.path());
        QCOMPARE(translator.language(), QString("en"));
        QVERIFY(translator.translate("Main", "Save").isNull());
    }

    void translatorFollowsTheLanguageFile() {
        QTemporaryDir dir;
        QVERIFY(write(dir.path() + "/language", "pt-BR\n"));
        QVERIFY(write(dir.path() + "/pt.json", R"({"Save": "Guardar", "Open": "Abrir"})"));
        QVERIFY(write(dir.path() + "/pt-BR.json", R"({"Save": "Salvar"})"));

        Translator translator(dir.path() + "/language", dir.path());
        QCOMPARE(translator.language(), QString("pt-BR"));
        QCOMPARE(translator.translate("Main", "Save"), QString("Salvar"));
        QCOMPARE(translator.translate("Main", "Open"), QString("Abrir"));
        QVERIFY(translator.translate("Main", "Quit").isNull());
    }

    void translatorSeesAFirstPick() {
        // Before the first pick there is no ~/.config/omarchy to watch.
        QTemporaryDir dir;
        QVERIFY(write(dir.path() + "/da.json", R"({"Save": "Gem"})"));
        Translator translator(dir.path() + "/omarchy/language", dir.path());
        QVERIFY(QDir(dir.path()).mkpath("omarchy"));
        QVERIFY(write(dir.path() + "/omarchy/language", "da\n"));
        QTRY_COMPARE(translator.translate("Main", "Save"), QString("Gem"));
    }

    void translatorPicksPluralForms() {
        QTemporaryDir dir;
        QVERIFY(write(dir.path() + "/language", "ru\n"));
        QVERIFY(write(dir.path() + "/en.json", R"({"%n clips": {"one": "%n clip", "other": "%n clips"},
                                                   "%n files": {"one": "%n file", "other": "%n files"}})"));
        QVERIFY(write(dir.path() + "/ru.json", R"({"%n clips": {"one": "%n клип", "few": "%n клипа", "many": "%n клипов", "other": "%n клипа"}})"));

        Translator translator(dir.path() + "/language", dir.path());
        QCOMPARE(translator.translate("Main", "%n clips", nullptr, 21), QString("%n клип"));
        QCOMPARE(translator.translate("Main", "%n clips", nullptr, 22), QString("%n клипа"));
        QCOMPARE(translator.translate("Main", "%n clips", nullptr, 25), QString("%n клипов"));
        // An untranslated counted string falls back to English, with English rules.
        QCOMPARE(translator.translate("Main", "%n files", nullptr, 21), QString("%n files"));
    }

    void englishCatalogListsEveryString() {
        // en.json is what translators work from: every text the sources
        // translate is in it, as itself or, when counted, as its English
        // plural forms, and nothing else is.
        const QString sources = QFileInfo(QFINDTESTDATA("../src/Main.qml")).absolutePath();
        QStringList problems;
        const QMap<QString, bool> used = translatables(sources, &problems);
        const QJsonObject english = readCatalog(sources + "/i18n/en.json");
        for (auto it = used.begin(); it != used.end(); ++it) {
            const QJsonValue value = english.value(it.key());
            if (value.isUndefined())
                problems << "missing from en.json: " + it.key();
            else if (it.value() && (value.toObject().keys() != QStringList{"one", "other"}
                                    || value.toObject().value("other").toString() != it.key()))
                problems << "counted, so needs its one and other forms: " + it.key();
            else if (!it.value() && value.toString() != it.key())
                problems << "should be itself: " + it.key();
        }
        for (const QString &key : english.keys())
            if (!used.contains(key))
                problems << "in en.json but no source translates it: " + key;
        QVERIFY2(problems.isEmpty(), qPrintable(problems.join('\n')));
    }

    void catalogsMatchTheEnglishOne() {
        // A catalog may lack a string (it shows in English meanwhile), but what
        // it has translates something in en.json, with the same placeholders,
        // and a counted string has every form its language uses.
        const QString folder = QFileInfo(QFINDTESTDATA("../src/i18n/en.json")).absolutePath();
        const QJsonObject english = readCatalog(folder + "/en.json");
        QStringList problems;
        for (const QFileInfo &file : QDir(folder).entryInfoList({"*.json"}, QDir::Files)) {
            const QString code = file.completeBaseName();
            const QJsonObject catalog = readCatalog(file.filePath());
            if (catalog.isEmpty())
                problems << code + ": not a JSON object, or empty";
            // Some languages reach a form only at a million ("many" in French).
            QSet<QString> categories{"other", Translator::pluralCategory(code, 1000000)};
            for (long long n = 0; n <= 1000; ++n)
                categories << Translator::pluralCategory(code, n);
            for (auto it = catalog.begin(); it != catalog.end(); ++it) {
                const QString where = code + ": " + it.key() + ": ";
                const QJsonValue source = english.value(it.key());
                if (source.isUndefined()) {
                    problems << where + "not in en.json";
                } else if (source.isString()) {
                    if (!it.value().isString() || it.value().toString().isEmpty())
                        problems << where + "needs a translation";
                    else if (placeholders(it.value().toString()) != placeholders(it.key()))
                        problems << where + "has other placeholders than the English";
                } else {
                    const QJsonObject forms = it.value().toObject();
                    const QStringList wanted = placeholders(source.toObject().value("other").toString());
                    for (const QString &category : categories)
                        if (forms.value(category).toString().isEmpty())
                            problems << where + "needs its " + category + " form";
                    // A form other than "other" may say its number in words.
                    for (auto form = forms.begin(); form != forms.end(); ++form) {
                        const QStringList has = placeholders(form.value().toString());
                        QStringList needed = wanted;
                        if (form.key() != "other")
                            needed.removeIf([&](const QString &p) { return p.endsWith('n') && !has.contains(p); });
                        if (has != needed)
                            problems << where + form.key() + " has other placeholders than the English";
                    }
                }
            }
        }
        QVERIFY2(problems.isEmpty(), qPrintable(problems.join('\n')));
    }

    void storeSurvivesARoundTrip() {
        QTemporaryDir dir;
        Store store;
        store.hosts << Host{"1", "Přístav", "10.0.0.1", 2222, "jan", "7"};
        store.tunnels << Tunnel{"2", "db", "1", true, "127.0.0.1", 9000, "localhost", 5432, true};
        QString error;
        const QString directory = dir.path() + "/data";
        QVERIFY2(store.save(directory, &error), qPrintable(error));
        QCOMPARE(QFile::permissions(directory) & (QFile::ReadGroup | QFile::ReadOther), QFile::Permissions());

        Store read;
        QVERIFY(Store::load(directory, &read, &error));
        QCOMPARE(read.hosts.size(), 1);
        QCOMPARE(read.hosts[0].name(), QString("Přístav"));
        QCOMPARE(read.hosts[0].port, 2222);
        QCOMPARE(read.hosts[0].identity, QString("7"));
        QCOMPARE(read.tunnels.size(), 1);
        QVERIFY(read.tunnels[0].remote && read.tunnels[0].unverified);
        QCOMPARE(read.tunnels[0].targetPort, 5432);
    }

    void aDamagedStoreIsAnError() {
        QTemporaryDir dir;
        QVERIFY(write(Store::file(dir.path()), "{ broken"));
        Backend backend(dir.path(), "true");
        QCOMPARE(backend.hostCount(), 0);
        QVERIFY(!backend.error().isEmpty());
    }

    void importReadsATermiusExport() {
        QTemporaryDir dir;
        QVERIFY(write(dir.path() + "/termius.json", R"({
            "hosts": [
                {"local_id": 1, "label": "web", "address": "10.0.0.1", "ssh_config": {"local_id": 11}},
                {"local_id": 2, "label": "", "address": "10.0.0.2", "ssh_config": {"local_id": 12}},
                {"local_id": 3, "label": "old", "address": "10.0.0.3", "ssh_config": null, "telnet_config": {"local_id": 9}}],
            "ssh_configs": [
                {"local_id": 11, "port": 2200, "identity": {"local_id": 21}},
                {"local_id": 12, "identity": {"local_id": 22}}],
            "ssh_identities": [
                {"local_id": 21, "username": "root", "password": {"secret": "ssh_identities/21/password"}},
                {"local_id": 22, "username": "jan", "password": null}],
            "pf_rules": [
                {"local_id": 31, "label": "db", "host": {"local_id": 1}, "pf_type": "Local Rule",
                 "bound_address": "127.0.0.1", "local_port": 9000, "hostname": "localhost", "remote_port": 5432},
                {"local_id": 32, "label": "back", "host": {"local_id": 1}, "pf_type": "Remote Rule",
                 "bound_address": "127.0.0.1", "local_port": 9443, "hostname": "localhost", "remote_port": 9443}]})"));
        QString error;
        TermiusImport import;
        QVERIFY(!TermiusImport::read(dir.path(), &import, &error));
        // A password the export promises but lacks stops the import.
        QVERIFY(write(dir.path() + "/secrets.json", "{}"));
        QVERIFY(!TermiusImport::read(dir.path(), &import, &error));
        QVERIFY(write(dir.path() + "/secrets.json", R"({"ssh_identities/21/password": "made up"})"));
        QVERIFY2(TermiusImport::read(dir.path(), &import, &error), qPrintable(error));

        QCOMPARE(import.store.hosts.size(), 2);
        QCOMPARE(import.store.hosts[0].port, 2200);
        QCOMPARE(import.store.hosts[0].username, QString("root"));
        QCOMPARE(import.store.hosts[1].port, 22);
        QCOMPARE(import.store.hosts[1].name(), QString("10.0.0.2"));
        QCOMPARE(import.skipped, QString("old"));
        QCOMPARE(import.passwords.size(), 1);
        QCOMPARE(import.passwords.value("21"), QString("made up"));
        QCOMPARE(import.store.tunnels.size(), 2);
        QVERIFY(!import.store.tunnels[0].remote && !import.store.tunnels[0].unverified);
        QVERIFY(import.store.tunnels[1].remote && import.store.tunnels[1].unverified);
    }

    void onlyPasswordQuestionsGetThePassword() {
        QVERIFY(Ssh::asksForPassword("root@10.0.0.1's password: "));
        QVERIFY(Ssh::asksForPassword("(root@10.0.0.1) Password: "));
        QVERIFY(Ssh::asksForPassword("Password:"));
        QVERIFY(!Ssh::asksForPassword("(root@10.0.0.1) One-time password: "));
        QVERIFY(!Ssh::asksForPassword("(root@10.0.0.1) New password: "));
        QVERIFY(!Ssh::asksForPassword("Enter passphrase for key '/home/jan/.ssh/id_ed25519': "));
        QVERIFY(!Ssh::asksForPassword("Are you sure you want to continue connecting (yes/no/[fingerprint])? "));
        QVERIFY(Ssh::echoes("Are you sure you want to continue connecting (yes/no/[fingerprint])? "));
        QVERIFY(!Ssh::echoes("root@10.0.0.1's password: "));
    }

    void anAddressIsNeverAnOption() {
        const QStringList arguments = Ssh::arguments(Host{"1", "", "-oProxyCommand=x", 22, "", ""}, "/data");
        QCOMPARE(arguments.mid(arguments.size() - 2), QStringList({"--", "-oProxyCommand=x"}));
        QVERIFY(!arguments.contains("-l"));
    }

    void filterIgnoresAccentsAndCase() {
        QTemporaryDir dir;
        Backend backend(dir.path(), "true");
        QCOMPARE(backend.hostCount(), 0);
        // Written while the window is open, as an import in a terminal does.
        Store store;
        store.hosts << Host{"1", "server 10", "10.0.0.1", 22, "root", ""} << Host{"2", "Pražský server 9", "10.0.0.2", 2222, "jan", ""};
        QString error;
        QVERIFY(store.save(dir.path(), &error));
        QTRY_COMPARE(backend.hostCount(), 2);
        QCOMPARE(backend.hosts()[0].toMap()["id"].toString(), QString("2"));
        QCOMPARE(backend.hosts()[0].toMap()["detail"].toString(), QString("jan@10.0.0.2:2222"));
        backend.setFilter("JAN prazsky");
        QCOMPARE(backend.hosts().size(), 1);
        backend.setFilter("nothing");
        QVERIFY(backend.hosts().isEmpty());
        QCOMPARE(backend.hostCount(), 2);
    }

    void windowConnectsAndHangsUp() {
        // A temp language and theme, so the test never depends on the desktop's.
        QTemporaryDir dir;
        const QString log = dir.path() + "/log";
        const QString program = dir.path() + "/molo";
        // Stands in for `molo connect <id>`: stays until it is typed at or hung up.
        QVERIFY(write(program, "#!/bin/bash\ntrap 'echo hup >> \"" + log.toUtf8() + "\"; exit' HUP\necho \"$*\" >> '" + log.toUtf8()
                                   + "'\nread -r line\necho \"typed $line\" >> '" + log.toUtf8() + "'\n"));
        QVERIFY(QFile::setPermissions(program, QFile::ReadOwner | QFile::WriteOwner | QFile::ExeOwner));
        auto logged = [&] { QFile f(log); return f.open(QIODevice::ReadOnly) ? QString::fromUtf8(f.readAll()) : QString(); };
        Store store;
        store.hosts << Host{"1", "alpha", "10.0.0.1", 22, "root", ""} << Host{"2", "beta", "10.0.0.2", 22, "root", ""};
        QString error;
        QVERIFY(store.save(dir.path() + "/data", &error));

        Translator translator(dir.path() + "/language");
        QCoreApplication::installTranslator(&translator);
        QVERIFY(QDir().mkpath(dir.path() + "/theme"));
        QVERIFY(write(dir.path() + "/theme/colors.toml", "background = \"#102030\"\nforeground = \"#ffffff\"\n"));
        Theme theme(dir.path());
        Backend backend(dir.path() + "/data", program);

        TerminalColors terminalColors(&theme);
        QQmlApplicationEngine engine;
        QStringList warnings;
        connect(&engine, &QQmlEngine::warnings, this, [&](const QList<QQmlError> &errors) {
            for (const auto &error : errors)
                warnings << error.toString();
        });
        terminalColors.attach(&engine);
        engine.rootContext()->setContextProperty("translator", &translator);
        engine.rootContext()->setContextProperty("theme", &theme);
        engine.rootContext()->setContextProperty("backend", &backend);
        engine.rootContext()->setContextProperty("terminalColors", &terminalColors);
        engine.load(QUrl("qrc:/Main.qml"));
        QVERIFY(!engine.rootObjects().isEmpty());
        auto *window = qobject_cast<QQuickWindow *>(engine.rootObjects().first());
        QVERIFY(window);
        QVERIFY(QTest::qWaitForWindowExposed(window));
        window->requestActivate();
        QVERIFY(QTest::qWaitForWindowActive(window));
        auto *confirm = window->findChild<QObject *>("confirm");
        auto *help = window->findChild<QObject *>("help");
        const auto shift = Qt::ControlModifier | Qt::ShiftModifier;

        // Typing searches, Enter connects.
        for (const char c : {'b', 'e', 't'})
            QTest::keyClick(window, c);
        QCOMPARE(backend.hosts().size(), 1);
        QTest::keyClick(window, Qt::Key_Return);
        QTRY_VERIFY(logged().contains("connect 2\n"));
        QVERIFY(window->property("connected").toBool());
        auto *terminal = item(window->contentItem(), "terminal");
        QVERIFY(terminal);
        QTRY_VERIFY(terminal->hasActiveFocus());

        // The terminal wears the theme, and follows a switch while connected.
        auto corner = [&] { return window->grabWindow().pixelColor(terminal->mapToScene({terminal->width() - 40, terminal->height() - 20}).toPoint()); };
        QTRY_COMPARE(corner(), QColor("#102030"));
        QVERIFY(write(dir.path() + "/theme/colors.toml", "background = \"#eeddcc\"\nforeground = \"#000000\"\n"));
        QTRY_COMPARE(theme.background(), QColor("#eeddcc"));
        QTRY_COMPARE(corner(), QColor("#eeddcc"));

        // The shortcuts work from inside the terminal.
        QTest::keyClick(window, Qt::Key_H, shift);
        QTRY_VERIFY(help->property("opened").toBool());
        QTest::keyClick(window, Qt::Key_Escape);
        QTRY_VERIFY(!help->property("visible").toBool());
        QTRY_VERIFY(terminal->hasActiveFocus());

        // Closing asks first, and Escape keeps the connection.
        QTest::keyClick(window, Qt::Key_Q, shift);
        QTRY_VERIFY(confirm->property("opened").toBool());
        QVERIFY(window->isVisible());
        QTest::keyClick(window, Qt::Key_Escape);
        QTRY_VERIFY(!confirm->property("visible").toBool());
        QVERIFY(window->property("connected").toBool());
        QVERIFY(!logged().contains("hup"));

        // What is typed reaches the program, and its end shows.
        QTRY_VERIFY(terminal->hasActiveFocus());
        for (const char c : {'h', 'i'})
            QTest::keyClick(window, c);
        QTest::keyClick(window, Qt::Key_Return);
        QTRY_VERIFY(logged().contains("typed hi\n"));
        QTRY_VERIFY(!window->property("connected").toBool());
        QVERIFY(item(window->contentItem(), "ended")->isVisible());

        // Again, and this time hang up: the program is told.
        QTest::keyClick(window, Qt::Key_R, shift);
        QTRY_COMPARE(logged().count("connect 2\n"), 2);
        QTest::keyClick(window, Qt::Key_W, shift);
        QTRY_VERIFY(confirm->property("opened").toBool());
        // The main button is drawn in the accent, not only labelled for it.
        auto *hangUp = item(window->contentItem(), "hangUp");
        QVERIFY(hangUp);
        QTRY_COMPARE(window->grabWindow().pixelColor(hangUp->mapToScene({8, hangUp->height() / 2}).toPoint()), theme.accent());
        QTest::keyClick(window, Qt::Key_Return);
        QTRY_VERIFY(!window->property("connected").toBool());
        QTRY_VERIFY(logged().contains("hup"));
        QTRY_VERIFY(window->property("current").isNull());

        QVERIFY2(warnings.isEmpty(), qPrintable(warnings.join('\n')));
        QCoreApplication::removeTranslator(&translator);
    }
};

QTEST_MAIN(MoloTests)
#include "molo_tests.moc"
