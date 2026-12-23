#include "ssh.h"

#include <QDir>
#include <QFile>
#include <QRegularExpression>
#include <QStandardPaths>
#include <cerrno>
#include <cstdio>
#include <cstring>
#include <fcntl.h>
#include <termios.h>
#include <unistd.h>
#include <vector>

#include "secrets.h"

namespace {

constexpr auto askpassVariable = "MOLO_ASKPASS_IDENTITY";

// Only this user can enter it: whoever reaches a shared connection's socket
// is logged in.
QString runtimeDirectory() {
    return QStandardPaths::writableLocation(QStandardPaths::RuntimeLocation) + "/molo";
}

// Marks that the ssh with this process id has already been given the stored
// password, so a refused one isn't sent again and again.
QString triedFile(qint64 ssh) { return runtimeDirectory() + "/tried-" + QString::number(ssh); }

// ssh splits the option at spaces unless a path is quoted.
QString quoted(const QString &path) { return '"' + path + '"'; }

int askInTerminal(const QString &prompt) {
    const int tty = open("/dev/tty", O_RDWR | O_CLOEXEC);
    if (tty < 0)
        return 1;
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

int Ssh::connect(const QString &hostId, const QString &program) {
    const QString directory = Store::defaultDirectory();
    Store store;
    QString error;
    if (!Store::load(directory, &store, &error)) {
        fprintf(stderr, "molo: %s: %s\n", qPrintable(Store::file(directory)), qPrintable(error));
        return 1;
    }
    const Host *host = store.host(hostId);
    if (!host) {
        fprintf(stderr, "molo: no host with the id %s\n", qPrintable(hostId));
        return 1;
    }

    const QString runtime = runtimeDirectory();
    if (!QDir().mkpath(runtime)
        || !QFile::setPermissions(runtime, QFile::ReadOwner | QFile::WriteOwner | QFile::ExeOwner)) {
        fprintf(stderr, "molo: cannot create %s\n", qPrintable(runtime));
        return 1;
    }

    qputenv("TERM", "xterm-256color");
    qputenv("SSH_ASKPASS", QFile::encodeName(program));
    qputenv("SSH_ASKPASS_REQUIRE", "force");
    // Set even when it is empty: it is also what tells the askpass call apart.
    qputenv(askpassVariable, host->identity.isEmpty() ? QByteArray("none") : host->identity.toUtf8());
    // exec keeps the process id, so a marker left by an older ssh goes first.
    QFile::remove(triedFile(getpid()));

    std::vector<QByteArray> bytes{"ssh"};
    for (const QString &argument : arguments(*host, directory, runtimeDirectory()))
        bytes.push_back(argument.toLocal8Bit());
    std::vector<char *> argv;
    for (QByteArray &argument : bytes)
        argv.push_back(argument.data());
    argv.push_back(nullptr);
    execvp("ssh", argv.data());
    fprintf(stderr, "molo: cannot run ssh: %s\n", strerror(errno));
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
