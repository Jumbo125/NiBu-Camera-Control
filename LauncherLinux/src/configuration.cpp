#include "configuration.h"

#include <QCommandLineParser>
#include <QDir>
#include <QFile>
#include <QFileInfo>
#include <QJsonArray>
#include <QJsonDocument>
#include <QJsonObject>
#include <QLockFile>
#include <QRandomGenerator>
#include <QRegularExpression>
#include <QSaveFile>
#include <QSet>
#include <QTextStream>
#include <QUrl>

#include <unistd.h>

namespace {
bool executable(const QString &path)
{
    return ::access(QFile::encodeName(path).constData(), X_OK) == 0;
}

QByteArray readFile(const QString &path)
{
    QFile file(path);
    if (!file.open(QIODevice::ReadOnly))
        throw path + ": " + file.errorString();
    const auto data = file.readAll();
    if (file.error() != QFileDevice::NoError)
        throw path + ": " + file.errorString();
    return data;
}

QJsonObject load(const QString &path)
{
    if (!QFileInfo::exists(path))
        return {};
    auto bytes = readFile(path);
    if (bytes.startsWith("\xef\xbb\xbf"))
        bytes.remove(0, 3);
    QJsonParseError error;
    const auto json = QJsonDocument::fromJson(bytes, &error);
    if (error.error != QJsonParseError::NoError)
        throw path + ": " + error.errorString();
    if (!json.isObject())
        throw path + ": JSON-Objekt erwartet";
    return json.object();
}

void makeParent(const QString &path)
{
    const auto parent = QFileInfo(path).absolutePath();
    if (!QDir().mkpath(parent))
        throw QString("Ordner konnte nicht angelegt werden: ") + parent;
}

void save(const QString &path, const QByteArray &data, bool privateFile = false)
{
    makeParent(path);
    QSaveFile file(path);
    if (!file.open(QIODevice::WriteOnly)
        || (privateFile && !file.setPermissions(QFileDevice::ReadOwner | QFileDevice::WriteOwner))
        || file.write(data) != data.size() || !file.commit()) {
        throw path + ": " + file.errorString();
    }
}

void saveJson(const QString &path, const QJsonObject &object)
{
    save(path, QJsonDocument(object).toJson(), true);
}

int port(const QString &value)
{
    static const QRegularExpression digits(QStringLiteral("\\A[0-9]+\\z"));
    if (!digits.match(value).hasMatch())
        throw QString("Port muss eine ganze Zahl sein");
    bool ok;
    const int number = value.toInt(&ok);
    if (!ok || number < 1 || number > 65535)
        throw QString("Port muss zwischen 1 und 65535 liegen");
    return number;
}

int port(const QJsonValue &value)
{
    if (value.isDouble()) {
        if (value.toDouble() != double(value.toInteger()))
            throw QString("Port muss eine ganze Zahl sein");
        if (value.toDouble() < 1 || value.toDouble() > 65535)
            throw QString("Port muss zwischen 1 und 65535 liegen");
        return value.toInt();
    }
    return port(value.toString());
}

QJsonObject childObject(const QJsonObject &object, const QString &key)
{
    const auto value = object.value(key);
    if (!value.isUndefined() && !value.isObject())
        throw key + ": JSON-Objekt erwartet";
    return value.toObject();
}

bool hasAuthKey(const QJsonObject &python)
{
    const auto key = python.value("AuthKey");
    if (key.isString())
        return !key.toString().trimmed().isEmpty();
    if (key.isBool())
        return key.toBool();
    if (key.isDouble())
        return key.toDouble() != 0;
    return !key.toArray().isEmpty() || !key.toObject().isEmpty();
}

QString newAuthKey()
{
    QByteArray bytes(32, Qt::Uninitialized);
    for (auto &byte : bytes)
        byte = static_cast<char>(QRandomGenerator::system()->generate() & 0xff);
    return QString::fromLatin1(bytes.toBase64(QByteArray::Base64UrlEncoding | QByteArray::OmitTrailingEquals));
}

struct ServicePorts {
    int caddy;
    int bridge;
    int python;
    int watchdog;

    bool distinct() const { return QSet<int>{caddy, bridge, python, watchdog}.size() == 4; }
};

QJsonValue valueOr(const QJsonObject &object, const QString &key, const QJsonValue &fallback)
{
    const auto value = object.value(key);
    return value.isUndefined() ? fallback : value;
}

int caddyPort(const QJsonObject &caddy)
{
    return port(valueOr(caddy, "CADDY_PORT", valueOr(caddy, "caddy_port", valueOr(caddy, "caddyPort", 8050))));
}

struct Documents {
    QJsonObject caddy, api, python;

    ServicePorts ports() const
    {
        const auto bridge = childObject(api, "Bridge");
        return {caddyPort(caddy), port(valueOr(bridge, "Port", valueOr(api, "Bridge.Port", valueOr(api, "Port", 8052)))),
                port(valueOr(python, "Python_ServerPort", valueOr(python, "ServerPort", valueOr(python, "port", 8053)))),
                port(valueOr(python, "WatchdogPort", 8054))};
    }
};

void updateOrigins(QJsonObject &bridge, int previous, int current)
{
    QJsonArray origins;
    const auto append = [&origins](const QString &origin) {
        if (!origins.contains(origin))
            origins.append(origin);
    };
    static const QRegularExpression authority(QStringLiteral("\\Ahttp://[^/?#]*"),
                                               QRegularExpression::CaseInsensitiveOption);
    const auto allowed = bridge.value("AllowedOrigins");
    if (!allowed.isUndefined() && !allowed.isNull() && !allowed.isArray())
        throw QString("AllowedOrigins: JSON-Array erwartet");
    for (const auto &entry : allowed.toArray()) {
        if (!entry.isString())
            throw QString("AllowedOrigins: Zeichenkette erwartet");
        auto origin = entry.toString();
        const QUrl url(origin);
        const auto match = authority.match(origin);
        const auto host = url.host();
        if (match.hasMatch() && (host == "localhost" || host == "127.0.0.1") && url.port() == previous)
            origin.replace(0, match.capturedLength(), QString("http://%1:%2").arg(host).arg(current));
        append(origin);
    }
    append(QString("http://127.0.0.1:%1").arg(current));
    append(QString("http://localhost:%1").arg(current));
    bridge.insert("AllowedOrigins", origins);
}

class Configuration {
public:
    explicit Configuration(const QString &path)
        : root(path), caddyPath(root.filePath("launcher/caddy_port.json")),
          apiBinary(root.filePath(qEnvironmentVariable("NIBU_API_BINARY",
              "booth/tools/camerabridge/APIServer/Photobox.Bridge.ApiServer"))),
          apiPath(QFileInfo(apiBinary).dir().filePath("ApiServer_settings.json")),
          pythonPath(root.filePath("booth/tools/python_portable/server_config.json")),
          healthPath(root.filePath("booth/watchdog/_health.txt"))
    {}

    Documents documents() const { return {load(caddyPath), load(apiPath), load(pythonPath)}; }
    int readCaddyPort() const { return caddyPort(load(caddyPath)); }

    void configure(bool install, ServicePorts requested, QTextStream &out) const
    {
        makeParent(caddyPath);
        QLockFile lock(caddyPath + ".lock");
        if (!lock.tryLock(5000))
            throw QString("Konfiguration wird gerade bearbeitet oder ist nicht schreibbar");

        auto docs = documents();
        const auto previous = docs.ports();
        if (!install)
            requested = {requested.caddy, previous.bridge, previous.python, previous.watchdog};
        if (!requested.distinct())
            throw QString("Die vier Dienste benötigen unterschiedliche Ports");

        docs.caddy.insert("CADDY_PORT", requested.caddy);
        auto bridge = childObject(docs.api, "Bridge");
        updateOrigins(bridge, previous.caddy, requested.caddy);
        if (install) {
            bridge.insert("Port", requested.bridge);
            bridge.insert("BindAddress", "127.0.0.1");
            if (!bridge.contains("PipeName"))
                bridge.insert("PipeName", "Photobox.CameraBridge.CommandPipe");
            prepareInstall(docs, requested, out);
            if (!QFileInfo(healthPath).isFile())
                save(healthPath, readFile(":/watchdog/_health.txt"));
            saveJson(pythonPath, docs.python);
        }
        docs.api.insert("Bridge", bridge);
        if (install || QFileInfo::exists(apiPath))
            saveJson(apiPath, docs.api);
        saveJson(caddyPath, docs.caddy);
        out << "Ports gespeichert: Caddy=" << requested.caddy << ", Bridge=" << requested.bridge
            << ", Python=" << requested.python << ", Rescue=" << requested.watchdog << '\n';
    }

    int check(bool runtimeOnly, QTextStream &out) const
    {
        const auto pythonDir = QFileInfo(pythonPath).dir();
        QStringList files{apiBinary, root.filePath("Caddy/Caddyfile"),
                          pythonDir.filePath("python_server.py"), pythonDir.filePath("watchdog_server.py")};
        if (!runtimeOnly)
            files << caddyPath << apiPath << pythonPath << healthPath;
        QStringList missing;
        for (const auto &path : files) {
            if (!QFileInfo(path).isFile())
                missing << path;
        }
        if (QFileInfo(apiBinary).isFile() && !executable(apiBinary))
            missing << apiBinary + " (Ausführungsrecht fehlt)";
        if (!runtimeOnly && missing.isEmpty()) {
            const auto docs = documents();
            if (!docs.ports().distinct())
                missing << "Die Dienstports müssen unterschiedlich sein";
            if (!hasAuthKey(docs.python))
                missing << "AuthKey fehlt in server_config.json";
        }
        if (!missing.isEmpty()) {
            out << "Fehlt: " << missing.join(", ") << '\n';
            return 1;
        }
        out << (runtimeOnly ? "Photobox-Laufzeitdateien vorhanden" : "Grundkonfiguration vorhanden") << '\n';
        return 0;
    }

private:
    void prepareInstall(Documents &docs, const ServicePorts &ports, QTextStream &out) const
    {
        auto &python = docs.python;
        python.insert("port", ports.bridge);
        python.insert("Python_ServerPort", ports.python);
        python.insert("WatchdogPort", ports.watchdog);
        const auto webroot = python.value("caddyWebroot").toString();
        if (webroot.isEmpty() || webroot.contains('\\') || webroot.contains("__BASE_DIR__") || webroot.contains(':'))
            python.insert("caddyWebroot", root.filePath("booth"));
        if (!hasAuthKey(python))
            python.insert("AuthKey", newAuthKey());

        auto &api = docs.api;
        auto server = api.value("Server").toObject();
        if (server.value("ExePath").toString().endsWith(".exe", Qt::CaseInsensitive)) {
            server.insert("ExePath", apiBinary);
            server.insert("camerabridge_server_headless", true);
            api.insert("Server", server);
        }
        auto logging = api.value("Logging").toObject();
        if (logging.value("LogFile").toString().contains('\\')) {
            logging.insert("LogFile", root.filePath("logs/ApiServer_log.txt"));
            api.insert("Logging", logging);
        }
        auto worker = childObject(api, "Worker");
        const auto oldWorker = worker.value("ExePath").toString();
        const auto linuxWorker = root.filePath("booth/tools/camerabridge/Worker/CameraWorker");
        const bool available = executable(linuxWorker);
        if (oldWorker.endsWith(".exe", Qt::CaseInsensitive) || (oldWorker.isEmpty() && available)) {
            worker.insert("ExePath", available ? linuxWorker : QString());
            worker.insert("Args", available ? "--one-instance" : "");
            worker.insert("AutoStartOnBoot", available);
            worker.insert("AutoStartWhenUnreachable", available);
            if (worker.value("LogFile").toString().contains('\\'))
                worker.remove("LogFile");
            if (!available)
                out << "Linux-Worker fehlt. Der Windows-Worker-Autostart wurde deaktiviert.\n";
        }
        api.insert("Worker", worker);
    }

    const QDir root;
    const QString caddyPath, apiBinary, apiPath, pythonPath, healthPath;
};
}

int configurationCli(const QStringList &arguments)
{
    QTextStream out(stdout);
    QTextStream error(stderr);
    QCommandLineParser parser;
    parser.setApplicationDescription("NiBu Linux-Launcher-Konfiguration");
    parser.addHelpOption();
    parser.addOption({"config", "Konfiguration ohne Oberfläche verwalten"});
    parser.addOption({"root", "Photobox-Installationsordner", "Pfad"});
    parser.addOption({"caddy", "Caddy-Port", "Port"});
    parser.addOption({"bridge", "Bridge-Port (install)", "Port", "8052"});
    parser.addOption({"python", "Python-Port (install)", "Port", "8053"});
    parser.addOption({"watchdog", "Rescue-Port (install)", "Port", "8054"});
    parser.addPositionalArgument("Aktion", "install, edit_ports, read, caddy_port, preflight, check_install");
    try {
        if (!parser.parse(arguments))
            throw parser.errorText();
        if (parser.isSet("help")) {
            out << parser.helpText();
            return 0;
        }
        const auto positional = parser.positionalArguments();
        // Keep firewall diagnostics on stdout as a single JSON object.
        if (positional.size() == 2 && positional.first() == "firewall_error") {
            out << QJsonDocument(QJsonObject{{"statusCode", "firewall_error"}, {"allOk", false},
                                            {"error", positional.last()}}).toJson(QJsonDocument::Compact) << '\n';
            return 2;
        }
        if (positional.size() != 1 || !parser.isSet("root"))
            throw QString("Eine Aktion und --root PFAD sind erforderlich");
        const auto action = positional.first();
        const bool install = action == "install";
        const bool edit = action == "edit_ports";
        if ((!install && (parser.isSet("bridge") || parser.isSet("python") || parser.isSet("watchdog")))
            || parser.isSet("caddy") != (install || edit)) {
            throw QString("Ungültige Portoptionen für ") + action;
        }
        const QFileInfo root(parser.value("root"));
        if (!root.isDir())
            throw QString("Photobox-Installationsordner fehlt: ") + root.absoluteFilePath();
        const Configuration config(root.canonicalFilePath());
        if (install || edit) {
            config.configure(install, {port(parser.value("caddy")), port(parser.value("bridge")),
                                      port(parser.value("python")), port(parser.value("watchdog"))}, out);
        } else if (action == "caddy_port") {
            out << config.readCaddyPort() << '\n';
        } else if (action == "read") {
            const auto ports = config.documents().ports();
            out << ports.caddy << ' ' << ports.bridge << ' ' << ports.python << ' ' << ports.watchdog << '\n';
        } else if (action == "preflight" || action == "check_install") {
            return config.check(action == "preflight", out);
        } else {
            throw QString("Unbekannte Aktion: ") + action;
        }
        return 0;
    } catch (const QString &message) {
        error << "Konfigurationsfehler: " << message << '\n';
        return 2;
    }
}
