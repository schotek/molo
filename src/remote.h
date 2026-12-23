#pragma once

#include <QObject>

// Lets `molo open <host>`, and so the bar widget, use the window that is
// already there.
class Remote : public QObject {
    Q_OBJECT
    Q_CLASSINFO("D-Bus Interface", "org.molo.Molo")

public:
    using QObject::QObject;

    // Takes the name on the bus. With two windows the first one has it, and
    // the second gets it when that one closes.
    void listen();
    // False when no window is there to ask.
    static bool forward(const QString &host);

public slots:
    // An empty host only brings the window to the front.
    Q_SCRIPTABLE void open(const QString &host);

signals:
    void requested(const QString &host);
};
