#include "BackendClient.h"
#include "Dialogs.h"
#include "MainWindow.h"
#include "Theme.h"
#include <QAction>
#include <QApplication>
#include <QCheckBox>
#include <QClipboard>
#include <QContextMenuEvent>
#include <QDesktopServices>
#include <QDir>
#include <QFile>
#include <QFileInfo>
#include <QFontDatabase>
#include <QHeaderView>
#include <QJsonDocument>
#include <QLabel>
#include <QLineEdit>
#include <QMimeData>
#include <QMenu>
#include <QMessageBox>
#include <QPainter>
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
#include <QStatusBar>
#include <QTableView>
#include <QTemporaryDir>
#include <QTest>
#include <QToolButton>
#include <QUuid>
#include <QUrl>
#include <memory>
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

DownloadConflictDialog *visibleConflict(QWidget &parent)
{
    for (auto *dialog : parent.findChildren<DownloadConflictDialog *>()) if (dialog->isVisible()) return dialog;
    return nullptr;
}

QMessageBox *visibleRemoval(QWidget &parent)
{
    for (auto *dialog : parent.findChildren<QMessageBox *>("removeRecordDialog")) if (dialog->isVisible()) return dialog;
    return nullptr;
}

bool writeFile(const QString &path, const QByteArray &contents)
{
    QFile file(path); return file.open(QIODevice::WriteOnly) && file.write(contents) == contents.size();
}

QByteArray readFile(const QString &path)
{
    QFile file(path); if (!file.open(QIODevice::ReadOnly)) return {}; return file.readAll();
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

void requestTaskMenu(QTableView *table, const QPoint &point)
{
    QContextMenuEvent event(QContextMenuEvent::Mouse, point, table->viewport()->mapToGlobal(point));
    QApplication::sendEvent(table->viewport(), &event);
}
}

class UiChecks : public QObject
{
    Q_OBJECT
private slots:
    void desktop1080p();
    void firstDownload();
    void newDownloadOptions();
    void duplicateDownloadChoices();
    void duplicateBatchAndRetry();
    void duplicateDownloadDisconnect();
    void openCompletedDownload();
    void revealDownloadedFile();
    void copyDownloadValues();
    void taskContextMenu();
    void removeRecordChoices();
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
    QTRY_VERIFY(visibleRemoval(window));
    visibleRemoval(window)->findChild<QPushButton *>("keepPhysicalFiles")->click();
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

void UiChecks::duplicateDownloadChoices()
{
    QTemporaryDir temporary; QVERIFY(temporary.isValid());
    const QString original = temporary.filePath("archive.zip"), occupiedAlias = temporary.filePath("archive (1).zip");
    QVERIFY(writeFile(original, "original file")); QVERIFY(writeFile(occupiedAlias, "existing alias"));
    BackendClient client; const auto cleanup = stopOnExit(client);
    client.start(qEnvironmentVariable("SD_TEST_BACKEND"), temporary.path()); QTRY_VERIFY(client.running());
    NewDownloadDialog dialog(client, temporary.path()); dialog.show(); QSignalSpy added(&dialog, &NewDownloadDialog::added);
    auto *source = dialog.findChild<QPlainTextEdit *>("source"); const QString url = "http://127.0.0.1:1/archive.zip"; source->setPlainText(url);
    auto *submit = dialog.findChild<QPushButton *>("submitDownload"); submit->click();
    QTRY_VERIFY(visibleConflict(dialog)); auto *conflict = visibleConflict(dialog);
    auto *alias = conflict->findChild<QLineEdit *>("conflictAlias"); QCOMPARE(alias->text(), "archive (2).zip");
    QTRY_VERIFY(alias->hasFocus()); QVERIFY(!submit->isEnabled()); submit->click(); QCOMPARE(added.size(), 0);
    for (const auto *name : {"cancelConflict", "restartConflict", "renameConflict"}) {
        auto *action = conflict->findChild<QPushButton *>(name); QVERIFY(inside(action, conflict)); QVERIFY(!action->isDefault());
    }
    QVERIFY(conflict->findChild<QLabel *>("restartWarning")->text().contains(QString::fromUtf8("覆盖原文件")));
    QVERIFY(conflict->grab().save(screenshots() + "/duplicate-download-choices.png"));
    // Pressing Enter in the filename field must not implicitly overwrite.
    QTest::keyClick(alias, Qt::Key_Return); QVERIFY(conflict->isVisible()); QCOMPARE(readFile(original), QByteArray("original file"));
    alias->setText("CON.zip"); conflict->findChild<QPushButton *>("renameConflict")->click();
    QVERIFY(conflict->findChild<QLabel *>("conflictError")->text().contains(QString::fromUtf8("文件名无效")));
    alias->setText("archive (1).zip"); conflict->findChild<QPushButton *>("renameConflict")->click();
    QTRY_VERIFY(visibleConflict(dialog)); conflict = visibleConflict(dialog);
    QCOMPARE(conflict->findChild<QLineEdit *>("conflictFileName")->text(), "archive (1).zip");
    QTest::keyClick(conflict, Qt::Key_Escape);
    QTRY_VERIFY(submit->isEnabled()); QVERIFY(dialog.isVisible()); QCOMPARE(source->toPlainText(), url); QCOMPARE(added.size(), 0);
    bool listed = false; QJsonObject state;
    client.call("downloads.list", {}, &dialog, [&](const QJsonValue &result, const QString &error) { state = result.toObject(); listed = error.isEmpty(); });
    QTRY_VERIFY(listed); QCOMPARE(state["items"].toArray().size(), 0); QCOMPARE(readFile(original), QByteArray("original file"));
    submit->click(); QTRY_VERIFY(visibleConflict(dialog)); visibleConflict(dialog)->findChild<QPushButton *>("cancelConflict")->click();
    QTRY_VERIFY(submit->isEnabled()); QCOMPARE(added.size(), 0); QCOMPARE(source->toPlainText(), url);
    submit->click(); QTRY_VERIFY(visibleConflict(dialog)); visibleConflict(dialog)->close();
    QTRY_VERIFY(submit->isEnabled()); QCOMPARE(added.size(), 0);
    submit->click(); QTRY_VERIFY(visibleConflict(dialog));
    visibleConflict(dialog)->findChild<QLineEdit *>("conflictAlias")->setText("chosen-alias.zip");
    visibleConflict(dialog)->findChild<QPushButton *>("renameConflict")->click();
    QTRY_COMPARE(added.size(), 1); QVERIFY(!dialog.isVisible());
    QCOMPARE(added.at(0).at(0).toJsonObject()["items"].toArray().first().toObject()["name"].toString(), "chosen-alias.zip");
    QCOMPARE(readFile(original), QByteArray("original file")); QCOMPARE(readFile(occupiedAlias), QByteArray("existing alias"));
    // A fresh submission proves the explicit restart button reaches the native worker.
    const QString restartTarget = temporary.filePath("restart.bin"); QVERIFY(writeFile(restartTarget, "replace only after choice"));
    NewDownloadDialog restart(client, temporary.path()); restart.show(); QSignalSpy restarted(&restart, &NewDownloadDialog::added);
    restart.findChild<QPlainTextEdit *>("source")->setPlainText("http://127.0.0.1:1/restart.bin");
    restart.findChild<QPushButton *>("submitDownload")->click(); QTRY_VERIFY(visibleConflict(restart));
    QCOMPARE(readFile(restartTarget), QByteArray("replace only after choice"));
    visibleConflict(restart)->findChild<QPushButton *>("restartConflict")->click();
    QTRY_COMPARE(restarted.size(), 1); QTRY_VERIFY_WITH_TIMEOUT(!QFile::exists(restartTarget), 15000);
}

void UiChecks::duplicateBatchAndRetry()
{
    QTemporaryDir temporary; QVERIFY(temporary.isValid()); BackendClient client; const auto cleanup = stopOnExit(client);
    client.start(qEnvironmentVariable("SD_TEST_BACKEND"), temporary.path()); QTRY_VERIFY(client.running());
    NewDownloadDialog batch(client, temporary.path()); batch.show(); QSignalSpy added(&batch, &NewDownloadDialog::added);
    batch.findChild<QPlainTextEdit *>("source")->setPlainText("http://127.0.0.1:1/a/same.bin\nhttp://127.0.0.1:1/b/same.bin");
    batch.findChild<QPushButton *>("submitDownload")->click(); QTRY_VERIFY(visibleConflict(batch));
    QVERIFY(!visibleConflict(batch)->findChild<QPushButton *>("restartConflict")->isEnabled());
    visibleConflict(batch)->findChild<QPushButton *>("renameConflict")->click();
    QTRY_COMPARE(added.size(), 1); const auto items = added.at(0).at(0).toJsonObject()["items"].toArray();
    QCOMPARE(items.size(), 2); QCOMPARE(items[0].toObject()["name"].toString(), "same.bin"); QCOMPARE(items[1].toObject()["name"].toString(), "same (1).bin");
    NewDownloadDialog occupied(client, temporary.path()); occupied.show();
    occupied.findChild<QPlainTextEdit *>("source")->setPlainText("http://127.0.0.1:1/same.bin");
    occupied.findChild<QPushButton *>("submitDownload")->click(); QTRY_VERIFY(visibleConflict(occupied));
    QVERIFY(!visibleConflict(occupied)->findChild<QPushButton *>("restartConflict")->isEnabled());
    visibleConflict(occupied)->findChild<QPushButton *>("cancelConflict")->click(); QTRY_VERIFY(occupied.findChild<QPushButton *>("submitDownload")->isEnabled()); occupied.close();
    QVERIFY(QDir().mkpath(temporary.filePath("folder.bin")));
    NewDownloadDialog folder(client, temporary.path()); folder.show();
    folder.findChild<QPlainTextEdit *>("source")->setPlainText("http://127.0.0.1:1/folder.bin");
    folder.findChild<QPushButton *>("submitDownload")->click(); QTRY_VERIFY(visibleConflict(folder));
    QVERIFY(!visibleConflict(folder)->findChild<QPushButton *>("restartConflict")->isEnabled());
    // Closing the parent while choosing must cancel without submitting.
    folder.close(); QTRY_VERIFY(!folder.isVisible()); QVERIFY(!visibleConflict(folder)); QVERIFY(QDir(temporary.filePath("folder.bin")).exists());
    QSignalSpy stopped(&client, &BackendClient::stopped); client.stop(); QTRY_VERIFY_WITH_TIMEOUT(!stopped.isEmpty(), 15000);

    QTemporaryDir retryData; QVERIFY(retryData.isValid()); QVERIFY(seedHistory(retryData.path()));
    QVERIFY(writeFile(retryData.filePath(names[0]), "paused existing file")); QVERIFY(writeFile(retryData.filePath(names[2]), "failed existing file"));
    BackendClient retryClient; const auto retryCleanup = stopOnExit(retryClient);
    MainWindow window(retryClient); window.resize(1100, 760); window.show(); retryClient.start(qEnvironmentVariable("SD_TEST_BACKEND"), retryData.path());
    auto *table = window.findChild<QTableView *>("downloadTable"); QTRY_COMPARE(table->model()->rowCount(), 4); table->selectRow(2);
    auto *retry = window.findChild<QPushButton *>("resumeTask"); retry->click(); QTRY_VERIFY(visibleConflict(window)); QVERIFY(!retry->isEnabled());
    visibleConflict(window)->findChild<QPushButton *>("cancelConflict")->click(); QTRY_VERIFY(retry->isEnabled());
    QCOMPARE(table->model()->index(2, 0).data(Qt::UserRole).toJsonObject()["status"].toInt(), 5);
    retry->click(); QTRY_VERIFY(visibleConflict(window));
    visibleConflict(window)->findChild<QLineEdit *>("conflictAlias")->setText("retry-renamed.pdf"); visibleConflict(window)->findChild<QPushButton *>("renameConflict")->click();
    QTRY_COMPARE(table->model()->index(2, 0).data().toString(), "retry-renamed.pdf"); QCOMPARE(readFile(retryData.filePath(names[2])), QByteArray("failed existing file"));
    auto *resumeAll = window.findChild<QPushButton *>("resumeAll"); QTRY_VERIFY(resumeAll->isEnabled()); resumeAll->click(); QTRY_VERIFY(visibleConflict(window));
    QCOMPARE(visibleConflict(window)->findChild<QLineEdit *>("conflictFileName")->text(), names[0]); QVERIFY(!resumeAll->isEnabled());
    QTest::keyClick(visibleConflict(window), Qt::Key_Escape); QTRY_VERIFY(resumeAll->isEnabled());
    QCOMPARE(table->model()->index(0, 0).data(Qt::UserRole).toJsonObject()["status"].toInt(), 3);
    resumeAll->click(); QTRY_VERIFY(visibleConflict(window));
    visibleConflict(window)->findChild<QLineEdit *>("conflictAlias")->setText("resume-all-renamed.zip"); visibleConflict(window)->findChild<QPushButton *>("renameConflict")->click();
    QTRY_COMPARE(table->model()->index(0, 0).data().toString(), "resume-all-renamed.zip");
    QCOMPARE(readFile(retryData.filePath(names[0])), QByteArray("paused existing file"));
    window.close(); QTRY_VERIFY_WITH_TIMEOUT(!window.isVisible(), 15000);
}

void UiChecks::duplicateDownloadDisconnect()
{
    QTemporaryDir temporary; QVERIFY(temporary.isValid()); QVERIFY(writeFile(temporary.filePath("existing.bin"), "keep original"));
    BackendClient client; const auto cleanup = stopOnExit(client);
    client.start(qEnvironmentVariable("SD_TEST_BACKEND"), temporary.path()); QTRY_VERIFY(client.running());
    NewDownloadDialog dialog(client, temporary.path()); dialog.show(); QSignalSpy added(&dialog, &NewDownloadDialog::added);
    dialog.findChild<QPlainTextEdit *>("source")->setPlainText("http://127.0.0.1:1/existing.bin");
    dialog.findChild<QPushButton *>("submitDownload")->click(); QTRY_VERIFY(visibleConflict(dialog));
    client.stop(); QTRY_VERIFY(!visibleConflict(dialog)); QTRY_VERIFY(dialog.findChild<QPushButton *>("submitDownload")->isEnabled());
    QVERIFY(!dialog.findChild<QLabel *>("addError")->text().isEmpty()); QCOMPARE(added.size(), 0);
    QCOMPARE(readFile(temporary.filePath("existing.bin")), QByteArray("keep original")); dialog.close();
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

void UiChecks::copyDownloadValues()
{
    QTemporaryDir temporary; QVERIFY(temporary.isValid()); QVERIFY(seedHistory(temporary.path()));
    const QStringList sources {
        "https://example.invalid/file%20name.zip?token=A%2FB%2B%3D&part=1#fragment",
        "magnet:?xt=urn:btih:" + QString(40, '1') + "&dn=%E4%B8%AD%E6%96%87+name&tr=https%3A%2F%2Ftracker.invalid%2Fa",
        "thunder://QUFodHRwczovL2V4YW1wbGUuaW52YWxpZC9maWxlP3E9JTJGWlo=",
        temporary.filePath(QString::fromUtf8("中文 种子 #100%.torrent"))
    };
    QFile history(temporary.filePath("downloads.json")); QVERIFY(history.open(QIODevice::ReadOnly));
    auto saved = QJsonDocument::fromJson(history.readAll()).object(); history.close(); auto items = saved["Items"].toArray();
    for (int i = 0; i < sources.size(); ++i) {
        auto item = items[i].toObject(); auto request = item["Request"].toObject(); request["Source"] = sources[i];
        item["Request"] = request; items[i] = item;
    }
    saved["Items"] = items; QVERIFY(history.open(QIODevice::WriteOnly | QIODevice::Truncate));
    QVERIFY(history.write(QJsonDocument(saved).toJson()) > 0); history.close();

    // Preserve all formats on the user's clipboard when testing a native backend.
    auto previous = std::make_unique<QMimeData>();
    if (const auto *contents = QApplication::clipboard()->mimeData())
        for (const auto &format : contents->formats()) previous->setData(format, contents->data(format));
    const auto restoreClipboard = qScopeGuard([&previous] { QApplication::clipboard()->setMimeData(previous.release()); });
    QApplication::clipboard()->setText("clipboard sentinel");
    BackendClient client; MainWindow window(client); window.resize(1100, 760); window.show(); const auto cleanup = stopOnExit(client);
    auto *link = window.findChild<QAction *>("copyDownloadLink"); auto *name = window.findChild<QAction *>("copyFileName");
    auto *path = window.findChild<QAction *>("copySavePath"); auto *copy = window.findChild<QPushButton *>("copyLinkButton");
    QVERIFY(link); QVERIFY(name); QVERIFY(path); QVERIFY(copy); QVERIFY(!link->isEnabled()); QVERIFY(!copy->isEnabled());
    client.start(qEnvironmentVariable("SD_TEST_BACKEND"), temporary.path());
    auto *table = window.findChild<QTableView *>("downloadTable"); auto *search = window.findChild<QLineEdit *>("search");
    QTRY_COMPARE(table->model()->rowCount(), 4); QVERIFY(!link->isEnabled());
    link->trigger(); QCOMPARE(QApplication::clipboard()->text(), "clipboard sentinel");
    for (int i = 0; i < sources.size(); ++i) {
        table->selectRow(i); QVERIFY(link->isEnabled()); QVERIFY(copy->isEnabled());
        QCOMPARE(copy->text(), i == 3 ? QString::fromUtf8("复制种子路径") : QString::fromUtf8("复制下载链接"));
        QTest::mouseClick(copy, Qt::LeftButton); QCOMPARE(QApplication::clipboard()->text(), sources[i]);
        QVERIFY(!window.statusBar()->currentMessage().isEmpty());
        name->trigger(); QCOMPARE(QApplication::clipboard()->text(), names[i]);
        path->trigger(); QCOMPARE(QApplication::clipboard()->text(), temporary.path());
        QVERIFY(inside(copy, &window));
    }
    search->setText(names[2]); QTRY_COMPARE(table->model()->rowCount(), 1); table->selectRow(0);
    window.activateWindow(); table->setFocus(); QTRY_VERIFY(table->hasFocus());
    QTest::keyClick(table, Qt::Key_C, Qt::ControlModifier); QCOMPARE(QApplication::clipboard()->text(), sources[2]);
    // Text fields retain normal selection copying while a task remains selected.
    search->setFocus(); search->selectAll(); QTRY_VERIFY(search->hasFocus());
    QTest::keyClick(search, Qt::Key_C, Qt::ControlModifier); QCOMPARE(QApplication::clipboard()->text(), names[2]);
    auto *detailSource = window.findChild<QLineEdit *>("detailSource"); detailSource->setFocus(); detailSource->setSelection(0, 7);
    QTRY_VERIFY(detailSource->hasFocus()); QTest::keyClick(detailSource, Qt::Key_C, Qt::ControlModifier);
    QCOMPARE(QApplication::clipboard()->text(), sources[2].left(7));
    table->clearSelection(); QVERIFY(!link->isEnabled()); QVERIFY(!name->isEnabled()); QVERIFY(!path->isEnabled()); QVERIFY(!copy->isEnabled());
    QApplication::clipboard()->setText("no selection"); link->trigger(); QCOMPARE(QApplication::clipboard()->text(), "no selection");
    table->selectRow(0); window.close(); QVERIFY(!link->isEnabled()); link->trigger();
    QCOMPARE(QApplication::clipboard()->text(), "no selection"); QTRY_VERIFY_WITH_TIMEOUT(!window.isVisible(), 15000);
}

void UiChecks::taskContextMenu()
{
    QTemporaryDir temporary; QVERIFY(temporary.isValid()); QVERIFY(seedHistory(temporary.path()));
    QVERIFY(writeFile(temporary.filePath(names[1]), "never execute this fixture"));
    QVERIFY(writeFile(temporary.filePath(names[2]), "keep this local file"));
    auto previous = std::make_unique<QMimeData>();
    if (const auto *contents = QApplication::clipboard()->mimeData())
        for (const auto &format : contents->formats()) previous->setData(format, contents->data(format));
    const auto restoreClipboard = qScopeGuard([&previous] { QApplication::clipboard()->setMimeData(previous.release()); });
    FileOpenProbe opened; QDesktopServices::setUrlHandler("file", &opened, "record");
    const auto restoreHandler = qScopeGuard([] { QDesktopServices::unsetUrlHandler("file"); });
    BackendClient client; MainWindow window(client); window.resize(1100, 760); window.show(); const auto cleanup = stopOnExit(client);
    client.start(qEnvironmentVariable("SD_TEST_BACKEND"), temporary.path());
    auto *table = window.findChild<QTableView *>("downloadTable"); auto *search = window.findChild<QLineEdit *>("search");
    auto *menu = window.findChild<QMenu *>("taskContextMenu"); QVERIFY(menu);
    auto *open = menu->findChild<QAction *>("menuOpenFile"); auto *resume = menu->findChild<QAction *>("menuResumeTask");
    auto *pause = menu->findChild<QAction *>("menuPauseTask"); auto *remove = menu->findChild<QAction *>("menuRemoveTask");
    auto *copy = window.findChild<QAction *>("copyDownloadLink");
    QVERIFY(open); QVERIFY(resume); QVERIFY(pause); QVERIFY(remove); QVERIFY(menu->actions().contains(copy));
    QTRY_COMPARE(table->model()->rowCount(), 4);
    const auto rowPoint = [table](int row, int column = 0) { return table->visualRect(table->model()->index(row, column)).center(); };
    const auto clickAction = [menu](QAction *action) { QTest::mouseClick(menu, Qt::LeftButton, Qt::NoModifier, menu->actionGeometry(action).center()); };

    // A context event must select its own row, including a non-name column.
    table->selectRow(0); requestTaskMenu(table, rowPoint(1, 4)); QTRY_VERIFY(menu->isVisible());
    QCOMPARE(table->currentIndex().row(), 1); QVERIFY(open->isEnabled()); QVERIFY(!resume->isEnabled()); QVERIFY(!pause->isEnabled());
    QVERIFY(remove->isEnabled()); QVERIFY(inside(window.findChild<QPushButton *>("copyLinkButton"), &window));
    requestTaskMenu(table, rowPoint(1)); QTRY_VERIFY(menu->isVisible());
    auto screenshot = window.grab();
    { QPainter painter(&screenshot); painter.drawPixmap(menu->mapToGlobal(QPoint()) - window.mapToGlobal(QPoint()), menu->grab()); }
    QVERIFY(screenshot.save(screenshots() + "/task-context-menu-1100x760.png"));
    clickAction(open); QTRY_VERIFY(!menu->isVisible()); QCOMPARE(opened.urls.size(), 1);
    QCOMPARE(opened.urls.last(), QUrl::fromLocalFile(temporary.filePath(names[1])));

    requestTaskMenu(table, rowPoint(0, 2)); QTRY_VERIFY(menu->isVisible());
    QVERIFY(!open->isEnabled()); QVERIFY(resume->isEnabled()); QVERIFY(!pause->isEnabled());
    QCOMPARE(resume->text(), QString::fromUtf8("继续下载"));
    // Blank space cannot expose actions for a previously selected task.
    search->setText(names[0]); QTRY_COMPARE(table->model()->rowCount(), 1);
    const QPoint blank = table->viewport()->rect().bottomRight() - QPoint(8, 8); QVERIFY(!table->indexAt(blank).isValid());
    requestTaskMenu(table, blank); QVERIFY(!menu->isVisible());
    search->clear(); QTRY_COMPARE(table->model()->rowCount(), 4);
    table->clearSelection(); window.activateWindow(); table->setFocus(); QTRY_VERIFY(table->hasFocus());
    QTest::keyClick(table, Qt::Key_F10, Qt::ShiftModifier); QVERIFY(!menu->isVisible());
    table->selectRow(2); QTest::keyClick(table, Qt::Key_F10, Qt::ShiftModifier); QTRY_VERIFY(menu->isVisible());
    QCOMPARE(resume->text(), QString::fromUtf8("重试下载")); QVERIFY(resume->isEnabled());
    clickAction(resume); QTRY_VERIFY(visibleConflict(window)); QVERIFY(!resume->isEnabled()); QVERIFY(!remove->isEnabled());
    QCOMPARE(readFile(temporary.filePath(names[2])), QByteArray("keep this local file"));
    visibleConflict(window)->findChild<QPushButton *>("cancelConflict")->click(); QTRY_VERIFY(resume->isEnabled());
    window.activateWindow(); table->setFocus(); QTRY_VERIFY(table->hasFocus());
    QTest::keyClick(table, Qt::Key_F10, Qt::ShiftModifier); QTRY_VERIFY(menu->isVisible());
    QTest::keyClick(menu, Qt::Key_Escape); QTRY_VERIFY(!menu->isVisible());
    table->setFocus(); QTest::keyClick(table, Qt::Key_Menu); QTRY_VERIFY(menu->isVisible());
    table->selectRow(0); QVERIFY(!menu->isVisible());

    search->setText(names[2]); QTRY_COMPARE(table->model()->rowCount(), 1);
    requestTaskMenu(table, rowPoint(0, 3)); QTRY_VERIFY(menu->isVisible()); clickAction(copy);
    QCOMPARE(QApplication::clipboard()->text(), "https://example.invalid/" + names[2]); QVERIFY(!menu->isVisible());
    requestTaskMenu(table, rowPoint(0)); QTRY_VERIFY(menu->isVisible()); search->setText("no matching task");
    QTRY_VERIFY(!menu->isVisible());
    search->setText(names[2]); QTRY_COMPARE(table->model()->rowCount(), 1);
    requestTaskMenu(table, rowPoint(0)); QTRY_VERIFY(menu->isVisible()); clickAction(remove);
    QTRY_VERIFY(visibleRemoval(window));
    visibleRemoval(window)->findChild<QPushButton *>("keepPhysicalFiles")->click();
    QTRY_COMPARE(table->model()->rowCount(), 0); QCOMPARE(readFile(temporary.filePath(names[2])), QByteArray("keep this local file"));
    search->clear(); QTRY_COMPARE(table->model()->rowCount(), 3);
    requestTaskMenu(table, rowPoint(0)); QTRY_VERIFY(menu->isVisible()); window.close(); QVERIFY(!menu->isVisible());
    QTRY_VERIFY_WITH_TIMEOUT(!window.isVisible(), 15000);
}

void UiChecks::removeRecordChoices()
{
    QTemporaryDir temporary; QVERIFY(temporary.isValid()); QVERIFY(seedHistory(temporary.path()));
    const QString target = temporary.filePath(names[0]), completed = temporary.filePath(names[1]);
    const QString partial = temporary.filePath(names[2]);
    QVERIFY(writeFile(target, "keep this download")); QVERIFY(writeFile(target + ".xltd", "keep partial"));
    QVERIFY(writeFile(target + ".xltd.cfg", "keep configuration")); QVERIFY(writeFile(completed, "completed download"));
    QVERIFY(writeFile(partial + ".xltd", "partial download")); QVERIFY(writeFile(partial + ".xltd.cfg", "partial configuration"));
    BackendClient client; MainWindow window(client); window.resize(1100, 760); window.show(); const auto cleanup = stopOnExit(client);
    client.start(qEnvironmentVariable("SD_TEST_BACKEND"), temporary.path());
    auto *table = window.findChild<QTableView *>("downloadTable"); auto *remove = window.findChild<QPushButton *>("removeTask");
    QTRY_COMPARE(table->model()->rowCount(), 4); table->selectRow(0); remove->click();
    // A repeated activation cannot create a second preflight/dialog or remove before a choice.
    remove->click(); QTRY_VERIFY(visibleRemoval(window)); QVERIFY(!remove->isEnabled());
    QCOMPARE(window.findChildren<QMessageBox *>("removeRecordDialog").size(), 1);
    QCOMPARE(visibleRemoval(window)->defaultButton()->objectName(), "keepPhysicalFiles");
    QCOMPARE(table->model()->rowCount(), 4); QCOMPARE(readFile(target), QByteArray("keep this download"));
    QVERIFY(visibleRemoval(window)->grab().save(screenshots() + "/remove-record-choice.png"));
    QTest::keyClick(visibleRemoval(window), Qt::Key_Escape); QTRY_VERIFY(!visibleRemoval(window)); QTRY_VERIFY(remove->isEnabled());
    QCOMPARE(table->model()->rowCount(), 4); QVERIFY(QFile::exists(target + ".xltd.cfg"));

    // A failed physical deletion keeps the record and shows the backend error.
    const auto nativeTarget = QDir::toNativeSeparators(target).toStdWString();
    const HANDLE locked = CreateFileW(nativeTarget.c_str(), GENERIC_READ, 0, nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    QVERIFY(locked != INVALID_HANDLE_VALUE);
    const auto releaseLock = qScopeGuard([locked] { CloseHandle(locked); });
    remove->click(); QTRY_VERIFY(visibleRemoval(window)); visibleRemoval(window)->findChild<QPushButton *>("deletePhysicalFiles")->click();
    QTRY_VERIFY(!window.findChild<QLabel *>("notice")->text().isEmpty()); QTRY_VERIFY(remove->isEnabled());
    QCOMPARE(table->model()->rowCount(), 4);
    remove->click(); QTRY_VERIFY(visibleRemoval(window)); visibleRemoval(window)->findChild<QPushButton *>("keepPhysicalFiles")->click();
    QTRY_COMPARE(table->model()->rowCount(), 3); QVERIFY(QFile::exists(target)); QVERIFY(QFile::exists(target + ".xltd")); QVERIFY(QFile::exists(target + ".xltd.cfg"));

    // Sidecars alone still prompt; the context menu shares the same deletion workflow.
    auto *menu = window.findChild<QMenu *>("taskContextMenu");
    requestTaskMenu(table, table->visualRect(table->model()->index(1, 0)).center()); QTRY_VERIFY(menu->isVisible());
    menu->findChild<QAction *>("menuRemoveTask")->trigger(); menu->close(); QTRY_VERIFY(visibleRemoval(window));
    visibleRemoval(window)->findChild<QPushButton *>("deletePhysicalFiles")->click();
    QTRY_COMPARE(table->model()->rowCount(), 2); QVERIFY(!QFile::exists(partial + ".xltd")); QVERIFY(!QFile::exists(partial + ".xltd.cfg"));
    table->selectRow(0); remove->click(); QTRY_VERIFY(visibleRemoval(window));
    visibleRemoval(window)->findChild<QPushButton *>("deletePhysicalFiles")->click();
    QTRY_COMPARE(table->model()->rowCount(), 1); QVERIFY(!QFile::exists(completed));

    // No physical file means Delete removes directly without a dialog.
    table->selectRow(0); window.activateWindow(); table->setFocus(); QTRY_VERIFY(table->hasFocus()); QTest::keyClick(table, Qt::Key_Delete);
    QTRY_COMPARE(table->model()->rowCount(), 0); QVERIFY(!visibleRemoval(window));
    window.close(); QTRY_VERIFY_WITH_TIMEOUT(!window.isVisible(), 15000);

    QTemporaryDir closingData; QVERIFY(closingData.isValid()); QVERIFY(seedHistory(closingData.path()));
    QVERIFY(writeFile(closingData.filePath(names[0]), "keep on close"));
    BackendClient closingClient; MainWindow closingWindow(closingClient); closingWindow.show(); const auto closingCleanup = stopOnExit(closingClient);
    closingClient.start(qEnvironmentVariable("SD_TEST_BACKEND"), closingData.path());
    auto *closingTable = closingWindow.findChild<QTableView *>("downloadTable"); QTRY_COMPARE(closingTable->model()->rowCount(), 4);
    closingTable->selectRow(0); closingWindow.findChild<QPushButton *>("removeTask")->click(); QTRY_VERIFY(visibleRemoval(closingWindow));
    closingWindow.close(); QTRY_VERIFY_WITH_TIMEOUT(!closingWindow.isVisible(), 15000); QVERIFY(!visibleRemoval(closingWindow));
    QCOMPARE(readFile(closingData.filePath(names[0])), QByteArray("keep on close"));
    QFile history(closingData.filePath("downloads.json")); QVERIFY(history.open(QIODevice::ReadOnly));
    QCOMPARE(QJsonDocument::fromJson(history.readAll()).object()["Items"].toArray().size(), 4);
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
    requestTaskMenu(table, table->visualRect(table->model()->index(0, 0)).center());
    auto *menu = window.findChild<QMenu *>("taskContextMenu"); QTRY_VERIFY(menu->isVisible());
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
    // A menu already open when the service exits must update immediately.
    QVERIFY(menu->isVisible());
    for (const auto *name : {"menuOpenFile", "menuOpenFolder", "menuResumeTask", "menuPauseTask", "menuRemoveTask"})
        QVERIFY2(!menu->findChild<QAction *>(name)->isEnabled(), name);
    auto *copy = window.findChild<QAction *>("copyDownloadLink"); QVERIFY(copy->isEnabled());
    auto previous = std::make_unique<QMimeData>();
    if (const auto *contents = QApplication::clipboard()->mimeData())
        for (const auto &format : contents->formats()) previous->setData(format, contents->data(format));
    const auto restoreClipboard = qScopeGuard([&previous] { QApplication::clipboard()->setMimeData(previous.release()); });
    copy->trigger(); QCOMPARE(QApplication::clipboard()->text(), "https://example.invalid/" + names[0]); menu->close();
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
