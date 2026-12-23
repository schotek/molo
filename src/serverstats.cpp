#include "serverstats.h"

#include <QRegularExpression>
#include <QtQml>
#include <algorithm>

#include "ssh.h"

void ServerStats::registerType() { qmlRegisterType<ServerStats>("molo", 1, 0, "ServerStats"); }

QString ServerStats::script() {
    // For any shell the user may have there, so in quotes, with none inside.
    // df asks only about local disks where it can: one over a network that is
    // gone would keep it waiting.
    return "exec sh -c '[ -r /proc/stat ] && [ -r /proc/meminfo ] || exit " + QString::number(cannotTell) + "; "
           "LC_ALL=C; export LC_ALL; l=; df -kPl / >/dev/null 2>&1 && l=l; "
           "echo molo-stats; grep \"^model name\" /proc/cpuinfo | head -n 1; echo cores $(grep -c \"^cpu[0-9]\" /proc/stat); "
           "while echo @; do head -n 1 /proc/stat; echo load $(cat /proc/loadavg); "
           "grep -E \"^(MemTotal|MemFree|MemAvailable|Buffers|Cached|SwapTotal|SwapFree):\" /proc/meminfo; "
           "df -kP$l 2>/dev/null; echo .; sleep 1; done'";
}

ServerStats::ServerStats(QObject *parent) : QObject(parent) {
    // The connection may not be there yet, or be gone. Its socket comes and
    // goes in this directory, so nothing has to be asked over and over.
    if (Ssh::makeRuntimeDirectory())
        m_connections.addPath(Ssh::runtimeDirectory());
    m_retry.setSingleShot(true);
    m_retry.setInterval(300);
    connect(&m_connections, &QFileSystemWatcher::directoryChanged, this, [this] {
        m_again = true;
        if (!m_process)
            m_retry.start();
    });
    connect(&m_retry, &QTimer::timeout, this, &ServerStats::start);
    m_silence.setSingleShot(true);
    m_silence.setInterval(5000);
    connect(&m_silence, &QTimer::timeout, this, [this] {
        m_stale = true;
        emit changed();
    });
}

ServerStats::~ServerStats() { stop(); }

void ServerStats::setHost(const QString &host) {
    if (host == m_host)
        return;
    stop();
    m_host = host;
    m_values.clear();
    emit hostChanged();
    emit changed();
    start();
}

void ServerStats::start() {
    if (m_process || m_host.isEmpty() || unsupported())
        return;
    m_again = false;
    m_line.clear();
    m_started = m_inRound = false;
    m_busy = m_all = -1;
    m_next.clear();
    m_process = new QProcess(this);
    m_process->setStandardInputFile(QProcess::nullDevice());
    m_process->setStandardErrorFile(QProcess::nullDevice());
    connect(m_process, &QProcess::readyReadStandardOutput, this, [this] { take(m_process->readAllStandardOutput()); });
    connect(m_process, &QProcess::finished, this, [this](int code, QProcess::ExitStatus status) {
        ended(code, status == QProcess::CrashExit);
    });
    connect(m_process, &QProcess::errorOccurred, this, [this](QProcess::ProcessError error) {
        if (error == QProcess::FailedToStart)
            ended(255, false);
    });
    m_process->start(m_program, {"stats", m_host});
}

void ServerStats::stop() {
    m_retry.stop();
    m_silence.stop();
    m_stale = false;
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

void ServerStats::ended(int code, bool crashed) {
    // 255 is ssh's own: no connection. Anything else is the server's answer.
    if (!crashed && code != 255 && !m_started)
        m_unsupported << m_host;
    m_process->deleteLater();
    m_process = nullptr;
    m_silence.stop();
    m_stale = !m_values.isEmpty();
    emit changed();
    if (m_again)
        m_retry.start();
}

void ServerStats::take(const QByteArray &bytes) {
    m_line += bytes;
    qsizetype from = 0;
    for (qsizetype end; (end = m_line.indexOf('\n', from)) >= 0; from = end + 1)
        read(m_line.mid(from, end - from).trimmed());
    m_line.remove(0, from);
    // No line of it is near that long, whatever the server is up to.
    if (m_line.size() > 65536)
        m_line.clear();
}

void ServerStats::read(const QByteArray &line) {
    // A shell's startup files may print something first.
    if (!m_started) {
        m_started = line == "molo-stats";
        return;
    }
    if (line == "@") {
        m_inRound = true;
        m_memory.clear();
        m_disks.clear();
        m_devices.clear();
        return;
    }
    const QString text = QString::fromUtf8(line).simplified();
    const QStringList words = text.split(' ');
    if (!m_inRound) {
        if (text.startsWith("model name"))
            m_next["model"] = text.section(':', 1).trimmed().left(80);
        else if (words.size() == 2 && words[0] == "cores")
            m_next["cores"] = std::clamp(words[1].toInt(), 0, 9999);
        return;
    }
    if (line == ".") {
        m_inRound = false;
        const auto bytes = [&](const char *key) { return m_memory.value(key).toDouble(); };
        // Old kernels don't say how much is available.
        const double free = m_memory.contains("MemAvailable") ? bytes("MemAvailable") : bytes("MemFree") + bytes("Buffers") + bytes("Cached");
        m_next["memoryTotal"] = bytes("MemTotal");
        m_next["memoryUsed"] = std::clamp(bytes("MemTotal") - free, 0.0, bytes("MemTotal"));
        m_next["swapTotal"] = bytes("SwapTotal");
        m_next["swapUsed"] = std::clamp(bytes("SwapTotal") - bytes("SwapFree"), 0.0, bytes("SwapTotal"));
        // The system's first, then the biggest.
        std::stable_sort(m_disks.begin(), m_disks.end(), [](const QVariant &a, const QVariant &b) {
            const QVariantMap one = a.toMap(), other = b.toMap();
            const bool root = one["place"] == "/", otherRoot = other["place"] == "/";
            return root != otherRoot ? root : one["total"].toDouble() > other["total"].toDouble();
        });
        m_next["disks"] = m_disks;
        m_values = m_next;
        m_stale = false;
        m_silence.start();
        emit changed();
    } else if (words[0] == "cpu" && words.size() >= 5) {
        // user nice system idle iowait irq softirq steal; the guests' time
        // that follows is in user already.
        qint64 all = 0;
        for (int i = 1; i < std::min<int>(9, int(words.size())); ++i)
            all += words[i].toLongLong();
        const qint64 busy = all - words[4].toLongLong() - (words.size() > 5 ? words[5].toLongLong() : 0);
        const bool known = m_all >= 0 && all > m_all;
        m_next["cpu"] = known ? std::clamp(double(busy - m_busy) / double(all - m_all), 0.0, 1.0) : m_next.value("cpu", -1.0);
        m_busy = busy;
        m_all = all;
    } else if (words[0] == "load" && words.size() >= 4) {
        m_next["load"] = QStringList(words.mid(1, 3)).join("  ").left(40);
    } else if (words.size() == 3 && words[0].endsWith(':') && words[2] == "kB") {
        m_memory[words[0].chopped(1)] = std::max(0.0, words[1].toDouble()) * 1024;
    } else {
        readDisk(text);
    }
}

void ServerStats::readDisk(const QString &line) {
    static const QRegularExpression columns("^(.+?) (\\d+) (\\d+) (\\d+) (\\d+)% (/.*)$");
    const auto match = columns.match(line);
    if (!match.hasMatch() || m_disks.size() >= 32)
        return;
    const QString device = match.captured(1), place = match.captured(6).left(200);
    const double total = match.captured(2).toDouble() * 1024;
    // What lives in memory, images of packages, layers of containers and the
    // firmware's partition aren't disks anybody runs out of. The root is one
    // whatever it is on.
    static const QRegularExpression notADisk("^(/dev/loop.*|[a-z]*tmpfs|udev|dev|run|none|shm|overlay|efivarfs)$");
    static const QRegularExpression notAPlace("^(/dev|/run|/sys|/proc|/snap|/boot/efi|/efi)(/|$)");
    if (total <= 0 || (place != "/" && (notADisk.match(device).hasMatch() || notAPlace.match(place).hasMatch())))
        return;
    // One disk can be in several places.
    if (m_devices.contains(device))
        return;
    m_devices << device;
    m_disks << QVariantMap{{"place", place}, {"used", match.captured(3).toDouble() * 1024}, {"total", total},
                           {"share", std::clamp(match.captured(5).toDouble() / 100, 0.0, 1.0)}};
}
