// Bedienoberfläche des Linux-CameraWorker (Pendant zu Worker/Photobox.CameraBridge/UI/MainForm.cs).
// Spricht ausschließlich den vorhandenen IPC-Vertrag (siehe ../spec.md).
#include <QtNetwork>
#include <QtWidgets>
#include <cstdio>
#include <functional>
#include <unistd.h>

// Der Worker beantwortet Anfragen je Verbindung nacheinander, daher ist pro Kanal nur eine unterwegs.
class Channel : public QObject {
public:
    using Reply = std::function<void(bool ok, const QJsonDocument &payload, const QString &error)>;

    Channel(const QString &path, QObject *parent) : QObject(parent), path_(path)
    {
        connect(&socket_, &QLocalSocket::readyRead, this, [this] { read(); });
        connect(&socket_, &QLocalSocket::connected, this, [this] { writeNext(); });
        connect(&socket_, &QLocalSocket::disconnected, this, [this] { fail(); });
        connect(&socket_, &QLocalSocket::errorOccurred, this, [this] { fail(); });
    }

    // Sonst meldet der Socket beim Abbau "getrennt", wenn Puffer und Queue schon zerstört sind.
    ~Channel() override { socket_.disconnect(this); }

    bool idle() const { return queue_.isEmpty(); }

    void send(const QString &cmd, const QJsonObject &payload, Reply reply)
    {
        QJsonObject request{{"id", QString::number(++lastId_)}, {"cmd", cmd}};
        if (!payload.isEmpty())
            request.insert("payload", QString::fromUtf8(QJsonDocument(payload).toJson(QJsonDocument::Compact)));
        queue_.enqueue({QJsonDocument(request).toJson(QJsonDocument::Compact), std::move(reply)});
        if (queue_.size() > 1) return;
        if (socket_.state() == QLocalSocket::ConnectedState) writeNext();
        else socket_.connectToServer(path_);
    }

private:
    struct Pending { QByteArray request; Reply reply; };

    void writeNext()
    {
        if (queue_.isEmpty()) return;
        const QByteArray &data = queue_.head().request;
        char length[4];
        qToLittleEndian<qint32>(data.size(), length);
        socket_.write(length, 4);
        socket_.write(data);
    }

    void read()
    {
        buffer_ += socket_.readAll();
        while (buffer_.size() >= 4) {
            const qint32 length = qFromLittleEndian<qint32>(buffer_.constData());
            if (buffer_.size() - 4 < length) return;
            const auto response = QJsonDocument::fromJson(buffer_.mid(4, length)).object();
            buffer_.remove(0, 4 + length);
            if (queue_.isEmpty()) continue;

            const Pending pending = queue_.dequeue();
            writeNext();
            if (pending.reply)
                pending.reply(response["ok"].toBool(),
                              QJsonDocument::fromJson(response["payload"].toString().toUtf8()),
                              response["errorMessage"].toString(response["errorCode"].toString()));
        }
    }

    void fail()
    {
        buffer_.clear();
        const auto pending = queue_;
        queue_.clear();
        socket_.abort();
        for (const Pending &p : pending)
            if (p.reply) p.reply(false, {}, "Worker nicht erreichbar");
    }

    QString path_;
    QLocalSocket socket_;
    QByteArray buffer_;
    QQueue<Pending> queue_;
    int lastId_ = 0;
};

class MainWindow : public QWidget {
public:
    explicit MainWindow(const QString &pipe)
        : commands_(pipe, this), polling_(pipe, this), frames_(pipe, this)
    {
        setWindowTitle("Photobox CameraBridge (Worker)");
        resize(1100, 700);
        build();

        connect(&pollTimer_, &QTimer::timeout, this, [this] { poll(); });
        pollTimer_.start(1000);
        connect(&frameTimer_, &QTimer::timeout, this, [this] { nextFrame(); });
        frameTimer_.start(30);
        poll();
    }

    void appendLog(const QString &line) { log_->appendPlainText(line); }

private:
    const QString connecting = "Verbinde mit Worker …";

    void build()
    {
        auto *layout = new QHBoxLayout(this);
        auto *left = new QVBoxLayout;
        layout->addLayout(left);

        cameras_ = new QListWidget;
        cameras_->setFixedHeight(140);
        left->addWidget(cameras_);
        connect(cameras_, &QListWidget::itemDoubleClicked, this, [this] { selectCamera(); });

        auto button = [this](QBoxLayout *target, const QString &text, std::function<void()> action) {
            auto *b = new QPushButton(text);
            connect(b, &QPushButton::clicked, this, std::move(action));
            target->addWidget(b);
        };

        button(left, "Refresh Cameras", [this] {
            command("camera.refresh", {{"timeoutMs", 8000}}, "Kameras gesucht", [this](const QJsonDocument &) { poll(); });
        });
        button(left, "Select Camera", [this] { selectCamera(); });
        button(left, "Start LiveView", [this] { command("liveview.start", {}, "LiveView gestartet"); });
        button(left, "Stop LiveView", [this] { command("liveview.stop", {}, "LiveView gestoppt"); });

        auto *fpsRow = new QHBoxLayout;
        fps_ = new QSpinBox;
        fps_->setRange(1, 60);
        fpsRow->addWidget(new QLabel("LiveView FPS:"));
        fpsRow->addWidget(fps_);
        button(fpsRow, "Apply", [this] { command("liveview.fps.set", {{"fps", fps_->value()}}, "FPS gesetzt"); });
        left->addLayout(fpsRow);

        auto *group = new QGroupBox("Settings");
        auto *form = new QFormLayout(group);
        const QStringList names{"ISO", "Shutter", "WhiteBal", "Aperture", "Exposure"};
        for (int i = 0; i < names.size(); ++i) {
            combos_[i] = new QComboBox;
            form->addRow(names[i], combos_[i]);
        }
        // settings.set übernimmt laut Vertrag nur ISO, Shutter und Weißabgleich.
        combos_[3]->setEnabled(false);
        combos_[4]->setEnabled(false);
        auto *settingsRow = new QHBoxLayout;
        button(settingsRow, "Get", [this] { loadSettings(); });
        button(settingsRow, "Set", [this] {
            QJsonObject patch;
            const char *keys[] = {"iso", "shutter", "whiteBalance"};
            for (int i = 0; i < 3; ++i)
                if (!combos_[i]->currentText().isEmpty()) patch.insert(keys[i], combos_[i]->currentText());
            command("settings.set", patch, "Settings gesetzt");
        });
        form->addRow(settingsRow);
        left->addWidget(group);

        button(left, "Capture Photo", [this] { capture(); });
        left->addStretch();
        status_ = new QLabel(connecting);
        status_->setWordWrap(true);
        status_->setFixedWidth(320);
        left->addWidget(status_);

        auto *right = new QSplitter(Qt::Vertical);
        preview_ = new QLabel("Keine Vorschau");
        preview_->setAlignment(Qt::AlignCenter);
        preview_->setMinimumSize(480, 320);
        preview_->setSizePolicy(QSizePolicy::Ignored, QSizePolicy::Ignored);
        right->addWidget(preview_);
        log_ = new QPlainTextEdit;
        log_->setReadOnly(true);
        log_->setMaximumBlockCount(2000);
        log_->setFont(QFontDatabase::systemFont(QFontDatabase::FixedFont));
        right->addWidget(log_);
        right->setStretchFactor(0, 3);
        right->setStretchFactor(1, 1);
        layout->addWidget(right, 1);
    }

    void command(const QString &cmd, const QJsonObject &payload, const QString &done,
                 std::function<void(const QJsonDocument &)> then = {})
    {
        status_->setText(cmd + " …");
        commands_.send(cmd, payload, [this, cmd, done, then](bool ok, const QJsonDocument &result, const QString &error) {
            // Manche Befehle melden Misserfolg nur über {"ok": false} im Payload.
            const bool success = ok && result.object()["ok"].toBool(true);
            status_->setText(success ? done : cmd + " fehlgeschlagen: " + error);
            appendLog("[UI] " + status_->text());
            if (success && then) then(result);
        });
    }

    void selectCamera()
    {
        const int row = cameras_->currentRow();
        if (row < 0) { status_->setText("Zuerst eine Kamera in der Liste anklicken."); return; }
        command("camera.select", {{"id", cameras_->item(row)->data(Qt::UserRole).toInt()}},
                "Kamera ausgewählt", [this](const QJsonDocument &) { loadSettings(); });
    }

    void loadSettings()
    {
        command("settings.get", {}, "Settings geladen", [this](const QJsonDocument &doc) {
            const auto s = doc.object();
            const char *keys[] = {"iso", "shutter", "whiteBalance", "aperture", "exposure"};
            for (int i = 0; i < 5; ++i) {
                const auto value = s[keys[i]];
                const QString current = value.isDouble() ? QString::number(value.toDouble()) : value.toString();
                combos_[i]->clear();
                for (const auto &option : s[QString(keys[i]) + "Options"].toArray())
                    combos_[i]->addItem(option.toString());
                if (!current.isEmpty() && combos_[i]->findText(current) < 0) combos_[i]->insertItem(0, current);
                combos_[i]->setCurrentIndex(combos_[i]->findText(current));
            }
        });
    }

    void capture()
    {
        const QString name = "capture_" + QDateTime::currentDateTime().toString("yyyyMMdd_HHmmss") + ".jpg";
        command("capture", {{"mode", "file"}, {"fileName", name}, {"overwrite", false}, {"resetAfterShoot", true}},
                "Foto aufgenommen", [this](const QJsonDocument &doc) {
            const QString file = doc.object()["file"].toString();
            appendLog("[UI] " + file);
            // Das Foto kurz stehen lassen, bevor das LiveView es wieder überschreibt.
            holdPreview_.setRemainingTime(3000);
            showImage(QImage(file));
        });
    }

    void poll()
    {
        if (!polling_.idle()) return;
        polling_.send("status.get", {}, [this](bool ok, const QJsonDocument &doc, const QString &error) {
            if (!ok) { setWindowTitle("CameraBridge – " + error); cameras_->clear(); return; }
            if (status_->text() == connecting) status_->setText("Verbunden.");
            const auto s = doc.object();
            live_ = s["liveViewRunning"].toBool();
            const QString selected = s["selected"].toString();
            setWindowTitle("Photobox CameraBridge – " + (selected.isEmpty() ? "keine Kamera gewählt" : selected)
                           + (live_ ? " – LiveView" : ""));
        });
        polling_.send("cameras.list", {}, [this](bool ok, const QJsonDocument &doc, const QString &) {
            if (!ok) return;
            QStringList entries;
            QList<int> ids;
            for (const auto &entry : doc.array()) {
                const auto c = entry.toObject();
                ids << c["id"].toInt();
                entries << QString("[%1] %2 (%3)").arg(ids.last()).arg(c["displayName"].toString(), c["port"].toString());
            }
            if (entries == entries_) return;
            entries_ = entries;
            cameras_->clear();
            for (int i = 0; i < entries.size(); ++i) {
                auto *item = new QListWidgetItem(entries[i], cameras_);
                item->setData(Qt::UserRole, ids[i]);
            }
            if (!entries.isEmpty()) cameras_->setCurrentRow(0);
        });
        polling_.send("liveview.fps.get", {}, [this](bool ok, const QJsonDocument &doc, const QString &) {
            // Nur einmal übernehmen, sonst würde die laufende Eingabe überschrieben.
            if (ok && !fpsLoaded_) { fps_->setValue(doc.object()["fps"].toInt()); fpsLoaded_ = true; }
        });
    }

    void nextFrame()
    {
        if (!live_ || !frames_.idle()) return;
        frames_.send("frame.wait_next", {{"lastSeq", lastSeq_}, {"timeoutMs", 500}},
                     [this](bool ok, const QJsonDocument &doc, const QString &) {
            if (!ok) return;
            const auto o = doc.object();
            lastSeq_ = o["seq"].toInteger();
            const QByteArray jpeg = QByteArray::fromBase64(o["jpegBase64"].toString().toLatin1());
            if (!jpeg.isEmpty() && holdPreview_.hasExpired()) showImage(QImage::fromData(jpeg));
        });
    }

    void showImage(const QImage &image)
    {
        if (!image.isNull())
            preview_->setPixmap(QPixmap::fromImage(image.scaled(preview_->size(), Qt::KeepAspectRatio)));
    }

    Channel commands_, polling_, frames_;
    QTimer pollTimer_, frameTimer_;
    QDeadlineTimer holdPreview_;
    QListWidget *cameras_ = nullptr;
    QComboBox *combos_[5] = {};
    QSpinBox *fps_ = nullptr;
    QLabel *status_ = nullptr, *preview_ = nullptr;
    QPlainTextEdit *log_ = nullptr;
    QStringList entries_;
    qint64 lastSeq_ = 0;
    bool live_ = false, fpsLoaded_ = false;
};

int main(int argc, char **argv)
{
    QApplication app(argc, argv);
    QCommandLineParser parser;
    parser.addHelpOption();
    const QCommandLineOption pipe("pipe", "Socket-Pfad der Worker-Pipe.", "path",
                                  "/tmp/CoreFxPipe_Photobox.CameraBridge.CommandPipe");
    const QCommandLineOption logStdin("log-stdin", "Worker-Log von der Standardeingabe lesen.");
    parser.addOptions({pipe, logStdin});
    parser.process(app);

    MainWindow window(parser.value(pipe));

    QByteArray pending;
    if (parser.isSet(logStdin)) {
        auto *notifier = new QSocketNotifier(STDIN_FILENO, QSocketNotifier::Read, &window);
        QObject::connect(notifier, &QSocketNotifier::activated, &window, [&, notifier] {
            char chunk[4096];
            const auto count = ::read(STDIN_FILENO, chunk, sizeof chunk);
            if (count <= 0) { notifier->setEnabled(false); return; }
            pending.append(chunk, count);
            for (int end; (end = pending.indexOf('\n')) >= 0; pending.remove(0, end + 1))
                window.appendLog(QString::fromUtf8(pending.left(end)));
        });
    }

    window.show();
    return app.exec();
}
