#include "backend.h"
#include "configuration.h"

#include <QApplication>
#include <QCheckBox>
#include <QCloseEvent>
#include <QComboBox>
#include <QCommandLineParser>
#include <QCryptographicHash>
#include <QJsonArray>
#include <QJsonDocument>
#include <QSet>
#include <QStandardPaths>
#include <algorithm>
#include <memory>
#include <QDateTime>
#include <QDesktopServices>
#include <QDialogButtonBox>
#include <QFile>
#include <QFileInfo>
#include <QFormLayout>
#include <QHBoxLayout>
#include <QHeaderView>
#include <QLabel>
#include <QLockFile>
#include <QMenu>
#include <QMap>
#include <QMessageBox>
#include <QPlainTextEdit>
#include <QPushButton>
#include <QSpinBox>
#include <QSystemTrayIcon>
#include <QTabWidget>
#include <QTableWidget>
#include <QTextStream>

namespace {
bool succeeded(const RunResult &result)
{
    return result.code == 0 && result.error.isEmpty();
}

void reveal(const QString &path)
{
    if (!QDir().mkpath(path) || !QDesktopServices::openUrl(QUrl::fromLocalFile(path)))
        qWarning() << "Ordner konnte nicht geöffnet werden:" << path;
}

void setupTable(QTableWidget &table)
{
    table.setHorizontalHeaderLabels({"Dienst", "Status", "Details"});
    table.horizontalHeader()->setSectionResizeMode(QHeaderView::ResizeToContents);
    table.horizontalHeader()->setStretchLastSection(true);
    table.verticalHeader()->hide();
    table.setEditTriggers(QAbstractItemView::NoEditTriggers);
}

void row(QTableWidget &table, int i, const QString &name, const QString &state, const QString &detail)
{
    const QStringList values{name, state, detail};
    for (int j = 0; j < values.size(); ++j) {
        auto *item = new QTableWidgetItem(values[j]);
        item->setToolTip(values[j]);
        table.setItem(i, j, item);
    }
}

class Window : public QWidget {
public:
    explicit Window(Backend &controller) : backend(controller)
    {
        setWindowTitle("NiBu Photobooth Launcher");
        resize(900, 640);
        setupTable(health);
        setupTable(setupStatus);
        console.setReadOnly(true);
        console.setMaximumBlockCount(2000);

        auto *main = new QVBoxLayout(this);
        auto *tabs = new QTabWidget;
        main->addWidget(tabs, 3);

        auto *overview = new QWidget;
        auto *overviewLayout = new QHBoxLayout(overview);
        auto *controls = new QVBoxLayout;
        overviewLayout->addLayout(controls);
        overviewLayout->addWidget(&health, 1);
        controls->addWidget(&language);
        controls->addWidget(&debug);
        auto *menu = new QMenu(this);
        label(menu->addAction(""), "tray.open", "Launcher öffnen", [this] {
            showNormal();
            activateWindow();
        });

        const auto controlButton = [&](const QString &action, const QString &fallback,
                                       std::function<void()> callback) {
            button(controls, "btn." + action, fallback, callback);
            label(menu->addAction(""), "btn." + action, fallback, callback);
        };
        controlButton("start", "Starten", [this] { control("start"); });
        controlButton("stop", "Stoppen", [this] { control("stop"); });
        controlButton("restart", "Neu starten", [this] { control("restart"); });
        controlButton("openApp", "Fotobox öffnen", [this] {
            if (QFileInfo::exists(backend.script("open_app")))
                run("open_app");
            else if (!backend.openApp())
                log("Fotobox konnte nicht geöffnet werden.");
        });
        controlButton("openLogs", "Logs öffnen", [this] { reveal(backend.root.filePath("logs")); });
        label(menu->addAction(""), "tray.exit", "Beenden", [this] {
            if (!busy)
                qApp->quit();
        });
        button(controls, "btn.refresh", "Aktualisieren", [this] { refreshHealth(); });
        controls->addStretch();
        tabs->addTab(overview, "Übersicht");

        auto *setup = new QWidget;
        auto *setupLayout = new QVBoxLayout(setup);
        setupLayout->addWidget(&setupStatus, 1);
        auto *actions = new QHBoxLayout;
        setupLayout->addLayout(actions);
        auto *left = new QVBoxLayout;
        auto *right = new QVBoxLayout;
        actions->addLayout(left);
        actions->addLayout(right);
        button(left, "adv.btn.fullInstall", "Alles installieren", [this] { configure(true); });
        button(left, "adv.btn.removeAll", "Alles deinstallieren", [this] {
            if (confirm("Photobox-Komponenten deinstallieren?"))
                run("uninstall");
        });
        button(left, "adv.btn.firewall", "Firewall einrichten", [this] {
            if (confirm("Caddy-Port für eingehende Verbindungen über UFW freigeben?"))
                run("firewall_install");
        });
        scriptButton(left, "adv.btn.firewallUninstall", "Firewall-Regeln entfernen", "firewall_uninstall");
        button(left, "adv.btn.editPort", "Caddy-Port ändern", [this] { configure(false); });
        button(left, "btn.refresh", "Einrichtung prüfen", [this] { refreshSetup(); });
        button(right, "linux.task.install", "Watchdog-Dienst installieren", [this] { run("task_install"); });
        button(right, "linux.task.remove", "Watchdog-Dienst entfernen", [this] {
            if (confirm("Watchdog-Dienst entfernen?"))
                run("task_uninstall");
        });
        scriptButton(right, "adv.btn.watchdogStart", "Watchdog starten", "task_start");
        scriptButton(right, "adv.btn.watchdogStop", "Watchdog stoppen", "task_stop");
        button(right, "adv.btn.shortcut", "Desktop-Verknüpfung erstellen", [this] { shortcut(false); });
        button(right, "linux.autostart", "Autostart-Verknüpfung erstellen", [this] { shortcut(true); });
        button(right, "adv.link.openStartupFolder", "Autostart-Ordner öffnen", [] {
            reveal(QStandardPaths::writableLocation(QStandardPaths::ConfigLocation) + "/autostart");
        });
        tabs->addTab(setup, "");
        translators << [tabs](const QJsonObject &strings) {
            tabs->setTabText(0, strings.value("linux.overview").toString("Übersicht"));
            tabs->setTabText(1, strings.value("btn.advanced").toString("Erweitert"));
        };
        connect(tabs, &QTabWidget::currentChanged, this, [this](int index) {
            if (index == 1)
                refreshSetup();
        });

        auto *consoleLabel = new QLabel;
        translators << [consoleLabel](const QJsonObject &strings) {
            consoleLabel->setText(strings.value("label.console").toString("Konsole"));
        };
        main->addWidget(consoleLabel);
        main->addWidget(&console, 2);

        tray.setIcon(QIcon(":/ico/nibu.ico"));
        tray.setContextMenu(menu);
        tray.setToolTip(windowTitle());
        connect(&tray, &QSystemTrayIcon::activated, this, [this](QSystemTrayIcon::ActivationReason reason) {
            if (reason == QSystemTrayIcon::DoubleClick) {
                showNormal();
                activateWindow();
            }
        });
        if (QSystemTrayIcon::isSystemTrayAvailable())
            tray.show();
        languages();
        connect(&healthTimer, &QTimer::timeout, this, [this] { refreshHealth(); });
        healthTimer.start(qBound(500, backend.config.value("watchdog/status_interval_ms", 5000).toInt(), 60000));
        refreshHealth();
    }

protected:
    void closeEvent(QCloseEvent *event) override
    {
        if (tray.isVisible() && QSystemTrayIcon::isSystemTrayAvailable()) {
            hide();
            event->ignore();
        } else if (busy) {
            log("Eine Aktion läuft noch.");
            event->ignore();
        } else {
            QWidget::closeEvent(event);
        }
    }

private:
    Backend &backend;
    QTableWidget health{4, 3};
    QTableWidget setupStatus{3, 3};
    QPlainTextEdit console;
    QComboBox language;
    QCheckBox debug;
    QSystemTrayIcon tray;
    QTimer healthTimer;
    QList<std::function<void(const QJsonObject &)>> translators;
    bool busy = false;
    bool checkingHealth = false;
    bool checkingSetup = false;

    void languages()
    {
        const QDir ui(backend.root.filePath("launcher/ui"));
        const QDir bundled(QDir(QCoreApplication::applicationDirPath()).filePath("launcher/ui"));
        QMap<QString, QJsonObject> translations{{"de", {}}};
        for (const auto &directory : {bundled, ui}) {
            for (const auto &file : directory.entryList({"strings.*.json"}, QDir::Files)) {
                const auto strings = readJson(directory.filePath(file));
                if (!strings.isEmpty())
                    translations.insert(file.mid(8, file.size() - 13), strings);
            }
        }
        language.addItem("Deutsch", "de");
        for (auto it = translations.cbegin(); it != translations.cend(); ++it) {
            const auto code = it.key();
            const auto name = it.value().value("meta").toObject().value("name").toString(code);
            if (code == "de") {
                if (!it.value().isEmpty())
                    language.setItemText(0, name);
            } else {
                language.addItem(name, code);
            }
        }
        QFile persisted(ui.filePath("lang.txt"));
        if (persisted.open(QIODevice::ReadOnly)) {
            const auto match = language.findData(QString::fromUtf8(persisted.readAll()).trimmed());
            if (match >= 0)
                language.setCurrentIndex(match);
        }
        const auto apply = [this, translations] {
            const auto strings = translations.value(language.currentData().toString());
            setWindowTitle(strings.value("window.main.title").toString("NiBu Photobooth Launcher"));
            debug.setText(strings.value("chk.debugMode").toString("Debug-Modus"));
            tray.setToolTip(windowTitle());
            for (const auto &translate : translators)
                translate(strings);
        };
        apply();
        language.setVisible(language.count() > 1);
        connect(&language, &QComboBox::currentIndexChanged, this, [this, ui, apply] {
            apply();
            if (!QDir().mkpath(ui.absolutePath())
                || !writeFile(ui.filePath("lang.txt"), language.currentData().toString().toUtf8()))
                log("Spracheinstellung konnte nicht gespeichert werden.");
        });
    }

    void label(QAction *action, const QString &key, const QString &fallback, std::function<void()> callback)
    {
        translators << [action, key, fallback](const QJsonObject &strings) {
            action->setText(strings.value(key).toString(fallback));
        };
        connect(action, &QAction::triggered, this, std::move(callback));
    }

    void button(QVBoxLayout *layout, const QString &key, const QString &fallback, std::function<void()> callback)
    {
        auto *button = new QPushButton;
        layout->addWidget(button);
        translators << [button, key, fallback](const QJsonObject &strings) {
            button->setText(strings.value(key).toString(fallback));
        };
        connect(button, &QPushButton::clicked, this, std::move(callback));
    }

    void scriptButton(QVBoxLayout *layout, const QString &key, const QString &title, const QString &script)
    {
        button(layout, key, title, [this, script] { run(script); });
    }

    void shortcut(bool autostart)
    {
        QString path;
        if (backend.shortcut(autostart, path))
            log("Verknüpfung erstellt: " + path);
        else
            log("Verknüpfung konnte nicht erstellt werden: " + path);
    }

    bool confirm(const QString &question)
    {
        return !busy && QMessageBox::question(this, windowTitle(), question,
            QMessageBox::Yes | QMessageBox::No, QMessageBox::No) == QMessageBox::Yes;
    }

    void log(const QString &message)
    {
        console.appendPlainText(QTime::currentTime().toString("[HH:mm:ss] ") + message);
    }

    Backend::Done begin(const QString &action)
    {
        busy = true;
        log(action);
        return [this, action](const RunResult &result) {
            busy = false;
            log(action + (succeeded(result) ? " · OK" : QString(" · Fehler (%1) %2").arg(result.code).arg(result.error)));
            refreshHealth();
            if (setupStatus.isVisible())
                refreshSetup();
        };
    }

    void control(const QString &action)
    {
        if (!busy)
            backend.control(action, debug.isChecked(), begin(action), [this](const QString &line) { log(line); });
    }

    void run(const QString &name, const QStringList &args = {})
    {
        if (!busy)
            backend.run(name, args, begin(name), [this](const QString &line) { log(line); });
    }

    void configure(bool install)
    {
        if (busy || (install && !confirm("Die Installation kann vorhandene Photobox-Einstellungen überschreiben. Fortfahren?")))
            return;
        const auto ports = backend.ports();
        QDialog dialog(this);
        dialog.setWindowTitle(install ? "Installationsports" : "Caddy-Port ändern");
        auto *form = new QFormLayout(&dialog);
        const QStringList names{"Caddy", "Bridge API", "Python", "Watchdog"};
        const QStringList options{"--caddy", "--bridge", "--python", "--watchdog"};
        const std::array<int, 4> defaults{ports.caddy, ports.bridge, ports.python, ports.watchdog};
        QList<QSpinBox *> boxes;
        for (int i = 0; i < (install ? 4 : 1); ++i) {
            auto *box = new QSpinBox;
            box->setRange(1, 65535);
            box->setValue(defaults[i]);
            form->addRow(names[i], box);
            boxes << box;
        }
        auto *buttons = new QDialogButtonBox(QDialogButtonBox::Ok | QDialogButtonBox::Cancel);
        form->addRow(buttons);
        connect(buttons, &QDialogButtonBox::accepted, &dialog, &QDialog::accept);
        connect(buttons, &QDialogButtonBox::rejected, &dialog, &QDialog::reject);
        while (dialog.exec() == QDialog::Accepted) {
            QList<int> chosen{ports.caddy, ports.bridge, ports.python, ports.watchdog};
            QStringList args;
            for (int i = 0; i < boxes.size(); ++i) {
                chosen[i] = boxes[i]->value();
                args << options[i] << QString::number(chosen[i]);
            }
            if (QSet<int>(chosen.begin(), chosen.end()).size() == chosen.size()) {
                run(install ? "install" : "edit_ports", args);
                return;
            }
            QMessageBox::warning(&dialog, dialog.windowTitle(), "Jeder Dienst benötigt einen eigenen Port.");
        }
    }

    void refreshHealth()
    {
        if (checkingHealth)
            return;
        checkingHealth = true;
        backend.status([this](const auto &results) {
            checkingHealth = false;
            int index = 0;
            for (const auto &state : results) {
                row(health, index++, QString("%1 (%2)").arg(state.name).arg(state.port),
                    state.healthy ? "Erreichbar" : state.running ? "Prozess läuft" : "Offline", state.detail);
            }
        });
    }

    void refreshSetup()
    {
        if (checkingSetup || busy)
            return;
        checkingSetup = true;
        const auto pending = std::make_shared<int>(3);
        const QStringList scripts{"check_install", "check_firewall", "check_task"};
        const QStringList names{"Installation", "Firewall", "Watchdog"};
        for (int i = 0; i < scripts.size(); ++i) {
            backend.run(scripts[i], {}, [this, i, name = names[i], pending](const RunResult &result) {
                const auto data = QJsonDocument::fromJson(result.output).object();
                const auto code = data.value("statusCode").toString();
                QString state = "Fehler";
                QString detail = result.error;
                if (detail.isEmpty()) {
                    detail = data.value("error").toString();
                    if (code == "firewall_rules_missing" && (result.code == 0 || result.code == 1)) {
                        state = "Teilweise";
                        QStringList rules;
                        for (const auto &value : data.value("missingRules").toArray()) {
                            const auto rule = value.toObject();
                            rules << QString("%1 (%2)").arg(rule.value("name").toString(),
                                rule.value("port").toVariant().toString());
                        }
                        detail = "Fehlende Regeln" + (rules.isEmpty() ? QString() : " · " + rules.join(", "));
                    } else if (detail.isEmpty() && (i == 0 || code == "task_installed"
                               || code == "task_not_installed" || code == "firewall_ok")) {
                        if (result.code == 0 && code != "task_not_installed")
                            state = "Eingerichtet";
                        else if (result.code == 1 || (result.code == 0 && code == "task_not_installed"))
                            state = "Fehlt";
                        detail = i == 0 ? QString::fromUtf8(result.output).trimmed()
                                       : data.value("taskName").toString();
                        const auto activeState = data.value("activeState").toString();
                        if (!activeState.isEmpty())
                            detail += " · " + activeState;
                    }
                }
                if (detail.startsWith("Skript fehlt"))
                    state = "Skript fehlt";
                if (state == "Fehler" && detail.isEmpty())
                    detail = code.isEmpty() ? QString("Ungültige Statusantwort (Exit %1)").arg(result.code) : code;
                row(setupStatus, i, name, state, detail);
                if (--*pending == 0)
                    checkingSetup = false;
            });
        }
    }
};

int watchdog(QCoreApplication &app, Backend &backend)
{
    if (!backend.root.mkpath("launcher") || !backend.root.mkpath("logs"))
        return 1;
    QLockFile lock(backend.root.filePath("launcher/watchdog.lock"));
    lock.setStaleLockTime(0);
    if (!lock.tryLock())
        return 1;
    const auto log = [&backend](const QString &message) {
        QFile file(backend.root.filePath("logs/launcher_watchdog.log"));
        if (file.open(QIODevice::Append | QIODevice::Text))
            QTextStream(&file) << QDateTime::currentDateTime().toString(Qt::ISODate) << " " << message << Qt::endl;
        else
            qWarning().noquote() << message;
    };
    QTimer timer;
    timer.setSingleShot(true);
    timer.setInterval(5000);
    const auto stamp = backend.root.filePath("logs/.last_restart");
    QObject::connect(&timer, &QTimer::timeout, &app, [&] {
        if (backend.paused()) {
            timer.start();
            return;
        }
        backend.status([&](const auto &states) {
            const auto failed = std::find_if(states.begin(), states.end(), [](const auto &state) { return !state.healthy; });
            const auto last = QFileInfo(stamp).lastModified();
            if (failed == states.end() || backend.paused()
                || (last.isValid() && last.secsTo(QDateTime::currentDateTime()) < 20)) {
                timer.start();
                return;
            }
            if (!writeFile(stamp, QByteArray::number(QDateTime::currentSecsSinceEpoch()))) {
                log("Neustart konnte nicht vorgemerkt werden.");
                timer.start();
                return;
            }
            log(failed->name + " · " + failed->detail + " · Backend-Neustart");
            backend.control("recover", false, [&](const RunResult &result) {
                log(succeeded(result) ? "Neustart abgeschlossen"
                    : QString("Neustart fehlgeschlagen (%1) %2").arg(result.code).arg(result.error));
                timer.start();
            }, log);
        });
    });
    log("Watchdog gestartet");
    timer.start();
    return app.exec();
}
}

int main(int argc, char **argv)
{
    QByteArrayList raw;
    for (int i = 1; i < argc; ++i)
        raw << argv[i];
    const bool headless = raw.contains("--watchdog");
    const bool configure = raw.value(0) == "--config";
    std::unique_ptr<QCoreApplication> app;
    if (configure || headless || raw.contains("--help") || raw.contains("-h"))
        app = std::make_unique<QCoreApplication>(argc, argv);
    else
        app = std::make_unique<QApplication>(argc, argv);

    const auto bundledPlugins = qEnvironmentVariable("NIBU_QT_PLUGIN_DIR");
    if (!bundledPlugins.isEmpty()) {
        QCoreApplication::setLibraryPaths({bundledPlugins});
        qputenv("LD_LIBRARY_PATH", qgetenv("NIBU_ORIGINAL_LD_LIBRARY_PATH"));
        qputenv("QT_PLUGIN_PATH", qgetenv("NIBU_ORIGINAL_QT_PLUGIN_PATH"));
        qunsetenv("NIBU_ORIGINAL_LD_LIBRARY_PATH");
        qunsetenv("NIBU_ORIGINAL_QT_PLUGIN_PATH");
        qunsetenv("NIBU_QT_PLUGIN_DIR");
    }

    QCoreApplication::setApplicationName("nibu-launcher");
    if (configure)
        return configurationCli(app->arguments());

    QCommandLineParser parser;
    parser.setApplicationDescription("NiBu Photobooth Launcher für Linux");
    parser.addHelpOption();
    parser.addOption({"root", "Photobox-Installationsordner", "Pfad", QCoreApplication::applicationDirPath()});
    parser.addOption({"watchdog", "Backend ohne Oberfläche überwachen"});
    parser.addOption({"open-app", "Fotobox direkt öffnen"});
    parser.addOption({"kiosk", "Fotobox-Browser im Kioskmodus öffnen"});
    parser.process(*app);
    const QFileInfo installation(parser.value("root"));
    if (!installation.isDir()) {
        qCritical().noquote() << "Photobox-Installationsordner fehlt:" << installation.absoluteFilePath();
        return 1;
    }
    Backend backend(installation.canonicalFilePath());
    if (headless)
        return watchdog(*app, backend);
    if (parser.isSet("open-app"))
        return backend.openApp(parser.isSet("kiosk")) ? 0 : 1;

    const auto runtime = QStandardPaths::writableLocation(QStandardPaths::RuntimeLocation);
    const auto hash = QCryptographicHash::hash(backend.root.absolutePath().toUtf8(), QCryptographicHash::Sha256).toHex();
    QLockFile lock(QDir(runtime).filePath("nibu-launcher-" + QString::fromLatin1(hash) + ".lock"));
    lock.setStaleLockTime(0);
    if (runtime.isEmpty() || !lock.tryLock()) {
        qWarning() << "Launcher läuft bereits oder der Laufzeitordner ist nicht verfügbar.";
        return 1;
    }
    QApplication::setWindowIcon(QIcon(":/ico/nibu.ico"));
    Window window(backend);
    window.show();
    return app->exec();
}
