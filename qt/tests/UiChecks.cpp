#include "BackendClient.h"
#include "Dialogs.h"
#include "MainWindow.h"
#include "Theme.h"
#include <QApplication>
#include <QCheckBox>
#include <QDesktopServices>
#include <QDir>
#include <QFile>
#include <QFileInfo>
#include <QFontDatabase>
#include <QHeaderView>
#include <QJsonDocument>
#include <QLabel>
#include <QLineEdit>
#include <QPlainTextEdit>
#include <QProcess>
#include <QProcessEnvironment>
#include <QPushButton>
#include <QScreen>
#include <QScopeGuard>
#include <QScrollArea>
#include <QScrollBar>
#include <QSignalSpy>
#include <QSpinBox>
#include <QTableView>
#include <QTemporaryDir>
#include <QTest>
#include <QToolButton>
#include <QUuid>
#include <QUrl>
#define NOMINMAX
#include <windows.h>
#include <tlhelp32.h>
#include <wincrypt.h>

class FileOpenProbe : public QObject
{
    Q_OBJECT
public:
    QList<QUrl> urls;
public slots:
    void record(const QUrl &url) { urls.append(url); }
};

namespace {
const QStringList names { QString::fromUtf8("设计素材合集.zip"), "Qt-6.8.3-windows-x64.exe", "documentation.pdf", "archive-backup.7z" };

bool seedHistory(const QString &directory)
{
    // The real backend restores its production persistence schema, not a mock model.
    QJsonArray items;
    const QList<int> statuses { 3, 4, 5, 3 };
    for (int i = 0; i < names.size(); ++i) {
        QJsonObject request { {"Source", "https://example.invalid/" + names[i]}, {"Directory", directory}, {"CancelEvent", ""},
            {"FileName", names[i]}, {"ProxyUrl", ""}, {"ProxyToken", ""}, {"EngineId", ""} };
        QJsonObject progress { {"Stage", "保存的任务"}, {"Downloaded", (i == 1 ? 100 : 42) * 1024 * 1024}, {"Total", 100 * 1024 * 1024},
            {"Speed", 0}, {"P2PBytes", 0}, {"OtherBytes", (i == 1 ? 100 : 42) * 1024 * 1024} };
        items.append(QJsonObject { {"Id", QUuid::createUuid().toString(QUuid::WithoutBraces)}, {"Name", names[i]}, {"Request", request},
            {"Status", statuses[i]}, {"Progress", progress}, {"Error", i == 2 ? "源站暂时不可用，请重试。" : ""},
            {"TargetKey", directory + "/" + names[i]}, {"AddedAt", "2026-11-04T10:00:00"} });
    }
    QFile history(directory + "/downloads.json");
    return history.open(QIODevice::WriteOnly) && history.write(QJsonDocument(QJsonObject{{"MaxParallel", 3}, {"Items", items}}).toJson()) > 0;
}

bool seedProxy(const QString &directory)
{
    // Match the production DPAPI format using a non-secret fixture token.
    QByteArray token("ui-test-proxy-token");
    DATA_BLOB input { static_cast<DWORD>(token.size()), reinterpret_cast<BYTE *>(token.data()) }, encrypted {};
    if (!CryptProtectData(&input, nullptr, nullptr, nullptr, nullptr, CRYPTPROTECT_UI_FORBIDDEN, &encrypted)) return false;
    const QByteArray protectedToken(reinterpret_cast<char *>(encrypted.pbData), encrypted.cbData);
    LocalFree(encrypted.pbData);
    QFile proxy(directory + "/proxy.json");
    return proxy.open(QIODevice::WriteOnly) && proxy.write(QJsonDocument(QJsonObject {
        {"url", "https://ui-test.example.workers.dev"}, {"token", QString::fromLatin1(protectedToken.toBase64())} }).toJson()) > 0;
}

QString screenshots()
{
    const QString output = qEnvironmentVariable("SD_TEST_SCREENSHOTS", QDir::currentPath() + "/obj/ui-review-1080p");
    QDir().mkpath(output); return output;
}

bool inside(QWidget *widget, QWidget *container)
{
    return widget->isVisibleTo(container) && container->rect().contains(QRect(widget->mapTo(container, QPoint()), widget->size()));
}

auto stopOnExit(BackendClient &client)
{
    return qScopeGuard([&client] {
        if (!client.running()) return;
        QSignalSpy stopped(&client, &BackendClient::stopped); client.stop();
        if (stopped.isEmpty()) stopped.wait(16000);
    });
}

DWORD testBackendProcess()
{
    // Kill only the backend directly owned by this test executable. No global image-name kill.
    const HANDLE snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snapshot == INVALID_HANDLE_VALUE) return 0;
    PROCESSENTRY32W entry {}; entry.dwSize = sizeof(entry); DWORD result = 0;
    if (Process32FirstW(snapshot, &entry)) do {
        if (entry.th32ParentProcessID == GetCurrentProcessId() && QString::fromWCharArray(entry.szExeFile).compare(
            QFileInfo(qEnvironmentVariable("SD_TEST_BACKEND")).fileName(), Qt::CaseInsensitive) == 0) {
            if (result) { result = 0; break; } // An ambiguous target must never be terminated.
            result = entry.th32ProcessID;
        }
    } while (Process32NextW(snapshot, &entry));
    CloseHandle(snapshot); return result;
}
}

class UiChecks : public QObject
{
    Q_OBJECT
private slots:
    void desktop1080p();
    void firstDownload();
    void newDownloadOptions();
    void openCompletedDownload();
    void revealDownloadedFile();
    void missingBackend();
    void disconnectedBackend();
};

void UiChecks::desktop1080p()
{
    QCOMPARE(QGuiApplication::primaryScreen()->size(), QSize(1920, 1080));
    QTemporaryDir temporary; QVERIFY(temporary.isValid()); QVERIFY(seedHistory(temporary.path()));
    const auto backend = qEnvironmentVariable("SD_TEST_BACKEND"); QVERIFY(QFile::exists(backend));
    // Real files prove that record removal and global completion cleanup preserve local content.
    for (int i : {0, 1}) { QFile file(temporary.filePath(names[i])); QVERIFY(file.open(QIODevice::WriteOnly)); file.write("keep this local file"); }
    BackendClient client;
    MainWindow window(client); window.setWindowFlags(Qt::Window | Qt::FramelessWindowHint); window.resize(1920, 1080); window.show();
    const auto cleanup = stopOnExit(client);
    client.start(backend, temporary.path());
    auto *table = window.findChild<QTableView *>("downloadTable"); QVERIFY(table);
    QTRY_COMPARE_WITH_TIMEOUT(table->model()->rowCount(), 4, 15000);
    QCOMPARE(window.size(), QSize(1920, 1080));
    QVERIFY(table->viewport()->width() >= 1400); QVERIFY(table->horizontalHeader()->length() <= table->viewport()->width());
    QCOMPARE(window.findChild<QLabel *>("failedValue")->text(), "1");
    QCOMPARE(window.findChild<QLabel *>("doneValue")->text(), "1");
    QVERIFY(window.findChild<QPushButton *>("category2")->accessibleName().contains(QString::fromUtf8("2 个任务")));
    auto *search = window.findChild<QLineEdit *>("search"); QVERIFY(search);
    search->setText(QString::fromUtf8("设计")); QTRY_COMPARE(table->model()->rowCount(), 1);
    search->clear(); QTRY_COMPARE(table->model()->rowCount(), 4);
    QTest::mouseClick(window.findChild<QPushButton *>("category1"), Qt::LeftButton);
    QTRY_COMPARE(window.findChild<QLabel *>("emptyTitle")->text(), QString::fromUtf8("当前分类没有任务"));
    QTest::mouseClick(window.findChild<QPushButton *>("emptyAction"), Qt::LeftButton); QTRY_COMPARE(table->model()->rowCount(), 4);
    search->setText("no matching file");
    QTRY_COMPARE(window.findChild<QLabel *>("emptyTitle")->text(), QString::fromUtf8("没有找到匹配任务"));
    QVERIFY(window.grab().save(screenshots() + "/search-empty-1080p.png"));
    QTest::mouseClick(window.findChild<QPushButton *>("emptyAction"), Qt::LeftButton); QTRY_COMPARE(table->model()->rowCount(), 4);
    QTest::mouseClick(window.findChild<QPushButton *>("category3"), Qt::LeftButton); QTRY_COMPARE(table->model()->rowCount(), 1);
    search->setText("no matching file"); QVERIFY(window.findChild<QPushButton *>("emptySecondary")->isVisible());
    QTest::mouseClick(window.findChild<QPushButton *>("emptySecondary"), Qt::LeftButton);
    QTRY_COMPARE(table->model()->rowCount(), 4); QVERIFY(search->text().isEmpty());
    QTest::mouseClick(window.findChild<QPushButton *>("category4"), Qt::LeftButton); QTRY_COMPARE(table->model()->rowCount(), 1);
    table->selectRow(0);
    QTRY_COMPARE(window.findChild<QPushButton *>("resumeTask")->text(), QString::fromUtf8("重试下载"));
    QVERIFY(!window.findChild<QPushButton *>("pauseTask")->isEnabled());
    QCOMPARE(window.findChild<QLineEdit *>("detailError")->text(), QString::fromUtf8("源站暂时不可用，请重试。"));
    window.findChild<QToolButton *>("transferToggle")->click();
    window.resize(1100, 760); QTest::qWait(100);
    QCOMPARE(window.size(), QSize(1100, 760));
    QVERIFY(table->horizontalHeader()->length() <= table->viewport()->width());
    for (const auto *name : {"detailName", "detailDirectory", "detailSource", "detailError"}) {
        auto *field = window.findChild<QLineEdit *>(name); QVERIFY(field && field->isReadOnly());
        QVERIFY2(field->height() >= field->fontMetrics().height() + 6, name); QVERIFY2(inside(field, &window), name);
    }
    for (const auto *name : {"newDownload", "pauseAll", "resumeAll", "clearCompleted", "resumeTask", "openFolder", "removeTask"})
        QVERIFY2(inside(window.findChild<QPushButton *>(name), &window), name);
    QVERIFY(inside(window.findChild<QPlainTextEdit *>("taskDetails"), &window));
    QVERIFY(window.grab().save(screenshots() + "/failed-expanded-1100x760.png"));
    QTest::mouseClick(window.findChild<QPushButton *>("category0"), Qt::LeftButton); table->selectRow(0);
    QTRY_COMPARE(window.findChild<QPushButton *>("resumeTask")->text(), QString::fromUtf8("继续下载"));
    auto *directory = window.findChild<QLineEdit *>("detailDirectory"); directory->setFocus(); directory->selectAll();
    const auto selectedDirectory = directory->selectedText(); QVERIFY(!selectedDirectory.isEmpty());
    window.refresh(); QTest::qWait(750); QCOMPARE(directory->selectedText(), selectedDirectory);
    QCOMPARE(table->currentIndex().data(Qt::UserRole).toJsonObject()["name"].toString(), names[0]);
    window.findChild<QToolButton *>("transferToggle")->click(); window.resize(1920, 1080);
    QTest::qWait(100); QVERIFY(window.grab().save(screenshots() + "/downloads-1080p.png"));
    window.activateWindow(); QTest::keyClick(&window, Qt::Key_F, Qt::ControlModifier); QTRY_VERIFY(search->hasFocus());
    QTest::keyClick(&window, Qt::Key_N, Qt::ControlModifier);
    QTRY_VERIFY(window.findChild<NewDownloadDialog *>("newDownloadDialog"));
    auto *dialog = window.findChild<NewDownloadDialog *>("newDownloadDialog");
    QVERIFY(dialog->frameGeometry().width() <= 1920); QVERIFY(dialog->frameGeometry().height() <= 1080);
    QTest::mouseClick(dialog->findChild<QPushButton *>("cancelAdd"), Qt::LeftButton);
    QTRY_VERIFY(!window.findChild<NewDownloadDialog *>("newDownloadDialog"));
    window.activateWindow(); table->selectRow(0); table->setFocus(); QTRY_VERIFY(table->hasFocus());
    QTest::keyClick(table, Qt::Key_Delete);
    QTRY_COMPARE(table->model()->rowCount(), 3); QVERIFY(QFile::exists(temporary.filePath(names[0])));
    // Completed item is hidden by search; the clearly global action still cleans its record.
    search->setText("archive"); QTRY_COMPARE(table->model()->rowCount(), 1);
    QTest::mouseClick(window.findChild<QPushButton *>("clearCompleted"), Qt::LeftButton);
    QTRY_COMPARE(window.findChild<QLabel *>("doneValue")->text(), "0");
    QCOMPARE(table->model()->rowCount(), 1); QVERIFY(QFile::exists(temporary.filePath(names[1])));
    search->clear(); QTRY_COMPARE(table->model()->rowCount(), 2);
    auto *parallel = window.findChild<QSpinBox *>("parallel"); parallel->setValue(5); QTRY_VERIFY(parallel->isEnabled());
    QSignalSpy stopped(&client, &BackendClient::stopped); window.close(); QTRY_VERIFY_WITH_TIMEOUT(!stopped.isEmpty(), 15000);
    QFile history(temporary.filePath("downloads.json")); QVERIFY(history.open(QIODevice::ReadOnly));
    const auto saved = QJsonDocument::fromJson(history.readAll()).object(); history.close();
    QCOMPARE(saved["MaxParallel"].toInt(), 5); QCOMPARE(saved["Items"].toArray().size(), 2);
    BackendClient restoredClient;
    MainWindow restored(restoredClient); restored.resize(1100, 760); restored.show();
    const auto restoredCleanup = stopOnExit(restoredClient);
    restoredClient.start(backend, temporary.path());
    QTRY_COMPARE(restored.findChild<QTableView *>("downloadTable")->model()->rowCount(), 2);
    QCOMPARE(restored.findChild<QSpinBox *>("parallel")->value(), 5);
    restored.close(); QTRY_VERIFY_WITH_TIMEOUT(!restored.isVisible(), 15000);
}

void UiChecks::firstDownload()
{
    QTemporaryDir temporary; QVERIFY(temporary.isValid());
    BackendClient client; MainWindow window(client); window.resize(1100, 760); window.show(); const auto cleanup = stopOnExit(client);
    QCOMPARE(window.findChild<QLabel *>("emptyTitle")->text(), QString::fromUtf8("正在连接下载服务…"));
    QVERIFY(!window.findChild<QPushButton *>("newDownload")->isEnabled());
    QVERIFY(!window.findChild<QPushButton *>("emptyAction")->isVisible());
    client.start(qEnvironmentVariable("SD_TEST_BACKEND"), temporary.path());
    QTRY_COMPARE(window.findChild<QLabel *>("emptyTitle")->text(), QString::fromUtf8("还没有下载任务"));
    QVERIFY(window.grab().save(screenshots() + "/first-download-1100x760.png"));
    QTest::mouseClick(window.findChild<QPushButton *>("emptyAction"), Qt::LeftButton);
    QTRY_VERIFY(window.findChild<NewDownloadDialog *>("newDownloadDialog"));
    auto *dialog = window.findChild<NewDownloadDialog *>();
    dialog->findChild<QPlainTextEdit *>("source")->setPlainText("http://127.0.0.1:1/ui-created-task.bin");
    dialog->findChild<QLineEdit *>("destination")->setText(temporary.filePath("files"));
    QTest::mouseClick(dialog->findChild<QPushButton *>("submitDownload"), Qt::LeftButton);
    QTRY_VERIFY(!window.findChild<NewDownloadDialog *>());
    auto *table = window.findChild<QTableView *>("downloadTable"); QTRY_COMPARE(table->model()->rowCount(), 1);
    table->selectRow(0);
    QCOMPARE(QDir::fromNativeSeparators(window.findChild<QLineEdit *>("detailDirectory")->text()), temporary.filePath("files"));
    QCOMPARE(table->model()->index(0, 0).data().toString(), "ui-created-task.bin");
    window.close(); QTRY_VERIFY_WITH_TIMEOUT(!window.isVisible(), 15000);
}

void UiChecks::newDownloadOptions()
{
    QTemporaryDir temporary; QVERIFY(temporary.isValid());
    BackendClient client;
    client.start(qEnvironmentVariable("SD_TEST_BACKEND"), temporary.path()); QTRY_VERIFY(client.running());
    NewDownloadDialog dialog(client, temporary.path()); dialog.setWindowFlags(Qt::Window | Qt::FramelessWindowHint); dialog.show();
    const auto cleanup = stopOnExit(client);
    bool listed = false; client.call("downloads.list", {}, &dialog, [&listed](const QJsonValue &, const QString &error) { listed = error.isEmpty(); }); QTRY_VERIFY(listed);
    auto *source = dialog.findChild<QPlainTextEdit *>("source"); auto *destination = dialog.findChild<QLineEdit *>("destination");
    auto *fileName = dialog.findChild<QLineEdit *>("fileName"); auto *submit = dialog.findChild<QPushButton *>("submitDownload");
    auto *error = dialog.findChild<QLabel *>("addError"); auto *toggle = dialog.findChild<QToolButton *>("proxyToggle");
    auto *useProxy = dialog.findChild<QCheckBox *>("useProxy"); auto *proxyUrl = dialog.findChild<QLineEdit *>("proxyUrl"); auto *token = dialog.findChild<QLineEdit *>("proxyToken");
    auto *scroll = dialog.findChild<QScrollArea *>("downloadFormScroll");
    QVERIFY(!toggle->isChecked()); QVERIFY(!dialog.findChild<QWidget *>("proxyBody")->isVisible());
    QCOMPARE(dialog.findChild<QLabel *>("proxyStatus")->text(), QString::fromUtf8("未启用"));
    QVERIFY(dialog.grab().save(screenshots() + "/new-download-basic.png"));
    QTest::mouseClick(submit, Qt::LeftButton); QVERIFY(error->text().contains("1–200")); QTRY_VERIFY(source->hasFocus());
    // URL entry is a form field: Tab should leave it rather than insert a tab into a link.
    QTest::keyClick(source, Qt::Key_Tab); QVERIFY(!source->hasFocus()); QVERIFY(source->toPlainText().isEmpty());
    source->setPlainText("https://example.invalid/file.zip"); fileName->setText("custom.zip"); destination->clear();
    QTest::mouseClick(submit, Qt::LeftButton); QVERIFY(error->text().contains(QString::fromUtf8("保存位置")));
    QCOMPARE(source->toPlainText(), "https://example.invalid/file.zip"); QCOMPARE(fileName->text(), "custom.zip");
    destination->setText(temporary.path()); source->setPlainText("not-a-download");
    QSignalSpy clicks(submit, &QPushButton::clicked); QTest::mouseClick(submit, Qt::LeftButton);
    QVERIFY(!submit->isEnabled()); QVERIFY(!source->isEnabled()); QVERIFY(!destination->isEnabled()); QVERIFY(!dialog.findChild<QPushButton *>("cancelAdd")->isEnabled());
    QCOMPARE(submit->text(), QString::fromUtf8("正在添加…")); submit->click(); QCOMPARE(clicks.size(), 1);
    QTRY_VERIFY_WITH_TIMEOUT(error->text().contains(QString::fromUtf8("第 1 行")), 5000);
    QVERIFY(submit->isEnabled()); QVERIFY(source->isEnabled()); QCOMPARE(source->toPlainText(), "not-a-download"); QCOMPARE(destination->text(), temporary.path()); QCOMPARE(fileName->text(), "custom.zip");
    source->setPlainText("https://example.invalid/a\nhttps://example.invalid/b"); QVERIFY(!fileName->isEnabled());
    QVERIFY(dialog.findChild<QLabel *>("fileNameHint")->text().contains(QString::fromUtf8("批量")));
    source->setPlainText("magnet:?xt=urn:btih:" + QString(40, '1')); QVERIFY(!fileName->isEnabled());
    QVERIFY(dialog.findChild<QLabel *>("fileNameHint")->text().contains(QString::fromUtf8("磁力")));
    source->setPlainText("  \nhttps://example.invalid/file.zip\n  "); QVERIFY(fileName->isEnabled());
    source->setPlainText(QString("https://example.invalid/file.zip\n").repeated(201)); QTest::mouseClick(submit, Qt::LeftButton); QVERIFY(error->text().contains("1–200"));
    source->setPlainText("https://example.invalid/file.zip"); error->clear();
    dialog.resize(660, 600); QCOMPARE(dialog.size(), QSize(660, 600));
    toggle->click(); scroll->ensureWidgetVisible(useProxy); QTest::mouseClick(useProxy, Qt::LeftButton);
    QVERIFY(proxyUrl->isEnabled()); proxyUrl->setText("https://ui-test.example.workers.dev"); token->setText("ui-test-proxy-token");
    toggle->click(); QVERIFY(useProxy->isChecked()); QVERIFY(!dialog.findChild<QWidget *>("proxyBody")->isVisible());
    QCOMPARE(dialog.findChild<QLabel *>("proxyStatus")->text(), QString::fromUtf8("已启用"));
    QCOMPARE(token->text(), "ui-test-proxy-token"); toggle->click();
    QTest::qWait(50); scroll->verticalScrollBar()->setValue(scroll->verticalScrollBar()->maximum()); QTest::qWait(100);
    QVERIFY(inside(token, scroll->viewport())); QVERIFY(inside(dialog.findChild<QPushButton *>("quickConnect"), scroll->viewport()));
    QVERIFY(inside(submit, &dialog)); QVERIFY(inside(error, &dialog)); QCOMPARE(token->echoMode(), QLineEdit::Password);
    proxyUrl->setFocus(); QTest::keyClick(proxyUrl, Qt::Key_Tab); QTRY_VERIFY(token->hasFocus());
    QVERIFY(dialog.grab().save(screenshots() + "/proxy-expanded-660x600.png"));
    QTest::mouseClick(dialog.findChild<QPushButton *>("cancelAdd"), Qt::LeftButton); QVERIFY(!dialog.isVisible());
    QVERIFY(seedProxy(temporary.path()));
    NewDownloadDialog saved(client, temporary.path()); saved.show();
    QTRY_VERIFY(saved.findChild<QCheckBox *>("useProxy")->isChecked());
    QVERIFY(saved.findChild<QToolButton *>("proxyToggle")->isChecked()); QVERIFY(saved.findChild<QWidget *>("proxyBody")->isVisible());
    QCOMPARE(saved.findChild<QLabel *>("proxyStatus")->text(), QString::fromUtf8("已启用"));
    QCOMPARE(saved.findChild<QLineEdit *>("proxyUrl")->text(), "https://ui-test.example.workers.dev");
    QCOMPARE(saved.findChild<QLineEdit *>("proxyToken")->text(), "ui-test-proxy-token");
    saved.close(); QSignalSpy stopped(&client, &BackendClient::stopped); client.stop(); QTRY_VERIFY_WITH_TIMEOUT(!stopped.isEmpty(), 15000);
}

void UiChecks::openCompletedDownload()
{
    QTemporaryDir temporary; QVERIFY(temporary.isValid()); QVERIFY(seedHistory(temporary.path()));
    const QString specialName = QString::fromUtf8("中文 安装包 100% #.exe");
    QFile history(temporary.filePath("downloads.json")); QVERIFY(history.open(QIODevice::ReadOnly));
    auto saved = QJsonDocument::fromJson(history.readAll()).object(); history.close();
    const auto prototype = saved["Items"].toArray()[1].toObject();
    struct Entry { QString name, source, directory; int status = 4; };
    const QList<Entry> entries {
        {names[0], "https://example.invalid/paused.zip", temporary.path(), 3},
        {names[1], "https://example.invalid/setup.exe", temporary.path()},
        {names[2], "https://example.invalid/failed.pdf", temporary.path(), 5},
        {specialName, "https://example.invalid/custom.exe", temporary.path()},
        {"missing.bin", "https://example.invalid/missing.bin", temporary.path()},
        {"removed.bin", "https://example.invalid/removed.bin", temporary.filePath("removed-directory")},
        {"magnet-bundle", "magnet:?xt=urn:btih:" + QString(40, '1'), temporary.path()},
        {"local-bundle", temporary.filePath("fixture.torrent"), temporary.path()},
        {"http-file.torrent", "https://example.invalid/file.torrent", temporary.path()}
    };
    QJsonArray items;
    for (const auto &entry : entries) {
        auto item = prototype; auto request = item["Request"].toObject();
        request["Source"] = entry.source; request["Directory"] = entry.directory; request["FileName"] = entry.name;
        item["Request"] = request; item["Name"] = entry.name; item["Status"] = entry.status;
        item["Id"] = QUuid::createUuid().toString(QUuid::WithoutBraces); item["TargetKey"] = entry.directory + "/" + entry.name;
        items.append(item);
    }
    saved["Items"] = items; QVERIFY(history.open(QIODevice::WriteOnly | QIODevice::Truncate));
    QVERIFY(history.write(QJsonDocument(saved).toJson()) > 0); history.close();
    for (const auto &name : {names[0], names[1], names[2], specialName}) {
        QFile file(temporary.filePath(name)); QVERIFY(file.open(QIODevice::WriteOnly)); file.write("file-open fixture; never execute");
    }
    FileOpenProbe opened; QDesktopServices::setUrlHandler("file", &opened, "record");
    const auto restoreHandler = qScopeGuard([] { QDesktopServices::unsetUrlHandler("file"); });
    BackendClient client; MainWindow window(client); window.resize(1100, 760); window.show(); const auto cleanup = stopOnExit(client);
    client.start(qEnvironmentVariable("SD_TEST_BACKEND"), temporary.path());
    auto *table = window.findChild<QTableView *>("downloadTable");
    auto *search = window.findChild<QLineEdit *>("search"); auto *notice = window.findChild<QLabel *>("notice");
    QTRY_COMPARE(table->model()->rowCount(), entries.size());
    const auto clickRow = [table](int row, int column, bool twice) {
        const QPoint point = table->visualRect(table->model()->index(row, column)).center();
        QTest::mouseClick(table->viewport(), Qt::LeftButton, Qt::NoModifier, point);
        if (twice) QTest::mouseDClick(table->viewport(), Qt::LeftButton, Qt::NoModifier, point);
    };
    clickRow(1, 0, false); QCOMPARE(opened.urls.size(), 0);
    clickRow(1, 0, true); QCOMPARE(opened.urls.size(), 1);
    QCOMPARE(opened.urls.last(), QUrl::fromLocalFile(temporary.filePath(names[1])));
    window.activateWindow(); table->setFocus(); QTRY_VERIFY(table->hasFocus());
    QTest::keyClick(table, Qt::Key_Return); QCOMPARE(opened.urls.size(), 2);
    QTest::keyClick(table, Qt::Key_Enter); QCOMPARE(opened.urls.size(), 3);

    // A filtered row zero must dispatch its own item, including clicks in other columns.
    QTest::mouseClick(window.findChild<QPushButton *>("category3"), Qt::LeftButton);
    search->setText(specialName); QTRY_COMPARE(table->model()->rowCount(), 1);
    QCOMPARE(table->model()->index(0, 0).data().toString(), specialName);
    clickRow(0, 3, false); QCOMPARE(opened.urls.size(), 3);
    clickRow(0, 3, true); QCOMPARE(opened.urls.size(), 4);
    QCOMPARE(opened.urls.last().toLocalFile(), temporary.filePath(specialName));
    QVERIFY(opened.urls.last().fragment().isEmpty()); QVERIFY(opened.urls.last().query().isEmpty());
    QVERIFY(opened.urls.last().toEncoded().contains("%25")); QVERIFY(opened.urls.last().toEncoded().contains("%23"));
    search->setFocus(); QTRY_VERIFY(search->hasFocus()); QTest::keyClick(search, Qt::Key_Return);
    auto *detailName = window.findChild<QLineEdit *>("detailName"); detailName->setFocus(); QTRY_VERIFY(detailName->hasFocus());
    QTest::keyClick(detailName, Qt::Key_Return); QCOMPARE(opened.urls.size(), 4);
    QTest::mouseDClick(table->viewport(), Qt::LeftButton, Qt::NoModifier, table->viewport()->rect().bottomRight() - QPoint(10, 10));
    QCOMPARE(opened.urls.size(), 4);

    QTest::mouseClick(window.findChild<QPushButton *>("category0"), Qt::LeftButton);
    const QList<QPair<QString, QString>> rejected {
        {names[0], QString::fromUtf8("完成")}, {names[2], QString::fromUtf8("完成")},
        {"missing.bin", QString::fromUtf8("打开目录")}, {"removed.bin", QString::fromUtf8("检查路径")},
        {"http-file.torrent", QString::fromUtf8("打开目录")}
    };
    for (const auto &entry : rejected) {
        search->setText(entry.first); QTRY_COMPARE(table->model()->rowCount(), 1); clickRow(0, 0, true);
        QCOMPARE(opened.urls.size(), 4); QVERIFY2(notice->text().contains(entry.second), qPrintable(notice->text()));
    }
    for (const auto &name : {QString("magnet-bundle"), QString("local-bundle")}) {
        search->setText(name); QTRY_COMPARE(table->model()->rowCount(), 1);
        const auto before = opened.urls.size(); clickRow(0, 0, true);
        QCOMPARE(opened.urls.size(), before + 1); QCOMPARE(opened.urls.last(), QUrl::fromLocalFile(temporary.path()));
        QVERIFY(notice->text().isEmpty());
    }
    search->setText(specialName); QTRY_COMPARE(table->model()->rowCount(), 1);
    const auto beforeClose = opened.urls.size(); window.close();
    // Queueing a late item activation during close must not launch anything.
    QVERIFY(QMetaObject::invokeMethod(table, "doubleClicked", Qt::DirectConnection,
        Q_ARG(QModelIndex, table->model()->index(0, 0))));
    QCOMPARE(opened.urls.size(), beforeClose); QTRY_VERIFY_WITH_TIMEOUT(!window.isVisible(), 15000);
}

void UiChecks::revealDownloadedFile()
{
    QTemporaryDir temporary; QVERIFY(temporary.isValid()); QVERIFY(seedHistory(temporary.path()));
    const QString specialName = QString::fromUtf8("中文 安装包 100% #,test.exe");
    const QString selectedFile = temporary.filePath(specialName);
    QFile history(temporary.filePath("downloads.json")); QVERIFY(history.open(QIODevice::ReadOnly));
    auto saved = QJsonDocument::fromJson(history.readAll()).object(); history.close();
    auto items = saved["Items"].toArray();
    auto item = items[1].toObject(); item["Name"] = specialName; items[1] = item;
    item = items[2].toObject(); auto request = item["Request"].toObject();
    request["Directory"] = temporary.filePath("removed-directory"); item["Request"] = request; items[2] = item;
    item = items[3].toObject(); item["Name"] = "bt-bundle"; request = item["Request"].toObject();
    request["Source"] = "magnet:?xt=urn:btih:" + QString(40, '1'); item["Request"] = request; items[3] = item;
    saved["Items"] = items; QVERIFY(history.open(QIODevice::WriteOnly | QIODevice::Truncate));
    QVERIFY(history.write(QJsonDocument(saved).toJson()) > 0); history.close();
    { QFile file(selectedFile); QVERIFY(file.open(QIODevice::WriteOnly)); file.write("selection fixture; never execute"); }

    QJsonArray originalHandles;
    const auto explorer = [&temporary, &selectedFile, &originalHandles](const QString &mode) {
        QProcess process; auto environment = QProcessEnvironment::systemEnvironment();
        environment.insert("SD_REVEAL_FOLDER", QDir::toNativeSeparators(temporary.path()));
        environment.insert("SD_REVEAL_FILE", QDir::toNativeSeparators(selectedFile));
        environment.insert("SD_REVEAL_HANDLES", QString::fromUtf8(QJsonDocument(originalHandles).toJson(QJsonDocument::Compact)));
        process.setProcessEnvironment(environment);
        QSignalSpy finished(&process, &QProcess::finished);
        process.start("powershell.exe", {"-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
            "-File", QCoreApplication::applicationDirPath() + "/ExplorerSelection.ps1", "-Mode", mode});
        if (finished.isEmpty() && !finished.wait(16000)) {
            process.kill(); process.waitForFinished(1000); return QJsonObject{{"error", "Explorer probe timed out"}};
        }
        if (process.exitCode() != 0) return QJsonObject{{"error", QString::fromLocal8Bit(process.readAllStandardError())}};
        return QJsonDocument::fromJson(QByteArray::fromBase64(process.readAllStandardOutput().trimmed())).object();
    };
    const auto snapshot = explorer("Snapshot"); QVERIFY2(snapshot.contains("handles"), qPrintable(QString::fromUtf8(QJsonDocument(snapshot).toJson())));
    originalHandles = snapshot["handles"].toArray();
    const auto closeOwnedExplorer = qScopeGuard([&explorer] { explorer("Cleanup"); });
    FileOpenProbe opened; QDesktopServices::setUrlHandler("file", &opened, "record");
    const auto restoreHandler = qScopeGuard([] { QDesktopServices::unsetUrlHandler("file"); });
    BackendClient client; MainWindow window(client); window.resize(1100, 760); window.show(); const auto cleanup = stopOnExit(client);
    client.start(qEnvironmentVariable("SD_TEST_BACKEND"), temporary.path());
    auto *table = window.findChild<QTableView *>("downloadTable");
    auto *search = window.findChild<QLineEdit *>("search"); auto *folder = window.findChild<QPushButton *>("openFolder");
    auto *notice = window.findChild<QLabel *>("notice"); QTRY_COMPARE(table->model()->rowCount(), 4);
    QVERIFY(!folder->isEnabled()); QTest::mouseClick(folder, Qt::LeftButton); QCOMPARE(opened.urls.size(), 0);
    QTest::mouseClick(window.findChild<QPushButton *>("category3"), Qt::LeftButton);
    search->setText(specialName); QTRY_COMPARE(table->model()->rowCount(), 1);
    QTest::mouseClick(table->viewport(), Qt::LeftButton, Qt::NoModifier, table->visualRect(table->model()->index(0, 0)).center());
    QVERIFY(folder->isEnabled()); QTest::mouseClick(folder, Qt::LeftButton);
    const auto selection = explorer("Wait");
    QVERIFY2(selection["selected"].toBool(), qPrintable(QString::fromUtf8(QJsonDocument(selection).toJson())));
    QCOMPARE(opened.urls.size(), 0); QVERIFY(notice->text().isEmpty());
    qInfo("PASS: actual Explorer selected the filtered file with Chinese, spaces, percent, hash and comma in its name");

    QTest::mouseClick(window.findChild<QPushButton *>("category0"), Qt::LeftButton);
    search->setText(names[2]); QTRY_COMPARE(table->model()->rowCount(), 1); table->selectRow(0);
    QTest::mouseClick(folder, Qt::LeftButton); QCOMPARE(opened.urls.size(), 0);
    QVERIFY(notice->text().contains(QString::fromUtf8("检查路径")));
    search->setText(specialName); QTRY_COMPARE(table->model()->rowCount(), 1); table->selectRow(0);
    QVERIFY(QFile::remove(selectedFile)); QTest::mouseClick(folder, Qt::LeftButton);
    QCOMPARE(opened.urls.size(), 1); QCOMPARE(opened.urls.last(), QUrl::fromLocalFile(temporary.path()));
    QVERIFY(notice->text().isEmpty());
    search->setText("bt-bundle"); QTRY_COMPARE(table->model()->rowCount(), 1); table->selectRow(0);
    QTest::mouseClick(folder, Qt::LeftButton); QCOMPARE(opened.urls.size(), 2);
    QCOMPARE(opened.urls.last(), QUrl::fromLocalFile(temporary.path()));
    window.close(); QTRY_VERIFY_WITH_TIMEOUT(!window.isVisible(), 15000);
}

void UiChecks::missingBackend()
{
    QTemporaryDir temporary; BackendClient client; MainWindow window(client); window.resize(1100, 760); window.show();
    client.start(temporary.filePath("missing-backend.exe"));
    QTRY_COMPARE(window.findChild<QLabel *>("serviceStatus")->text(), QString::fromUtf8("下载服务不可用"));
    QVERIFY(!window.findChild<QLabel *>("notice")->text().isEmpty());
    QCOMPARE(window.findChild<QLabel *>("emptyTitle")->text(), QString::fromUtf8("下载服务暂不可用"));
    QVERIFY(!window.findChild<QPushButton *>("newDownload")->isEnabled()); QVERIFY(!window.findChild<QPushButton *>("emptyAction")->isVisible());
    QVERIFY(window.grab().save(screenshots() + "/missing-service-1100x760.png"));
    window.close(); QTRY_VERIFY(!window.isVisible());
}

void UiChecks::disconnectedBackend()
{
    QTemporaryDir temporary; QVERIFY(temporary.isValid()); QVERIFY(seedHistory(temporary.path()));
    { QFile file(temporary.filePath(names[1])); QVERIFY(file.open(QIODevice::WriteOnly)); file.write("never execute"); }
    FileOpenProbe opened; QDesktopServices::setUrlHandler("file", &opened, "record");
    const auto restoreHandler = qScopeGuard([] { QDesktopServices::unsetUrlHandler("file"); });
    BackendClient client; MainWindow window(client); window.resize(1100, 760); window.show(); const auto cleanup = stopOnExit(client);
    client.start(qEnvironmentVariable("SD_TEST_BACKEND"), temporary.path());
    auto *table = window.findChild<QTableView *>("downloadTable"); QTRY_COMPARE(table->model()->rowCount(), 4); table->selectRow(0);
    const auto directory = window.findChild<QLineEdit *>("detailDirectory")->text();
    const DWORD child = testBackendProcess(); QVERIFY2(child != 0, "Expected exactly one backend owned by this test process");
    const HANDLE process = OpenProcess(PROCESS_TERMINATE, FALSE, child); QVERIFY(process != nullptr);
    const bool terminated = TerminateProcess(process, 99) != 0; CloseHandle(process); QVERIFY(terminated);
    QTRY_COMPARE(window.findChild<QLabel *>("serviceStatus")->text(), QString::fromUtf8("下载服务不可用"));
    QCOMPARE(table->model()->rowCount(), 4); QCOMPARE(window.findChild<QLineEdit *>("detailDirectory")->text(), directory);
    QVERIFY(window.findChild<QLabel *>("taskSummary")->text().contains(QString::fromUtf8("暂不更新")));
    QCOMPARE(window.findChild<QLabel *>("speedValue")->text(), QString::fromUtf8("—"));
    for (const auto *name : {"newDownload", "pauseAll", "resumeAll", "clearCompleted", "pauseTask", "resumeTask", "openFolder", "removeTask"})
        QVERIFY2(!window.findChild<QPushButton *>(name)->isEnabled(), name);
    QVERIFY(!window.findChild<QSpinBox *>("parallel")->isEnabled());
    const auto point = table->visualRect(table->model()->index(1, 0)).center();
    QTest::mouseClick(table->viewport(), Qt::LeftButton, Qt::NoModifier, point);
    QTest::mouseDClick(table->viewport(), Qt::LeftButton, Qt::NoModifier, point); QCOMPARE(opened.urls.size(), 0);
    table->setFocus(); QTRY_VERIFY(table->hasFocus()); QTest::keyClick(table, Qt::Key_Return); QCOMPARE(opened.urls.size(), 0);
    QVERIFY(window.grab().save(screenshots() + "/disconnected-service-1100x760.png"));
    window.close(); QTRY_VERIFY(!window.isVisible());
}

int main(int argc, char **argv)
{
    QApplication app(argc, argv);
    app.setQuitOnLastWindowClosed(false);
    // Offscreen Windows has no font discovery; use real Chinese/Latin system glyphs.
    if (QFontDatabase::addApplicationFont(QDir(qEnvironmentVariable("WINDIR", "C:/Windows")).filePath("Fonts/msyh.ttc")) < 0)
        qFatal("Cannot load Microsoft YaHei for screenshot verification");
    applyTheme(app);
    UiChecks checks; return QTest::qExec(&checks, argc, argv);
}
#include "UiChecks.moc"
