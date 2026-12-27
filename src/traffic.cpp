#include "traffic.h"

#include <QElapsedTimer>
#include <QRegularExpression>
#include <QThread>
#include <QtQml>
#include <cstdio>

#include "ssh.h"
#include "store.h"
#include "tunnelunits.h"

namespace {

// What a program prints, its errors too; nothing when it fails.
QByteArray output(const QString &program, const QStringList &arguments) {
    QProcess process;
    process.setProcessChannelMode(QProcess::MergedChannels);
    process.setStandardInputFile(QProcess::nullDevice());
    process.start(program, arguments);
    if (!process.waitForFinished(5000)) {
        process.kill();
        process.waitForFinished(500);
        return {};
    }
    return process.exitStatus() == QProcess::NormalExit && process.exitCode() == 0 ? process.readAll() : QByteArray();
}

// Whether ssh goes there by itself, rather than through another server or program.
bool direct(const QStringList &there) {
    for (const QByteArray &line : output("ssh", QStringList{"-G"} + there).split('\n'))
        if ((line.startsWith("proxyjump ") || line.startsWith("proxycommand ")) && !line.endsWith(" none"))
            return false;
    return true;
}

// The ssh that has the connection, or 0.
qint64 processOf(const QString &kind, const QString &id, const QStringList &there) {
    if (kind == "tunnel")
        return output("systemctl", {"--user", "show", "--property=MainPID", "--value", "molo-tunnel-" + id + ".service"}).trimmed().toLongLong();
    static const QRegularExpression running("\\(pid=(\\d+)\\)");
    return running.match(QString::fromUtf8(output("ssh", QStringList{"-O", "check"} + there))).captured(1).toLongLong();
}

} // namespace

Traffic::Counters Traffic::find(const QByteArray &sockets, qint64 process) {
    static const QRegularExpression received("\\sbytes_received:(\\d+)"), sent("\\sbytes_acked:(\\d+)");
    const QRegularExpression owner(",pid=" + QString::number(process) + ",fd=(\\d+)\\)");
    Counters found;
    int first = -1;
    for (const QByteArray &bytes : sockets.split('\n')) {
        const QString line = QString::fromUtf8(bytes);
        const auto owned = owner.match(line);
        const QStringList words = line.split(' ', Qt::SkipEmptyParts);
        if (!owned.hasMatch() || words.size() < 5)
            continue;
        // ssh has others for what it forwards. The one to the server came first.
        const int number = owned.captured(1).toInt();
        if (first >= 0 && number > first)
            continue;
        first = number;
        // Without the counter there was nothing to count.
        found = {(words[2] + '>' + words[3]).toUtf8(), received.match(line).captured(1).toLongLong(), sent.match(line).captured(1).toLongLong()};
    }
    return found;
}

int Traffic::run(const QString &kind, const QString &id) {
    if ((kind != "host" && kind != "tunnel") || !SystemdUnits::validId(id))
        return 1;
    QElapsedTimer clock;
    clock.start();
    qint64 process = 0;
    int port = 0;
    for (qint64 next = 1000;; next += 1000) {
        Counters now;
        if (process == 0) {
            // Read again each time, because it may have changed since.
            Store store;
            QString error;
            if (!Store::load(Store::defaultDirectory(), &store, &error))
                return 1;
            QString hostId = kind == "host" ? id : QString();
            for (const Tunnel &tunnel : std::as_const(store.tunnels))
                if (kind == "tunnel" && tunnel.id == id)
                    hostId = tunnel.host;
            const Host *host = store.host(hostId);
            if (!host)
                return 1;
            const QStringList there = Ssh::arguments(*host, Store::defaultDirectory(), Ssh::runtimeDirectory());
            process = processOf(kind, id, there);
            port = host->port;
            // Its only connections would be those it forwards.
            if (process > 0 && !direct(there))
                return cannotTell;
        }
        if (process > 0)
            now = find(output("ss", {"-tinpHO", "state", "established", "dport", "=", ":" + QString::number(port)}), process);
        if (now.connection.isEmpty()) {
            process = 0;
            puts("-");
        } else {
            printf("%lld %s %lld %lld\n", static_cast<long long>(clock.elapsed()), now.connection.constData(),
                   static_cast<long long>(now.received), static_cast<long long>(now.sent));
        }
        // Nobody reads it any more.
        if (fflush(stdout) != 0)
            return 0;
        // After a sleep of the computer it doesn't catch up.
        next = std::max(next, clock.elapsed());
        QThread::msleep(quint32(std::clamp<qint64>(next - clock.elapsed(), 200, 1000)));
    }
}

void Traffic::registerType() { qmlRegisterType<Traffic>("molo", 1, 0, "Traffic"); }

Traffic::Traffic(QObject *parent) : QObject(parent) {
    m_retry.setSingleShot(true);
    m_retry.setInterval(3000);
    connect(&m_retry, &QTimer::timeout, this, &Traffic::start);
    m_silence.setSingleShot(true);
    m_silence.setInterval(4000);
    connect(&m_silence, &QTimer::timeout, this, &Traffic::forgetSpeed);
}

Traffic::~Traffic() { stop(); }

void Traffic::setOf(const QString &of) {
    if (of == m_of)
        return;
    stop();
    m_of = of;
    m_unavailable = false;
    if (!of.isEmpty() && of != m_measured) {
        m_measured = of;
        m_connection.clear();
        m_received = m_sent = -1;
        m_samples.clear();
    }
    emit ofChanged();
    forgetSpeed();
    start();
}

void Traffic::forgetSpeed() {
    m_known = false;
    m_down = m_up = 0;
    emit changed();
}

void Traffic::start() {
    if (m_process || m_of.isEmpty() || m_unavailable)
        return;
    m_line.clear();
    // Another run has a clock of its own, so nothing goes on from the last one.
    m_connection.clear();
    m_process = new QProcess(this);
    m_process->setStandardInputFile(QProcess::nullDevice());
    m_process->setStandardErrorFile(QProcess::nullDevice());
    connect(m_process, &QProcess::readyReadStandardOutput, this, [this] { take(m_process->readAllStandardOutput()); });
    const auto ended = [this](bool cannot) {
        m_process->deleteLater();
        m_process = nullptr;
        m_unavailable = cannot;
        if (!cannot)
            m_retry.start();
        forgetSpeed();
    };
    connect(m_process, &QProcess::finished, this, [ended](int code, QProcess::ExitStatus status) {
        ended(status == QProcess::NormalExit && code == cannotTell);
    });
    connect(m_process, &QProcess::errorOccurred, this, [ended](QProcess::ProcessError error) {
        if (error == QProcess::FailedToStart)
            ended(false);
    });
    m_process->start(m_program, {"traffic", m_kind, m_of});
}

void Traffic::stop() {
    m_retry.stop();
    m_silence.stop();
    if (!m_process)
        return;
    // It has nothing to finish, and nobody waits for it.
    m_process->disconnect(this);
    m_process->setParent(nullptr);
    connect(m_process, &QProcess::finished, m_process, &QObject::deleteLater);
    m_process->kill();
    if (m_process->state() == QProcess::NotRunning)
        m_process->deleteLater();
    m_process = nullptr;
}

void Traffic::take(const QByteArray &bytes) {
    m_line += bytes;
    for (qsizetype end; (end = m_line.indexOf('\n')) >= 0;) {
        const QByteArray line = m_line.left(end);
        m_line.remove(0, end + 1);
        read(line);
    }
}

void Traffic::read(const QByteArray &line) {
    const QList<QByteArray> words = line.split(' ');
    if (words.size() != 4) {
        forgetSpeed();
        return;
    }
    const qint64 at = words[0].toLongLong(), received = words[2].toLongLong(), sent = words[3].toLongLong();
    const bool same = words[1] == m_connection;
    if (same && at <= m_at)
        return;
    if (same) {
        const double seconds = double(at - m_at) / 1000;
        m_down = double(std::max<qint64>(0, received - m_received)) / seconds;
        m_up = double(std::max<qint64>(0, sent - m_sent)) / seconds;
        m_known = true;
        m_samples << QVariantMap{{"at", double(at)}, {"down", m_down}, {"up", m_up}};
        while (m_samples.first().toMap()["at"].toDouble() < double(at - span))
            m_samples.removeFirst();
    } else {
        // How fast it goes shows with the next one.
        m_connection = words[1];
        m_samples.clear();
        m_known = false;
        m_down = m_up = 0;
    }
    m_at = at;
    m_received = received;
    m_sent = sent;
    m_silence.start();
    emit changed();
}
