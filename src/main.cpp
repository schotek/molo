// molo — SSH hosts and terminals.

#include <QGuiApplication>
#include <QIcon>
#include <QKeySequence>
#include <QQmlApplicationEngine>
#include <QQmlContext>
#include <QQuickStyle>
#include <QQuickWindow>
#include <QTimer>
#include <QUrl>

#include "approve.h"
#include "availability.h"
#include "backend.h"
#include "cli.h"
#include "filebrowser.h"
#include "hostkeys.h"
#include "localfolder.h"
#include "portalfilepicker.h"
#include "preferences.h"
#include "remote.h"
#include "serverstats.h"
#include "terminalcolors.h"
#include "theme.h"
#include "translator.h"
#include "traffic.h"
#include "tunnels.h"
#include "tunnelunits.h"
#include "workspace.h"

int main(int argc, char *argv[]) {
    // A command that has a window.
    if (argc == 2 && qstrcmp(argv[1], "approve") == 0)
        return runApproval(argc, argv);
    if (const int code = runCommand(argc, argv); code >= 0)
        return code;

    QGuiApplication app(argc, argv);
    app.setApplicationName("molo");
    app.setApplicationVersion(MOLO_VERSION);

    const QString wanted = argc > 2 ? QString::fromLocal8Bit(argv[2]) : QString();
    if (argc > 1 && Remote::forward(wanted))
        return 0;

    // Matches the window to molo.desktop, so the compositor (Wayland app_id)
    // and the launcher pick up the installed icon. The compiled-in copy covers
    // a run from build/, and needs qt6-svg's icon engine.
    app.setDesktopFileName("molo");
    app.setWindowIcon(QIcon::fromTheme("molo", QIcon(":/molo.svg")));

    QQuickStyle::setStyle("Material");

    // Installed before anything is translated, and every qsTr() binding is
    // re-evaluated when the Omarchy language changes.
    Translator translator;
    app.installTranslator(&translator);

    Theme theme;
    Backend backend;
    Preferences preferences;
    Availability availability(&backend);
    HostKeys hostKeys(&backend);
    Workspace workspace;
    SystemdUnits units(QCoreApplication::applicationFilePath());
    Tunnels tunnels(&backend, &units);
    Remote remote;
    PortalFilePicker filePicker;
    Workspace::registerType();
    FileBrowser::registerType();
    LocalFolder::registerType();
    ServerStats::registerType();
    Traffic::registerType();
    // Outlives the engine, whose bindings read it to the end.
    TerminalColors terminalColors(&theme);

    QQmlApplicationEngine engine;
    QObject::connect(&translator, &Translator::changed, &engine, &QQmlEngine::retranslate);
    engine.rootContext()->setContextProperty("translator", &translator);
    engine.rootContext()->setContextProperty("theme", &theme);
    engine.rootContext()->setContextProperty("backend", &backend);
    engine.rootContext()->setContextProperty("preferences", &preferences);
    engine.rootContext()->setContextProperty("availability", &availability);
    engine.rootContext()->setContextProperty("hostKeys", &hostKeys);
    engine.rootContext()->setContextProperty("workspace", &workspace);
    engine.rootContext()->setContextProperty("tunnels", &tunnels);
    engine.rootContext()->setContextProperty("remote", &remote);
    engine.rootContext()->setContextProperty("filePicker", &filePicker);
    terminalColors.attach(&engine);
    engine.rootContext()->setContextProperty("terminalColors", &terminalColors);
    engine.load(QUrl("qrc:/Main.qml"));
    if (engine.rootObjects().isEmpty())
        return 1;
    // A picture of the window isn't the window to open hosts in.
    if (!qEnvironmentVariableIsSet("OMARCHY_LOOK_SCREENSHOT"))
        remote.listen();
    if (!wanted.isEmpty())
        emit remote.requested(wanted);

    // `omarchy agent look app` runs the app offscreen with these set, to see
    // the window without a display: size it to OMARCHY_LOOK_SIZE when given,
    // press the keys in OMARCHY_LOOK_KEYS through the window's Shortcuts,
    // save it once it has settled, and quit.
    if (const QString shot = qEnvironmentVariable("OMARCHY_LOOK_SCREENSHOT"); !shot.isEmpty()) {
        const QStringList size = qEnvironmentVariable("OMARCHY_LOOK_SIZE").split('x');
        if (auto *window = qobject_cast<QQuickWindow *>(engine.rootObjects().constFirst()); window && size.size() == 2)
            window->resize(size[0].toInt(), size[1].toInt());
        const QStringList keys = qEnvironmentVariable("OMARCHY_LOOK_KEYS").split(' ', Qt::SkipEmptyParts);
        for (int i = 0; i < keys.size(); ++i) {
            QTimer::singleShot(800 + i * 300, &app, [&engine, key = QKeySequence(keys[i])] {
                for (QObject *shortcut : engine.rootObjects().constFirst()->findChildren<QObject *>()) {
                    if (qstrcmp(shortcut->metaObject()->className(), "QQuickShortcut") == 0
                        && shortcut->property("enabled").toBool()
                        && QKeySequence(shortcut->property("sequence").toString()) == key) {
                        QMetaObject::invokeMethod(shortcut, "activated");
                        break;
                    }
                }
            });
        }
        const int delay = qEnvironmentVariableIsSet("OMARCHY_LOOK_DELAY_MS") ? qEnvironmentVariableIntValue("OMARCHY_LOOK_DELAY_MS") : 1500;
        QTimer::singleShot(800 + keys.size() * 300 + delay, &app, [&engine, shot] {
            if (auto *window = qobject_cast<QQuickWindow *>(engine.rootObjects().constFirst()))
                window->grabWindow().save(shot);
            QCoreApplication::quit();
        });
    }

    return app.exec();
}
