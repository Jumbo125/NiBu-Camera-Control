#pragma once

#include <QDir>
#include <QJsonObject>
#include <QNetworkAccessManager>
#include <QProcess>
#include <QSettings>
#include <QTimer>
#include <array>
#include <functional>

struct Ports {
    int caddy = 8050;
    int bridge = 8052;
    int python = 8053;
    int watchdog = 8054;
};

struct Health {
    QString name;
    int port;
    bool running;
    bool healthy;
    QString detail;
};

struct RunResult {
    int code;
    QByteArray output;
    QString error;
};

QJsonObject readJson(const QString &path);
bool writeFile(const QString &path, const QByteArray &data);

class Backend : public QObject {
public:
    using Done = std::function<void(RunResult)>;
    using Log = std::function<void(const QString &)>;

    explicit Backend(const QString &root);
    const QDir root;
    QSettings config;

    QString script(const QString &name) const;
    Ports ports() const;
    QStringList preflight() const;
    void status(std::function<void(std::array<Health, 4>)> done);
    void run(const QString &name, const QStringList &args, Done done, Log log = {});
    void control(const QString &action, bool debug, Done done, Log log);
    bool paused() const;
    bool pause(int seconds);
    QString appProgram() const;
    bool openApp(bool kiosk = false) const;
    bool shortcut(bool autostart, QString &path) const;

private:
    QNetworkAccessManager network;

    void command(const QString &program, const QStringList &args, int seconds,
                 Done done, Log log);
};
