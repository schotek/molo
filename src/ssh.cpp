#include "ssh.h"

#include <QDir>
#include <QFile>
#include <QProcess>
#include <QRegularExpression>
#include <QStandardPaths>
#include <cerrno>
#include <cstdio>
#include <cstring>
#include <csignal>
#include <fcntl.h>
#include <poll.h>
extern "C" { // glibc's header leaves it to those who include it.
#include <sys/pidfd.h>
}
#include <sys/wait.h>
#include <termios.h>
#include <unistd.h>
#include <vector>

#include "secrets.h"
#include "sshtalk.h"

namespace {

constexpr auto askpassVariable = "MOLO_ASKPASS_IDENTITY";
// Set when a window shows how far the connection is.
constexpr auto progressVariable = "MOLO_PROGRESS";

// Tells the window, as a title of the terminal it runs. It takes no room there.
void tell(int terminal, const QByteArray &phase) {
    const QByteArray title = "\033]2;molo:" + phase + "\007";
    if (write(terminal, title.constData(), size_t(title.size())) < 0)
        return;
}

// Marks that the ssh with this process id has already been given the stored
// password, so a refused one isn't sent again and again.
QString triedFile(qint64 ssh) { return Ssh::runtimeDirectory() + "/tried-" + QString::number(ssh); }

// ssh splits the option at spaces unless a path is quoted.
QString quoted(const QString &path) { return '"' + path + '"'; }

int askInTerminal(const QString &prompt) {
    const int tty = open("/dev/tty", O_RDWR | O_CLOEXEC);
    if (tty < 0)
        return 1;
    // The question has to be seen.
    if (qEnvironmentVariableIsSet(progressVariable))
        tell(tty, "says");
    const QByteArray question = prompt.toUtf8();
    termios before;
    const bool hide = !Ssh::echoes(prompt) && tcgetattr(tty, &before) == 0;
    if (hide) {
        termios silent = before;
        silent.c_lflag &= ~tcflag_t(ECHO);
        silent.c_lflag |= ICANON | ISIG;
        tcsetattr(tty, TCSAFLUSH, &silent);
    }
    bool ok = write(tty, question.constData(), size_t(question.size())) == question.size();
    QByteArray answer;
    char c = 0;
    while (ok) {
        const ssize_t got = read(tty, &c, 1);
        if (got < 0 && errno == EINTR)
            continue;
        if (got <= 0)
            ok = false;
        else if (c == '\n')
            break;
        else
            answer += c;
    }
    if (hide) {
        tcsetattr(tty, TCSAFLUSH, &before);
        ok = write(tty, "\n", 1) == 1 && ok;
    }
    close(tty);
    if (!ok)
        return 1;
    fwrite(answer.constData(), 1, size_t(answer.size()), stdout);
    fputc('\n', stdout);
    return 0;
}

} // namespace

QStringList Ssh::arguments(const Host &host, const QString &dataDirectory, const QString &controlDirectory) {
    QStringList arguments{"-p", QString::number(host.port)};
    if (!host.username.isEmpty())
        arguments << "-l" << host.username;
    arguments << "-o" << "UserKnownHostsFile=" + quoted(dataDirectory + "/known_hosts") + ' '
                             + quoted(QDir::homePath() + "/.ssh/known_hosts")
              << "-o" << "ServerAliveInterval=15"
              << "-o" << "ControlMaster=auto"
              << "-o" << "ControlPath=" + quoted(controlDirectory + "/%C")
              << "-o" << "ControlPersist=60"
              // An address that starts with a dash is never an option.
              << "--" << host.address;
    return arguments;
}

bool Ssh::asksForPassword(const QString &prompt) {
    // "user@host's password: ", or "(user@host) Password: " when the server
    // asks through keyboard-interactive.
    static const QRegularExpression password("^(?:\\([^)]*\\) ?|[^ ]+'s )?password: ?$",
                                             QRegularExpression::CaseInsensitiveOption);
    return password.match(prompt).hasMatch();
}

bool Ssh::echoes(const QString &prompt) { return prompt.contains("(yes/no") || prompt.contains("'yes', 'no'"); }

QStringList Ssh::tunnelArguments(const Tunnel &tunnel, const Host &host, const QString &dataDirectory, const QString &program) {
    // For the shell ssh runs it in, and for ssh, which looks for %.
    const auto shellQuoted = [](QString text) { return '\'' + text.replace('%', "%%").replace('\'', "'\\''") + '\''; };
    // An IPv6 address needs brackets to keep its colons to itself.
    const auto bracketed = [](const QString &address) { return address.contains(':') ? '[' + address + ']' : address; };
    const QString forward = bracketed(tunnel.bindAddress) + ':' + QString::number(tunnel.bindPort) + ':'
                            + bracketed(tunnel.targetAddress) + ':' + QString::number(tunnel.targetPort);
    QStringList arguments{"-N", tunnel.remote ? "-R" : "-L", forward,
                          "-o", "ExitOnForwardFailure=yes",
                          // Nobody is there to type another.
                          "-o", "NumberOfPasswordPrompts=1",
                          // Runs once logged in, which is when the tunnel is up.
                          "-o", "PermitLocalCommand=yes", "-o", "LocalCommand=" + shellQuoted(program) + " tunnel opened " + shellQuoted(tunnel.id),
                          "-o", "ConnectTimeout=20"};
    // A connection of its own, so it neither ends with a terminal's nor keeps
    // one open. ssh takes the first value it sees for an option.
    arguments << "-o" << "ControlMaster=no" << "-o" << "ControlPath=none";
    return arguments + Ssh::arguments(host, dataDirectory, runtimeDirectory());
}

QString Ssh::runtimeDirectory() {
    return QStandardPaths::writableLocation(QStandardPaths::RuntimeLocation) + "/molo";
}

bool Ssh::makeRuntimeDirectory() {
    const QString runtime = runtimeDirectory();
    return QDir().mkpath(runtime) && QFile::setPermissions(runtime, QFile::ReadOwner | QFile::WriteOwner | QFile::ExeOwner);
}

void Ssh::clearMarkers(const QString &directory) {
    const QDir runtime(directory);
    for (const QString &name : runtime.entryList({"tried-*"}, QDir::Files)) {
        bool number = false;
        const pid_t ssh = name.mid(int(qstrlen("tried-"))).toInt(&number);
        if (number && ssh > 0 && kill(ssh, 0) != 0 && errno == ESRCH)
            QFile::remove(runtime.filePath(name));
    }
}

QString Ssh::tunnelFile(const QString &tunnel, const QString &kind) {
    return runtimeDirectory() + "/tunnel-" + tunnel + '.' + kind;
}

QString Ssh::lastWords(const QString &tunnel) {
    QFile log(tunnelFile(tunnel, "log"));
    if (!log.open(QIODevice::ReadOnly))
        return {};
    // The end is enough, however much a server's banner says.
    if (log.size() > 4096)
        log.seek(log.size() - 4096);
    const QStringList lines = QString::fromUtf8(log.readAll()).split(QRegularExpression("[\\r\\n]+"), Qt::SkipEmptyParts);
    return lines.isEmpty() ? QString() : lines.last().trimmed().left(300);
}

bool Ssh::isFinal(const QString &lastWords) {
    return lastWords.contains("Permission denied") || lastWords.contains("Host key verification failed")
           || lastWords.contains("Too many authentication failures");
}

namespace {

// Becomes ssh. Returns only when that fails.
int become(const Host &host, const QStringList &arguments, const QString &program) {
    if (!Ssh::makeRuntimeDirectory()) {
        fprintf(stderr, "molo: cannot create %s\n", qPrintable(Ssh::runtimeDirectory()));
        return 1;
    }
    qputenv("SSH_ASKPASS", QFile::encodeName(program));
    qputenv("SSH_ASKPASS_REQUIRE", "force");
    // Set even when it is empty: it is also what tells the askpass call apart.
    qputenv(askpassVariable, host.identity.isEmpty() ? QByteArray("none") : host.identity.toUtf8());
    // exec keeps the process id, so a marker left by an older ssh goes first.
    QFile::remove(triedFile(getpid()));
    Ssh::clearMarkers(Ssh::runtimeDirectory());

    std::vector<QByteArray> bytes{"ssh"};
    for (const QString &argument : arguments)
        bytes.push_back(argument.toLocal8Bit());
    std::vector<char *> argv;
    for (QByteArray &argument : bytes)
        argv.push_back(argument.data());
    argv.push_back(nullptr);
    execvp("ssh", argv.data());
    fprintf(stderr, "molo: cannot run ssh: %s\n", strerror(errno));
    return 1;
}

// Runs ssh and stays beside it, to tell the window how far it is. ssh's own
// words pass through; what the server's side says never comes this way.
int runWithProgress(const Host &host, const QStringList &arguments, const QString &program) {
    int ends[2];
    if (pipe2(ends, O_CLOEXEC) != 0)
        return become(host, arguments, program);
    const pid_t ssh = fork();
    if (ssh < 0) {
        close(ends[0]);
        close(ends[1]);
        return become(host, arguments, program);
    }
    if (ssh == 0) {
        qputenv(progressVariable, "1");
        dup2(ends[1], STDERR_FILENO);
        _exit(become(host, QStringList{"-v"} + arguments, program));
    }
    close(ends[1]);
    // Ctrl+C is for ssh, whose end is then the end of this too.
    signal(SIGINT, SIG_IGN);
    signal(SIGQUIT, SIG_IGN);

    SshTalk talk;
    const auto pass = [](const QByteArray &text) {
        if (text.isEmpty())
            return;
        tell(STDERR_FILENO, "says");
        for (qsizetype at = 0; at < text.size();) {
            const ssize_t wrote = write(STDERR_FILENO, text.constData() + at, size_t(text.size() - at));
            if (wrote < 0 && errno == EINTR)
                continue;
            if (wrote <= 0)
                return;
            at += wrote;
        }
    };
    // False once there is nothing more to come.
    const auto hear = [&] {
        char bytes[4096];
        const ssize_t got = read(ends[0], bytes, sizeof bytes);
        if (got <= 0)
            return got < 0 && errno == EINTR;
        QByteArray text;
        for (const QString &phase : talk.take(QByteArray(bytes, got), &text))
            tell(STDERR_FILENO, phase.toLatin1());
        pass(text);
        return true;
    };

    const int ended = pidfd_open(ssh, 0);
    pollfd waits[] = {{ends[0], POLLIN, 0}, {ended, POLLIN, 0}};
    while (ended >= 0) {
        const int ready = poll(waits, 2, talk.holds() ? 200 : -1);
        if (ready < 0 && errno != EINTR)
            break;
        if (ready == 0) {
            // A line without an end, such as a question, isn't kept back.
            pass(talk.flush());
            if (talk.holds())
                poll(waits, 2, -1);
        }
        if (ready > 0 && waits[0].revents && !hear())
            waits[0].fd = -1;
        if (ready > 0 && waits[1].revents)
            break;
    }
    int status = 0;
    while (waitpid(ssh, &status, 0) < 0 && errno == EINTR) {}
    // What it said last. The connection may go on for other terminals and keep
    // its end open, so this doesn't wait for more.
    pollfd rest{ends[0], POLLIN, 0};
    while (waits[0].fd >= 0 && poll(&rest, 1, 0) > 0 && (rest.revents & POLLIN) && hear()) {}
    pass(talk.flush());
    if (talk.keyChanged()) {
        tell(STDERR_FILENO, "changed");
        // The terminal takes a moment to pass a title on, and stops at the end.
        usleep(150000);
    }
    return WIFEXITED(status) ? WEXITSTATUS(status) : 255;
}

bool loadStore(Store *store) {
    QString error;
    if (Store::load(Store::defaultDirectory(), store, &error))
        return true;
    fprintf(stderr, "molo: %s: %s\n", qPrintable(Store::file(Store::defaultDirectory())), qPrintable(error));
    return false;
}

} // namespace

int Ssh::connect(const QString &hostId, const QString &program, bool progress) {
    Store store;
    if (!loadStore(&store))
        return 1;
    const Host *host = store.host(hostId);
    if (!host) {
        fprintf(stderr, "molo: no host with the id %s\n", qPrintable(hostId));
        return 1;
    }
    qputenv("TERM", "xterm-256color");
    const QStringList ssh = arguments(*host, Store::defaultDirectory(), runtimeDirectory());
    return progress ? runWithProgress(*host, ssh, program) : become(*host, ssh, program);
}

int Ssh::runTunnel(const QString &tunnelId, const QString &program) {
    // systemd starts it again after every failure. That is for one that has
    // worked; one that never did stays failed, with its reason in the log.
    if (QFile::exists(tunnelFile(tunnelId, "tried"))
        && (!QFile::exists(tunnelFile(tunnelId, "up")) || isFinal(lastWords(tunnelId))))
        return giveUpCode;
    if (makeRuntimeDirectory()) {
        QFile tried(tunnelFile(tunnelId, "tried"));
        if (!tried.open(QIODevice::WriteOnly))
            return giveUpCode;
        // A server that is away for days adds a line a minute.
        QFile log(tunnelFile(tunnelId, "log"));
        if (log.size() > 65536)
            log.resize(0);
    }

    Store store;
    if (!loadStore(&store))
        return 1;
    for (const Tunnel &tunnel : store.tunnels) {
        const Host *host = store.host(tunnel.host);
        if (tunnel.id == tunnelId && host)
            return become(*host, tunnelArguments(tunnel, *host, Store::defaultDirectory(), program), program);
    }
    fprintf(stderr, "molo: no tunnel with the id %s\n", qPrintable(tunnelId));
    return 1;
}

bool Ssh::isAskpass() { return qEnvironmentVariableIsSet(askpassVariable); }

int Ssh::askpass(const QString &prompt) {
    const QString tried = triedFile(getppid());
    if (asksForPassword(prompt) && !QFile::exists(tried)) {
        QString error;
        const QByteArray password = Secrets::lookup(qEnvironmentVariable(askpassVariable), &error).toUtf8();
        if (!error.isEmpty())
            fprintf(stderr, "molo: keyring: %s\r\n", qPrintable(error));
        QFile marker(tried);
        if (!password.isEmpty() && marker.open(QIODevice::WriteOnly)) {
            fwrite(password.constData(), 1, size_t(password.size()), stdout);
            fputc('\n', stdout);
            return 0;
        }
    }
    return askInTerminal(prompt);
}

int Ssh::runSftp(const QString &hostId, const QString &program, bool progress) {
    Store store;
    if (!loadStore(&store))
        return 1;
    const Host *host = store.host(hostId);
    if (!host) {
        fprintf(stderr, "molo: no host with the id %s\n", qPrintable(hostId));
        return 1;
    }
    // Without a terminal, so the askpass fails instead of asking in the one
    // Molo may have been started from.
    setsid();
    return become(*host, (progress ? QStringList{"-v"} : QStringList())
                             + QStringList{"-s", "-o", "NumberOfPasswordPrompts=1", "-o", "ConnectTimeout=20"}
                             + arguments(*host, Store::defaultDirectory(), runtimeDirectory()) + QStringList{"sftp"}, program);
}

int Ssh::runCommand(const QString &hostId, const QString &command, const QString &program) {
    Store store;
    if (!loadStore(&store))
        return 1;
    const Host *host = store.host(hostId);
    if (!host) {
        fprintf(stderr, "molo: no host with the id %s\n", qPrintable(hostId));
        return 1;
    }
    setsid();
    // A command that starts with a dash could be taken for an option, and some
    // of those run things on this computer. The -- before the address, which
    // arguments() has, keeps ssh from looking for any after it.
    return become(*host, QStringList{"-T", "-o", "NumberOfPasswordPrompts=1", "-o", "ConnectTimeout=20"}
                             + arguments(*host, Store::defaultDirectory(), runtimeDirectory()) + QStringList{command}, program);
}

int Ssh::runStats(const QString &hostId, const QString &command, const QString &program) {
    Store store;
    if (!loadStore(&store))
        return 1;
    const Host *host = store.host(hostId);
    if (!host)
        return 1;
    const QStringList there = arguments(*host, Store::defaultDirectory(), runtimeDirectory());
    QProcess check;
    check.setStandardErrorFile(QProcess::nullDevice());
    check.start("ssh", QStringList{"-O", "check"} + there);
    if (!check.waitForFinished(5000) || check.exitStatus() != QProcess::NormalExit || check.exitCode() != 0)
        return 255;
    setsid();
    // If the connection went just now, ssh would make one of its own. Then it
    // has no way to log in, so nothing is asked and no password is sent.
    return become(*host, QStringList{"-T", "-o", "BatchMode=yes", "-o", "PreferredAuthentications=none", "-o", "ConnectTimeout=5",
                                     "-o", "ControlMaster=no"} + there + QStringList{command}, program);
}
