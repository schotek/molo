#include "backend.h"

#include <QCollator>
#include <QCoreApplication>
#include <QDir>
#include <algorithm>

namespace {

// Lower case without accents, so "prazsky" finds "Pražský".
QString folded(const QString &text) {
    QString plain;
    for (const QChar c : text.normalized(QString::NormalizationForm_D))
        if (c.category() != QChar::Mark_NonSpacing)
            plain += c.toLower();
    return plain;
}

} // namespace

Backend::Backend(const QString &directory, const QString &program, QObject *parent)
    : QObject(parent), m_directory(directory.isEmpty() ? Store::defaultDirectory() : directory),
      m_program(program.isEmpty() ? QCoreApplication::applicationFilePath() : program) {
    // An import in a terminal shows up in the open window. The file is
    // replaced rather than rewritten, so it is the directory that is watched.
    m_debounce.setSingleShot(true);
    m_debounce.setInterval(80);
    connect(&m_watcher, &QFileSystemWatcher::directoryChanged, &m_debounce, qOverload<>(&QTimer::start));
    connect(&m_debounce, &QTimer::timeout, this, &Backend::reload);
    QDir().mkpath(m_directory);
    m_watcher.addPath(m_directory);
    reload();
}

void Backend::reload() {
    m_error.clear();
    Store::load(m_directory, &m_store, &m_error);
    QCollator order;
    order.setNumericMode(true);
    order.setCaseSensitivity(Qt::CaseInsensitive);
    std::stable_sort(m_store.hosts.begin(), m_store.hosts.end(),
                     [&](const Host &a, const Host &b) { return order.compare(a.name(), b.name()) < 0; });
    emit hostsChanged();
}

void Backend::setFilter(const QString &filter) {
    if (filter == m_filter)
        return;
    m_filter = filter;
    emit hostsChanged();
}

QVariantList Backend::hosts() const {
    const QStringList words = folded(m_filter).split(' ', Qt::SkipEmptyParts);
    QVariantList shown;
    for (const Host &host : m_store.hosts) {
        // Names aren't unique, so each host also says where it leads.
        QString detail = host.username.isEmpty() ? host.address : host.username + '@' + host.address;
        if (host.port != 22)
            detail += ':' + QString::number(host.port);
        const QString text = folded(host.name() + ' ' + detail);
        if (std::all_of(words.begin(), words.end(), [&](const QString &word) { return text.contains(word); }))
            shown << QVariantMap{{"id", host.id}, {"name", host.name()}, {"detail", detail}};
    }
    return shown;
}
