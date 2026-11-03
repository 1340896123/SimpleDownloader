#include "BackendClient.h"
#include "Dialogs.h"
#include "MainWindow.h"
#include "Theme.h"
#include <QApplication>
#include <QDir>
#include <QFile>
#include <QFontDatabase>
#include <QJsonDocument>
#include <QHeaderView>
#include <QLabel>
#include <QLineEdit>
#include <QPlainTextEdit>
#include <QPainter>
#include <QPushButton>
#include <QScreen>
#include <QSignalSpy>
#include <QSpinBox>
#include <QTableView>
#include <QTemporaryDir>
#include <QTest>
#include <QUuid>

class UiChecks : public QObject
{
    Q_OBJECT
private slots:
    void desktop1080p();
    void missingBackend();
};

void UiChecks::desktop1080p()
{
    QCOMPARE(QGuiApplication::primaryScreen()->size(), QSize(1920, 1080));
    QTemporaryDir temporary; QVERIFY(temporary.isValid());
    const auto backend = qEnvironmentVariable("SD_TEST_BACKEND"); QVERIFY2(QFile::exists(backend), "Set SD_TEST_BACKEND to the built backend executable");
    const QString output = qEnvironmentVariable("SD_TEST_SCREENSHOTS", QDir::currentPath() + "/obj/ui-review-1080p"); QDir().mkpath(output);
    // Seed the existing persisted schema; production code loads it through the same RPC path.
    QJsonArray items;
    const QStringList names { QString::fromUtf8("设计素材合集.zip"), "Qt-6.8.3-windows-x64.exe", "documentation.pdf", "archive-backup.7z" };
    const QList<int> statuses { 3, 4, 5, 3 };
    for (int i = 0; i < names.size(); ++i) {
        QJsonObject request { {"Source", "https://example.invalid/" + names[i]}, {"Directory", temporary.path()}, {"CancelEvent", ""},
            {"FileName", names[i]}, {"ProxyUrl", ""}, {"ProxyToken", ""}, {"EngineId", ""} };
        QJsonObject progress { {"Stage", "保存的任务"}, {"Downloaded", (i == 1 ? 100 : 42) * 1024 * 1024}, {"Total", 100 * 1024 * 1024}, {"Speed", 0}, {"P2PBytes", 0}, {"OtherBytes", (i == 1 ? 100 : 42) * 1024 * 1024} };
        items.append(QJsonObject { {"Id", QUuid::createUuid().toString(QUuid::WithoutBraces)}, {"Name", names[i]}, {"Request", request},
            {"Status", statuses[i]}, {"Progress", progress}, {"Error", i == 2 ? "源站暂时不可用，请重试。" : ""}, {"TargetKey", temporary.path() + "/" + names[i]}, {"AddedAt", "2026-11-04T10:00:00"} });
    }
    QFile history(temporary.filePath("downloads.json")); QVERIFY(history.open(QIODevice::WriteOnly));
    history.write(QJsonDocument(QJsonObject{{"MaxParallel", 3}, {"Items", items}}).toJson()); history.close();
    BackendClient client;
    MainWindow window(client); window.setWindowFlags(Qt::Window | Qt::FramelessWindowHint); window.resize(1920, 1080); window.show();
    client.start(backend, temporary.path());
    auto *table = window.findChild<QTableView *>("downloadTable"); QVERIFY(table);
    QTRY_COMPARE_WITH_TIMEOUT(table->model()->rowCount(), 4, 15000);
    QCOMPARE(window.size(), QSize(1920, 1080));
    QVERIFY(table->viewport()->width() >= 1400);
    QVERIFY(table->horizontalHeader()->length() <= table->viewport()->width());
    auto *search = window.findChild<QLineEdit *>("search"); QVERIFY(search);
    search->setText(QString::fromUtf8("设计")); QTRY_COMPARE(table->model()->rowCount(), 1);
    search->clear(); QTRY_COMPARE(table->model()->rowCount(), 4);
    QTest::mouseClick(window.findChild<QPushButton *>("category3"), Qt::LeftButton); QTRY_COMPARE(table->model()->rowCount(), 1);
    QTest::mouseClick(window.findChild<QPushButton *>("category4"), Qt::LeftButton); QTRY_COMPARE(table->model()->rowCount(), 1);
    table->selectRow(0); QTRY_COMPARE(window.findChild<QPushButton *>("resumeTask")->text(), QString::fromUtf8("重试下载"));
    QVERIFY(!window.findChild<QPushButton *>("pauseTask")->isEnabled());
    QTest::mouseClick(window.findChild<QPushButton *>("category0"), Qt::LeftButton); QTRY_COMPARE(table->model()->rowCount(), 4);
    table->selectRow(0);
    QTest::qWait(150); QVERIFY(window.grab().save(output + "/downloads-1080p.png"));
    // Exercise the real dialog, validation and BT filename behavior on a 1080p desktop.
    QTest::mouseClick(window.findChild<QPushButton *>("newDownload"), Qt::LeftButton);
    QTRY_VERIFY(window.findChild<NewDownloadDialog *>("newDownloadDialog"));
    auto *dialog = window.findChild<NewDownloadDialog *>("newDownloadDialog");
    QTest::mouseClick(dialog->findChild<QPushButton *>("submitDownload"), Qt::LeftButton);
    QVERIFY(!dialog->findChild<QLabel *>("addError")->text().isEmpty());
    auto *source = dialog->findChild<QPlainTextEdit *>("source"); source->setPlainText("magnet:?xt=urn:btih:" + QString(40, '1'));
    QVERIFY(!dialog->findChild<QLineEdit *>("fileName")->isEnabled());
    source->setPlainText("https://example.invalid/file.zip"); QVERIFY(dialog->findChild<QLineEdit *>("fileName")->isEnabled());
    source->setPlainText("not-a-download");
    QTest::mouseClick(dialog->findChild<QPushButton *>("submitDownload"), Qt::LeftButton);
    QTRY_VERIFY_WITH_TIMEOUT(dialog->findChild<QLabel *>("addError")->text().contains(QString::fromUtf8("第 1 行")), 5000);
    QVERIFY(dialog->frameGeometry().width() <= 1920); QVERIFY(dialog->frameGeometry().height() <= 1080);
    auto desktop = window.grab();
    { QPainter painter(&desktop); painter.drawPixmap(dialog->mapToGlobal(QPoint(0, 0)) - window.mapToGlobal(QPoint(0, 0)), dialog->grab()); }
    QVERIFY(desktop.save(output + "/new-download-desktop-1080p.png"));
    QTest::mouseClick(dialog->findChild<QPushButton *>("cancelAdd"), Qt::LeftButton);
    // A real Qt command crosses JSON-RPC and removes only the record.
    QTRY_VERIFY(!window.findChild<NewDownloadDialog *>("newDownloadDialog"));
    table->selectRow(0); QTest::mouseClick(window.findChild<QPushButton *>("removeTask"), Qt::LeftButton);
    QTRY_COMPARE(table->model()->rowCount(), 3);
    auto *parallel = window.findChild<QSpinBox *>("parallel"); parallel->setValue(5);
    QTRY_VERIFY(parallel->isEnabled());
    QSignalSpy stopped(&client, &BackendClient::stopped); window.close(); QTRY_VERIFY_WITH_TIMEOUT(!stopped.isEmpty(), 15000);
    QVERIFY(history.open(QIODevice::ReadOnly)); const auto saved = QJsonDocument::fromJson(history.readAll()).object(); history.close();
    QCOMPARE(saved["MaxParallel"].toInt(), 5); QCOMPARE(saved["Items"].toArray().size(), 3);
}

void UiChecks::missingBackend()
{
    BackendClient client; MainWindow window(client); window.resize(1920, 1080); window.show();
    client.start("Z:/does-not-exist/SimpleDownloader.Backend.exe");
    QTRY_VERIFY(!window.findChild<QLabel *>("notice")->text().isEmpty());
    QVERIFY(!window.findChild<QPushButton *>("newDownload")->isEnabled());
    window.close();
    QTRY_VERIFY(!window.isVisible());
}

int main(int argc, char **argv)
{
    QApplication app(argc, argv);
    // The offscreen plugin has no Windows font discovery. Load the same system font
    // explicitly so screenshots exercise real Chinese and Latin glyph metrics.
    if (QFontDatabase::addApplicationFont(QDir(qEnvironmentVariable("WINDIR", "C:/Windows")).filePath("Fonts/msyh.ttc")) < 0)
        qFatal("Cannot load Microsoft YaHei for 1080p screenshot verification");
    applyTheme(app);
    UiChecks checks; return QTest::qExec(&checks, argc, argv);
}
#include "UiChecks.moc"
