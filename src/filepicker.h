#pragma once

#include <QObject>

// Asks the user for a file. Tests answer in its place.
class FilePicker : public QObject {
    Q_OBJECT

public:
    using QObject::QObject;

    // Answers with openSelected, or with nothing when dismissed.
    Q_INVOKABLE virtual void openExport() = 0;
    // Answers with saveSelected; the dialog has asked about replacing a file.
    Q_INVOKABLE virtual void saveExport(const QString &name) = 0;

signals:
    void openSelected(const QString &path);
    void saveSelected(const QString &path);
    void failed(const QString &message);
};
