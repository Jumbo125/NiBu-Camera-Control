#include "backend.h"

#include <QCoreApplication>
#include <QDateTime>
#include <QDesktopServices>
#include <QElapsedTimer>
#include <QFile>
#include <QFileInfo>
#include <QJsonDocument>
#include <QLockFile>
#include <QNetworkReply>
#include <QNetworkProxy>
#include <unistd.h>
#include <signal.h>
#include <QSaveFile>
#include <QStandardPaths>
#include <QSysInfo>
#include <QTemporaryDir>
#include <memory>

namespace {
const auto pythonDir = QStringLiteral("booth/tools/python_portable/");
const auto apiDir = QStringLiteral("booth/tools/camerabridge/APIServer/");

QString launcherEntry()
{
    const auto wrapper = qEnvironmentVariable("NIBU_LAUNCHER_ENTRY");
    return wrapper.isEmpty() ? QCoreApplication::applicationFilePath() : wrapper;
}

int port(const QJsonObject &object, const QStringList &keys, int fallback = 0)
{
    for (const auto &key : keys) {
        const auto value = object.value(key);
        const int number = value.isString() ? value.toString().toInt() : value.toInt();
        if (number > 0 && number <= 65535)
            return number;
    }
    return fallback;
}

QString desktopArgument(QString value)
{
    value.replace("%", "%%");
    value.replace("\\", "\\\\");
    for (const auto ch : {'"', '`', '$'})
        value.replace(ch, QString("\\") + ch);
    value.replace("\\", "\\\\");
    return '"' + value + '"';
}

QString runtimeArchitecture()
{
    const auto architecture = QSysInfo::currentCpuArchitecture().toLower();
    if (architecture == "x86_64" || architecture == "amd64")
        return "amd64";
    if (architecture == "aarch64" || architecture == "arm64")
        return "arm64";
    return {};
}

QString portablePython(const QDir &root)
{
    const auto architecture = runtimeArchitecture();
    return architecture.isEmpty() ? QString() : root.filePath(pythonDir + "python_linux_" + architecture + "/bin/python3");
}

bool hasCaddy(const QDir &root)
{
    const auto architecture = runtimeArchitecture();
    QStringList candidates;
    if (architecture == "amd64")
        candidates << "caddy_Amd" << "caddy_amd";
    else if (architecture == "arm64")
        candidates << "caddy_arm";
    candidates << "caddy";
    for (const auto &candidate : candidates) {
        const QFileInfo file(root.filePath(candidate));
        if (file.isFile() && file.isExecutable())
            return true;
    }
    return !QStandardPaths::findExecutable("caddy").isEmpty();
}
}

QJsonObject readJson(const QString &path)
{
    QFile file(path);
    if (!file.open(QIODevice::ReadOnly))
        return {};
    return QJsonDocument::fromJson(file.readAll()).object();
}

bool writeFile(const QString &path, const QByteArray &data)
{
    QSaveFile file(path);
    return file.open(QIODevice::WriteOnly) && file.write(data) == data.size() && file.commit();
}

Backend::Backend(const QString &path)
    : root(path), config(root.filePath("launcher/launcher_config.ini"), QSettings::IniFormat)
{
    network.setProxy(QNetworkProxy::NoProxy);
}

QString Backend::script(const QString &name) const
{
    return root.filePath("launcher/" + name + ".sh");
}

Ports Backend::ports() const
{
    const auto caddy = readJson(root.filePath("launcher/caddy_port.json"));
    const auto binary = QFileInfo(root.filePath(config.value("backend/api_binary",
        apiDir + "Photobox.Bridge.ApiServer").toString()));
    const auto api = readJson(binary.dir().filePath("ApiServer_settings.json"));
    const auto python = readJson(root.filePath(pythonDir + "server_config.json"));
    return {
        port(caddy, {"CADDY_PORT", "caddy_port", "caddyPort"}, 8050),
        port(api.value("Bridge").toObject(), {"Port"}, port(api, {"Bridge.Port", "Port"}, 8052)),
        port(python, {"Python_ServerPort", "ServerPort", "port"}, 8053),
        port(python, {"WatchdogPort"}, 8054)
    };
}

QStringList Backend::preflight() const
{
    QStringList errors;
    for (const auto &path : {QString("Caddy/Caddyfile"), pythonDir + "python_server.py",
                             pythonDir + "watchdog_server.py"}) {
        const QFileInfo file(root.filePath(path));
        if (!file.isFile() || !file.isReadable())
            errors << "Datei fehlt oder ist nicht lesbar: " + root.filePath(path);
    }
    if (!hasCaddy(root)) {
        errors << "Programm fehlt: caddy";
    }
    const auto python = portablePython(root);
    if ((python.isEmpty() || !QFileInfo(python).isExecutable())
        && !QFileInfo(root.filePath(pythonDir + ".venv/bin/python")).isExecutable()
        && !QFileInfo(root.filePath("python3")).isExecutable()
        && QStandardPaths::findExecutable("python3").isEmpty()) {
        errors << "Python-Interpreter fehlt oder ist nicht ausführbar.";
    }
    if (!QFileInfo::exists(script("start")) && config.value("backend/target").toString().isEmpty()) {
        const auto api = root.filePath(config.value("backend/api_binary",
            apiDir + "Photobox.Bridge.ApiServer").toString());
        if (!QFileInfo(api).isExecutable())
            errors << "Bridge API fehlt oder ist nicht ausführbar: " + api;
    }
    const auto server = readJson(root.filePath(pythonDir + "server_config.json"));
    if (server.isEmpty()) {
        errors << "server_config.json fehlt oder enthält keine gültige Konfiguration.";
    } else {
        for (const auto &key : {"Python_ServerPort", "WatchdogPort"}) {
            if (!port(server, {key}))
                errors << QString("Ungültiger oder fehlender Port: %1").arg(key);
        }
        if (server.value("AuthKey").toString().trimmed().isEmpty())
            errors << "AuthKey fehlt in server_config.json.";
    }
    return errors;
}

void Backend::status(std::function<void(std::array<Health, 4>)> done)
{
    const auto p = ports();
    auto result = std::make_shared<std::array<Health, 4>>(std::array<Health, 4>{{
        {"Caddy", p.caddy, false, false, {}}, {"Bridge API", p.bridge, false, false, {}},
        {"Python", p.python, false, false, {}}, {"Py-Rescue", p.watchdog, false, false, {}}
    }});
    const std::array<QString, 4> names = {"caddy", "Photobox.Bridge.ApiServer",
                                          "python_server.py", "watchdog_server.py"};
    const QDir proc("/proc");
    for (const auto &entry : proc.entryList(QDir::Dirs | QDir::NoDotAndDotDot)) {
        if (!entry.toInt())
            continue;
        QFile file(proc.filePath(entry + "/cmdline"));
        if (!file.open(QIODevice::ReadOnly))
            continue;
        const auto args = file.read(32768).split('\0');
        for (const auto &arg : args) {
            const auto name = QFileInfo(QString::fromLocal8Bit(arg)).fileName();
            for (size_t i = 0; i < names.size(); ++i)
                (*result)[i].running |= name == names[i] || (i == 1 && name == names[i] + ".dll");
        }
    }

    const std::array<int, 4> httpPorts = {p.caddy, p.bridge, p.caddy, p.watchdog};
    const std::array<QString, 4> paths = {"/watchdog/_health.txt", "/api/status", "/pyapi/ping", "/ping"};
    const std::array<QString, 4> settings = {"caddy_ms", "bridge_ms", "python_ms", "watchdog_ms"};
    const std::array<int, 4> defaults = {1200, 5000, 2000, 1200};
    auto pending = std::make_shared<int>(4);
    for (size_t i = 0; i < paths.size(); ++i) {
        QNetworkRequest request(QUrl(QString("http://127.0.0.1:%1%2").arg(httpPorts[i]).arg(paths[i])));
        request.setAttribute(QNetworkRequest::RedirectPolicyAttribute, QNetworkRequest::ManualRedirectPolicy);
        auto *reply = network.get(request);
        const int timeout = qBound(100, config.value("timeouts/" + settings[i], defaults[i]).toInt(), 60000);
        QTimer::singleShot(timeout, reply, [reply] { if (reply->isRunning()) reply->abort(); });
        connect(reply, &QNetworkReply::finished, this, [reply, result, pending, done, i] {
            auto &state = (*result)[i];
            const int code = reply->attribute(QNetworkRequest::HttpStatusCodeAttribute).toInt();
            const auto body = reply->readAll().trimmed();
            const bool validBody = i == 1 || (i == 0 ? body.toUpper().contains("OK")
                : QJsonDocument::fromJson(body).object().value("ok").toBool());
            state.healthy = reply->error() == QNetworkReply::NoError
                && code >= 200 && code < 300 && validBody;
            state.detail = reply->url().path() + " · " + (code ? QString("HTTP %1").arg(code)
                                                               : reply->errorString());
            if (code >= 200 && code < 300 && !state.healthy && reply->error() == QNetworkReply::NoError)
                state.detail += " · Unerwartete Antwort";
            reply->deleteLater();
            if (--*pending == 0)
                done(*result);
        });
    }
}

void Backend::command(const QString &program, const QStringList &args, int seconds, Done done, Log log)
{
    auto *process = new QProcess(this);
    auto *timeout = new QTimer(process);
    timeout->setSingleShot(true);
    auto output = std::make_shared<QByteArray>();
    auto error = std::make_shared<QString>();
    process->setWorkingDirectory(root.absolutePath());
    process->setChildProcessModifier([] {
        if (::setsid() == -1)
            ::_exit(125);
    });
    auto env = QProcessEnvironment::systemEnvironment();
    env.insert("PHOTOBOX_ROOT", root.absolutePath());
    env.insert("NIBU_LAUNCHER", launcherEntry());
    env.insert("CADDY_PORT", QString::number(ports().caddy));
    env.insert("NIBU_BACKEND_TARGET", config.value("backend/target").toString());
    env.insert("NIBU_API_BINARY", root.filePath(config.value("backend/api_binary",
        apiDir + "Photobox.Bridge.ApiServer").toString()));
    process->setProcessEnvironment(env);
    const auto read = [process, output, log] {
        const auto stdoutData = process->readAllStandardOutput();
        const auto stderrData = process->readAllStandardError();
        *output += stdoutData;
        if (output->size() > 1024 * 1024)
            output->remove(0, output->size() - 1024 * 1024);
        for (const auto &data : {stdoutData, stderrData}) {
            if (log && !data.trimmed().isEmpty())
                log(QString::fromUtf8(data).trimmed());
        }
    };
    const auto complete = [process, timeout, output, error, done, read](int code) {
        timeout->stop();
        read();
        process->deleteLater();
        done({code, *output, *error});
    };
    connect(process, &QProcess::readyReadStandardOutput, this, read);
    connect(process, &QProcess::readyReadStandardError, this, read);
    connect(process, &QProcess::finished, this, [complete, error](int code, QProcess::ExitStatus status) {
        if (status == QProcess::CrashExit && error->isEmpty())
            *error = "Prozess wurde abgebrochen.";
        complete(status == QProcess::NormalExit ? code : -1);
    });
    connect(process, &QProcess::errorOccurred, this, [process, error, complete](QProcess::ProcessError type) {
        if (type == QProcess::FailedToStart) {
            *error = process->errorString();
            complete(-1);
        }
    });
    connect(timeout, &QTimer::timeout, this, [process, error] {
        *error = "Zeitlimit überschritten.";
        const auto pid = process->processId();
        if (pid > 0)
            ::kill(-static_cast<pid_t>(pid), SIGKILL);
        process->kill();
    });
    process->start(program, args);
    timeout->start(seconds * 1000);
}

void Backend::run(const QString &name, const QStringList &args, Done done, Log log)
{
    auto path = script(name);
    if (!QFileInfo::exists(path))
        path = QDir(QCoreApplication::applicationDirPath()).filePath("launcher/" + name + ".sh");
    const auto scriptArgs = args;
    if (!QFileInfo(path).isReadable()) {
        done({-1, {}, "Skript fehlt: " + path});
        return;
    }
    QString program = "/bin/bash";
    QStringList arguments{path};
    arguments += scriptArgs;
    const bool elevate = config.value("elevation/" + name, false).toBool() && ::getuid() != 0;
    if (elevate && (name == "check_firewall" || name.startsWith("firewall_"))) {
        // sudo setzt die Umgebung zurück, deshalb gehen Pfade als Argumente mit.
        arguments.insert(1, "--root");
        arguments.insert(2, root.absolutePath());
        arguments.insert(3, "--launcher");
        arguments.insert(4, launcherEntry());
    }
    const int seconds = name == "install" ? 600 : name == "uninstall" ? 300
                        : name == "start" ? 90 : 30;
    const auto finish = [done](RunResult result) {
        if (result.code == 126 && result.error.isEmpty())
            result.error = "Ausführung abgebrochen oder Zugriff verweigert.";
        if (result.code == 127 && result.error.isEmpty())
            result.error = "Befehl fehlt oder konnte nicht gestartet werden.";
        auto status = QJsonDocument::fromJson(result.output).object();
        if (status.isEmpty()) {
            const auto output = result.output.trimmed();
            status = QJsonDocument::fromJson(output.mid(output.lastIndexOf('\n') + 1)).object();
        }
        const auto allOk = status.value("allOk");
        if (result.code == 0 && allOk.isBool() && !allOk.toBool())
            result.error = "Skript meldet allOk=false.";
        done(result);
    };
    if (!elevate) {
        command(program, arguments, seconds, finish, log);
        return;
    }

    // Administratoraktion: Terminalfenster mit sudo. Die Ausgabe des Skripts und sein
    // Exit-Code landen in Dateien, weil das Terminal sie nicht an den Launcher zurückgibt.
    struct Terminal {
        const char *program;
        QStringList prefix;
    };
    static const QList<Terminal> terminals = {
        {"x-terminal-emulator", {"-e"}},
        {"gnome-terminal", {"--wait", "--"}},
        {"konsole", {"--nofork", "-e"}},
        {"xfce4-terminal", {"--disable-server", "-x"}},
        {"mate-terminal", {"--disable-factory", "-x"}},
        {"lxterminal", {"-e"}},
        {"xterm", {"-e"}},
    };
    QString terminal;
    QStringList prefix;
    for (const auto &candidate : terminals) {
        terminal = QStandardPaths::findExecutable(candidate.program);
        if (!terminal.isEmpty()) {
            prefix = candidate.prefix;
            break;
        }
    }
    const auto manual = "sudo " + program + " " + arguments.join(' ');
    if (terminal.isEmpty()) {
        done({-1, {}, "Kein Terminal gefunden. Bitte im Terminal ausführen: " + manual});
        return;
    }
    auto dir = std::make_shared<QTemporaryDir>();
    if (!dir->isValid()) {
        done({-1, {}, "Temporäres Verzeichnis konnte nicht angelegt werden."});
        return;
    }
    const auto outFile = dir->filePath("out");
    const auto codeFile = dir->filePath("code");
    const QString wrapper =
        "out=$1; code=$2; shift 2; "
        "sudo \"$@\" >\"$out\"; rc=$?; "
        "printf '%s' \"$rc\" >\"$code.tmp\" && mv \"$code.tmp\" \"$code\"; "
        "if [ \"$rc\" -ne 0 ]; then printf '\\nFehlgeschlagen (Code %s). Enter zum Schliessen ' \"$rc\"; read -r _; fi";
    QStringList terminalArgs = prefix;
    terminalArgs << "/bin/bash" << "-c" << wrapper << "nibu" << outFile << codeFile << program << arguments;

    struct State {
        QElapsedTimer started;
        QElapsedTimer ended;
        bool terminalEnded = false;
        bool forked = false;
        int terminalCode = 0;
        QString terminalError;
    };
    auto state = std::make_shared<State>();
    state->started.start();
    auto *poll = new QTimer(this);
    connect(poll, &QTimer::timeout, this, [poll, dir, state, finish, outFile, codeFile, manual] {
        const auto stop = [&](RunResult result) {
            poll->stop();
            poll->deleteLater();
            finish(std::move(result));
        };
        if (QFileInfo::exists(codeFile)) {
            QFile code(codeFile), out(outFile);
            code.open(QIODevice::ReadOnly);
            out.open(QIODevice::ReadOnly);
            stop({code.readAll().trimmed().toInt(), out.readAll(), {}});
        } else if (state->terminalEnded && state->ended.elapsed() > 2000
                   && !(state->forked && state->terminalCode == 0)) {
            stop({-1, {}, state->terminalError.isEmpty()
                ? "Abgebrochen. Das Terminal wurde geschlossen, bevor die Aktion fertig war."
                : "Terminal konnte nicht gestartet werden: " + state->terminalError
                    + ". Bitte im Terminal ausführen: " + manual});
        } else if (state->started.elapsed() > 300 * 1000) {
            stop({-1, {}, "Zeitlimit überschritten."});
        }
    });
    poll->start(300);
    command(terminal, terminalArgs, 300, [state](RunResult result) {
        state->terminalEnded = true;
        state->terminalCode = result.code;
        state->terminalError = result.error;
        // Ein Terminal, das sofort zurückkehrt, hat sich in einen Hintergrundprozess gelöst.
        state->forked = state->started.elapsed() < 2000;
        state->ended.start();
    }, {});
}

void Backend::control(const QString &action, bool debug, Done done, Log log)
{
    auto lock = std::make_shared<QLockFile>(root.filePath("launcher/backend.lock"));
    lock->setStaleLockTime(0);
    if (!root.mkpath("launcher") || !lock->tryLock()) {
        done({-1, {}, "Backend-Aktion läuft bereits oder launcher/ ist nicht schreibbar."});
        return;
    }
    if (action == "recover" && paused()) {
        done({0, {}, {}});
        return;
    }
    if (action != "stop") {
        const auto errors = preflight();
        if (!errors.isEmpty()) {
            done({-1, {}, errors.join('\n')});
            return;
        }
    }
    if (action == "stop" ? !pause(600) : action == "restart" ? !pause(120) : action == "start" && !pause(0)) {
        done({-1, {}, "Watchdog-Pause konnte nicht gespeichert werden."});
        return;
    }
    auto finish = [lock, done](RunResult result) {
        lock->unlock();
        done(result);
    };
    auto execute = [this, debug, log](const QString &step, Done next) {
        if (QFileInfo::exists(script(step))) {
            run(step, debug ? QStringList{"--debug"} : QStringList{}, next, log);
        } else {
            const auto target = config.value("backend/target").toString();
            if (!target.isEmpty()) {
                command("systemctl", {"--user", step, "--", target}, 90, next, log);
                return;
            }
            const auto helper = QDir(QCoreApplication::applicationDirPath()).filePath("launcher/backend-control.sh");
            QStringList args{helper, step};
            if (debug)
                args << "--debug";
            command("/bin/bash", args, 90, next, log);
        }
    };
    if (action == "restart" || action == "recover") {
        execute("stop", [execute, finish](RunResult result) {
            if (result.code != 0 || !result.error.isEmpty())
                finish(result);
            else
                execute("start", finish);
        });
    } else {
        execute(action, finish);
    }
}

bool Backend::paused() const
{
    const auto value = readJson(root.filePath("launcher/watchdog_pause.json")).value("untilUtc");
    return QDateTime::fromString(value.toString(), Qt::ISODateWithMs) > QDateTime::currentDateTimeUtc();
}

bool Backend::pause(int seconds)
{
    const auto file = root.filePath("launcher/watchdog_pause.json");
    if (!seconds)
        return !QFileInfo::exists(file) || QFile::remove(file);
    const auto until = QDateTime::currentDateTimeUtc().addSecs(seconds).toString(Qt::ISODateWithMs);
    return writeFile(file, QJsonDocument(QJsonObject{{"untilUtc", until}}).toJson());
}

QString Backend::appProgram() const
{
    return root.filePath(config.value("app/program", "Browser/fotobox-qtwebengine-host").toString());
}

bool Backend::openApp(bool kiosk) const
{
    const QUrl url(QString("http://127.0.0.1:%1/").arg(ports().caddy));
    if (QFileInfo(appProgram()).isExecutable()) {
        QStringList args{"--url", url.toString()};
        if (kiosk)
            args << "--kiosk" << "true";
        return QProcess::startDetached(appProgram(), args, QFileInfo(appProgram()).absolutePath());
    }
    return QDesktopServices::openUrl(url);
}

bool Backend::shortcut(bool autostart, QString &path) const
{
    const auto dir = QStandardPaths::writableLocation(
        autostart ? QStandardPaths::ConfigLocation : QStandardPaths::DesktopLocation)
        + (autostart ? "/autostart" : "");
    path = QDir(dir).filePath("nibu-photobooth.desktop");
    const auto executable = launcherEntry();
    if (dir.isEmpty() || executable.contains('\n') || root.absolutePath().contains('\n'))
        return false;
    const auto kiosk = QDir(QCoreApplication::applicationDirPath()).filePath("launcher/kiosk_wait_and_start.sh");
    const auto exec = autostart && QFileInfo::exists(kiosk)
        ? "/bin/bash " + desktopArgument(kiosk) + " --root " + desktopArgument(root.absolutePath())
        : desktopArgument(executable) + " --root " + desktopArgument(root.absolutePath()) + " --open-app";
    return QDir().mkpath(dir) && writeFile(path,
        ("[Desktop Entry]\nType=Application\nName=NiBu Photobooth\nTerminal=false\nExec=" + exec + "\n").toUtf8());
}
