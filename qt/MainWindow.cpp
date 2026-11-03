#include "MainWindow.h"
#include "Dialogs.h"
#include <QButtonGroup>
#include <QCloseEvent>
#include <QDesktopServices>
#include <QDir>
#include <QFrame>
#include <QHeaderView>
#include <QHBoxLayout>
#include <QLabel>
#include <QLineEdit>
#include <QPlainTextEdit>
#include <QPushButton>
#include <QShortcut>
#include <QSignalBlocker>
#include <QSpinBox>
#include <QStackedWidget>
#include <QStandardPaths>
#include <QTableView>
#include <QUrl>
#include <QVBoxLayout>

namespace {
QLabel *label(const QString &text, const char *role = nullptr)
{
    auto *value = new QLabel(text); if (role) value->setProperty("role", role); return value;
}
QPushButton *button(const QString &text, const QString &name)
{
    auto *value = new QPushButton(text); value->setObjectName(name); value->setAccessibleName(text); value->setCursor(Qt::PointingHandCursor); return value;
}
QFrame *card() { auto *frame = new QFrame; frame->setProperty("role", "card"); return frame; }
}

MainWindow::MainWindow(BackendClient &backend, QWidget *parent) : QMainWindow(parent), client(backend), model(this), filter(this)
{
    setObjectName("mainWindow"); setWindowTitle(tr("简易下载器 · 下载管理"));
    resize(1440, 900); setMinimumSize(1100, 760);
    defaultDirectory = QStandardPaths::writableLocation(QStandardPaths::DownloadLocation);
    auto *root = new QWidget; auto *outer = new QHBoxLayout(root); outer->setContentsMargins(0, 0, 0, 0); outer->setSpacing(0);
    auto *sidebar = new QWidget; sidebar->setObjectName("sidebar"); sidebar->setFixedWidth(216);
    auto *side = new QVBoxLayout(sidebar); side->setContentsMargins(20, 30, 20, 24); side->setSpacing(8);
    auto *brand = label(tr("简易下载器"), "title"); brand->setStyleSheet("font-size: 22px;"); side->addWidget(brand);
    side->addWidget(label("SIMPLE DOWNLOADER", "muted")); side->addSpacing(38);
    side->addWidget(label(tr("下载管理"), "muted")); side->addSpacing(8);
    auto *group = new QButtonGroup(this); group->setExclusive(true);
    const QStringList categories { tr("全部任务"), tr("正在下载"), tr("等待 / 暂停"), tr("已完成"), tr("下载失败") };
    for (int i = 0; i < categories.size(); ++i) {
        auto *nav = button(categories[i], "category" + QString::number(i)); nav->setProperty("role", "nav"); nav->setCheckable(true);
        group->addButton(nav, i); navigation.append(nav); side->addWidget(nav);
    }
    navigation[0]->setChecked(true);
    connect(group, &QButtonGroup::idClicked, this, [this, categories](int id) { filter.setCategory(id); heading->setText(categories[id]); updateEmpty(); updateSelection(); });
    side->addStretch();
    auto *update = button(tr("检查更新"), "checkUpdates"); update->setProperty("role", "nav"); side->addWidget(update);
    connect(update, &QPushButton::clicked, this, [this] { auto *dialog = new UpdateDialog(client, version, this); dialog->setAttribute(Qt::WA_DeleteOnClose); dialog->open(); });
    side->addWidget(label(tr("本地下载 · 安心管理"), "muted"));
    outer->addWidget(sidebar);
    auto *content = new QWidget; auto *body = new QVBoxLayout(content); body->setContentsMargins(32, 26, 32, 18); body->setSpacing(18);
    auto *header = new QHBoxLayout; auto *title = new QVBoxLayout; title->setSpacing(6);
    heading = label(categories[0], "title"); title->addWidget(heading);
    title->addWidget(label(tr("管理链接与种子下载，随时掌握每个任务的进度。"), "muted")); header->addLayout(title); header->addStretch();
    add = button(tr("＋  新建下载"), "newDownload"); add->setAccessibleName(tr("新建下载")); add->setProperty("role", "primary"); add->setMinimumWidth(150);
    header->addWidget(add); body->addLayout(header);
    connect(add, &QPushButton::clicked, this, &MainWindow::createDownload);
    auto *metrics = new QHBoxLayout; metrics->setSpacing(16);
    for (int i = 0; i < 3; ++i) {
        auto *frame = card(); auto *layout = new QVBoxLayout(frame); layout->setContentsMargins(22, 16, 22, 16); layout->setSpacing(6);
        layout->addWidget(label(QStringList{tr("总下载速度"), tr("正在下载"), tr("已完成任务")}[i], "muted"));
        auto *value = label(i == 0 ? "0 B/s" : "0", "metric"); layout->addWidget(value);
        if (i == 0) speedValue = value; else if (i == 1) runningValue = value; else doneValue = value;
        metrics->addWidget(frame);
    }
    body->addLayout(metrics);
    auto *toolbar = new QHBoxLayout; toolbar->setSpacing(10);
    search = new QLineEdit; search->setObjectName("search"); search->setAccessibleName(tr("搜索下载任务")); search->setPlaceholderText(tr("搜索文件名或来源   Ctrl+F")); search->setClearButtonEnabled(true); search->setMinimumWidth(240);
    toolbar->addWidget(search, 1);
    pauseAll = button(tr("全部暂停"), "pauseAll"); resumeAll = button(tr("全部继续"), "resumeAll"); clear = button(tr("清理已完成"), "clearCompleted");
    toolbar->addWidget(pauseAll); toolbar->addWidget(resumeAll); toolbar->addWidget(clear); toolbar->addSpacing(6);
    auto *parallelLabel = label(tr("同时下载"), "muted"); toolbar->addWidget(parallelLabel);
    parallel = new QSpinBox; parallel->setObjectName("parallel"); parallel->setAccessibleName(tr("同时下载任务数")); parallel->setRange(1, 8); parallel->setValue(3); parallel->setFixedWidth(72); parallelLabel->setBuddy(parallel); toolbar->addWidget(parallel);
    body->addLayout(toolbar);
    connect(search, &QLineEdit::textChanged, this, [this](const QString &text) { filter.setSearch(text); updateEmpty(); updateSelection(); });
    connect(pauseAll, &QPushButton::clicked, this, [this] { command("pauseAll"); });
    connect(resumeAll, &QPushButton::clicked, this, [this] { command("resumeAll"); });
    connect(clear, &QPushButton::clicked, this, [this] { command("clearCompleted"); });
    connect(parallel, &QSpinBox::valueChanged, this, [this](int value) {
        parallel->setEnabled(false);
        client.call("downloads.parallel", {value}, this, [this](const QJsonValue &result, const QString &error) {
            parallel->setEnabled(available); if (!error.isEmpty()) { showError(error); refresh(); } else applyState(result.toObject());
        });
    });
    auto *listCard = card(); auto *listLayout = new QVBoxLayout(listCard); listLayout->setContentsMargins(0, 0, 0, 0); listLayout->setSpacing(0);
    filter.setSourceModel(&model); filter.setDynamicSortFilter(true);
    table = new QTableView; table->setObjectName("downloadTable"); table->setAccessibleName(tr("下载任务列表")); table->setModel(&filter);
    table->setSelectionBehavior(QAbstractItemView::SelectRows); table->setSelectionMode(QAbstractItemView::SingleSelection); table->setEditTriggers(QAbstractItemView::NoEditTriggers);
    table->setShowGrid(false); table->setAlternatingRowColors(false); table->setWordWrap(false); table->setHorizontalScrollBarPolicy(Qt::ScrollBarAlwaysOff);
    table->verticalHeader()->hide(); table->verticalHeader()->setDefaultSectionSize(62);
    auto *tableHeader = table->horizontalHeader(); tableHeader->setDefaultAlignment(Qt::AlignLeft | Qt::AlignVCenter); tableHeader->setHighlightSections(false);
    tableHeader->setSectionResizeMode(0, QHeaderView::Stretch);
    for (int i = 1; i < 5; ++i) tableHeader->setSectionResizeMode(i, QHeaderView::Fixed);
    table->setColumnWidth(1, 108); table->setColumnWidth(2, 180); table->setColumnWidth(3, 130); table->setColumnWidth(4, 210);
    table->setItemDelegateForColumn(2, new ProgressDelegate(table));
    stack = new QStackedWidget; stack->addWidget(table);
    auto *empty = new QWidget; auto *emptyLayout = new QVBoxLayout(empty); emptyLayout->addStretch();
    auto *emptyTitle = label(tr("暂时没有下载任务")); emptyTitle->setStyleSheet("font-size: 21px; font-weight: 600;"); emptyTitle->setAlignment(Qt::AlignCenter);
    auto *hint = label(tr("添加链接或种子文件开始下载，也可以调整分类和搜索条件。"), "muted"); hint->setAlignment(Qt::AlignCenter);
    emptyLayout->addWidget(emptyTitle); emptyLayout->addWidget(hint); emptyLayout->addStretch(); stack->addWidget(empty);
    listLayout->addWidget(stack, 1); body->addWidget(listCard, 1);
    summary = label(tr("正在连接下载服务…"), "muted"); body->addWidget(summary);
    auto *detailCard = card(); detailCard->setMinimumHeight(210); auto *detailLayout = new QVBoxLayout(detailCard); detailLayout->setContentsMargins(22, 16, 22, 16); detailLayout->setSpacing(10);
    auto *detailHeader = new QHBoxLayout; detailTitle = label(tr("任务详情")); detailTitle->setStyleSheet("font-weight: 600;"); detailHeader->addWidget(detailTitle, 1);
    pause = button(tr("暂停任务"), "pauseTask"); resume = button(tr("继续下载"), "resumeTask"); folder = button(tr("打开目录"), "openFolder"); remove = button(tr("移除记录"), "removeTask");
    detailHeader->addWidget(pause); detailHeader->addWidget(resume); detailHeader->addWidget(folder); detailHeader->addWidget(remove); detailLayout->addLayout(detailHeader);
    details = new QPlainTextEdit; details->setObjectName("taskDetails"); details->setAccessibleName(tr("任务详情")); details->setProperty("role", "details"); details->setReadOnly(true); details->setMinimumHeight(112);
    detailLayout->addWidget(details); body->addWidget(detailCard);
    connect(pause, &QPushButton::clicked, this, [this] { command("pause", selected()["id"].toString()); });
    connect(resume, &QPushButton::clicked, this, [this] { command("resume", selected()["id"].toString()); });
    connect(remove, &QPushButton::clicked, this, [this] { command("remove", selected()["id"].toString()); });
    connect(folder, &QPushButton::clicked, this, &MainWindow::openDirectory);
    connect(table->selectionModel(), &QItemSelectionModel::selectionChanged, this, &MainWindow::updateSelection);
    auto *bottom = new QHBoxLayout; notice = label("", "error"); notice->setObjectName("notice"); notice->setWordWrap(true); notice->setTextFormat(Qt::PlainText); notice->setMinimumHeight(22); bottom->addWidget(notice, 1);
    footer = label(tr("正在连接…"), "muted"); bottom->addWidget(footer); body->addLayout(bottom);
    outer->addWidget(content, 1); setCentralWidget(root);
    auto *newKey = new QShortcut(QKeySequence("Ctrl+N"), this); connect(newKey, &QShortcut::activated, this, &MainWindow::createDownload);
    auto *searchKey = new QShortcut(QKeySequence("Ctrl+F"), this); connect(searchKey, &QShortcut::activated, this, [this] { search->setFocus(); search->selectAll(); });
    auto *deleteKey = new QShortcut(QKeySequence::Delete, table); deleteKey->setContext(Qt::WidgetShortcut);
    connect(deleteKey, &QShortcut::activated, this, [this] { if (remove->isEnabled()) command("remove", selected()["id"].toString()); });
    connect(&client, &BackendClient::ready, this, &MainWindow::refresh);
    connect(&client, &BackendClient::failed, this, [this](const QString &message) { available = false; poll.stop(); showError(message); updateSelection(); add->setEnabled(false); parallel->setEnabled(false); });
    connect(&client, &BackendClient::stopped, this, [this] {
        // A missing/already exited backend stops synchronously inside closeEvent.
        // Defer the final close so QWidget does not discard a recursive close request.
        if (closing) QTimer::singleShot(0, this, [this] { shutdownComplete = true; close(); });
    });
    poll.setInterval(350); connect(&poll, &QTimer::timeout, this, &MainWindow::refresh); poll.start();
    add->setEnabled(false); parallel->setEnabled(false); updateEmpty(); updateSelection();
    if (client.running()) refresh();
}

void MainWindow::refresh()
{
    if (fetching || closing || !client.running()) return;
    fetching = true;
    client.call("downloads.list", {}, this, [this](const QJsonValue &result, const QString &error) {
        fetching = false;
        if (!error.isEmpty()) showError(error); else { available = true; add->setEnabled(true); parallel->setEnabled(true); applyState(result.toObject()); }
    });
}

void MainWindow::applyState(const QJsonObject &state)
{
    const QString id = selected()["id"].toString(); model.update(state["items"].toArray());
    if (!id.isEmpty()) for (int row = 0; row < filter.rowCount(); ++row)
        if (filter.index(row, 0).data(Qt::UserRole).toJsonObject()["id"].toString() == id) { table->selectRow(row); break; }
    const QSignalBlocker blocker(parallel); parallel->setValue(state["maxParallel"].toInt(3));
    if (defaultDirectory.isEmpty() || version.isEmpty()) defaultDirectory = state["defaultDirectory"].toString(defaultDirectory);
    version = state["version"].toString();
    int active = 0, done = 0, pending = 0, failed = 0; double speed = 0;
    for (const auto &value : model.items()) {
        const auto item = value.toObject(); const int status = item["status"].toInt();
        active += status == 1 || status == 2; done += status == 4; pending += status == 0 || status == 3; failed += status == 5;
        speed += item["progress"].toObject()["speed"].toDouble();
    }
    speedValue->setText(bytes(speed) + "/s"); runningValue->setText(QString::number(active)); doneValue->setText(QString::number(done));
    const QList<int> counts { model.rowCount(), active, pending, done, failed };
    const QStringList names { tr("全部任务"), tr("正在下载"), tr("等待 / 暂停"), tr("已完成"), tr("下载失败") };
    for (int i = 0; i < navigation.size(); ++i) navigation[i]->setText(names[i] + "   " + QString::number(counts[i]));
    pauseAll->setEnabled(available && active + pending > 0); resumeAll->setEnabled(available && pending + failed > 0); clear->setEnabled(available && done > 0);
    footer->setText("v" + version + tr("  ·  迅雷引擎就绪"));
    if (!state["warning"].toString().isEmpty()) showError(state["warning"].toString());
    updateEmpty(); updateSelection();
}

QJsonObject MainWindow::selected() const
{
    return table->selectionModel()->hasSelection() ? table->currentIndex().data(Qt::UserRole).toJsonObject() : QJsonObject();
}

void MainWindow::updateEmpty()
{
    stack->setCurrentIndex(filter.rowCount() == 0 ? 1 : 0);
    if (available) summary->setText(tr("显示 %1 个任务，共 %2 个  ·  移除记录会保留本地文件").arg(filter.rowCount()).arg(model.rowCount()));
}

void MainWindow::updateSelection()
{
    const auto item = selected(); const bool has = !item.isEmpty() && available; const int status = item["status"].toInt(-1);
    pause->setEnabled(has && (status == 0 || status == 1)); resume->setEnabled(has && (status == 3 || status == 5));
    resume->setText(status == 5 ? tr("重试下载") : tr("继续下载")); remove->setEnabled(has && status != 1 && status != 2); folder->setEnabled(has);
    if (!available) { pauseAll->setEnabled(false); resumeAll->setEnabled(false); clear->setEnabled(false); }
    if (!has) { detailTitle->setText(tr("任务详情")); details->setPlainText(tr("选中一个任务，查看保存位置、连接与传输信息。")); return; }
    detailTitle->setText(tr("任务详情 · ") + item["statusText"].toString());
    const auto p = item["progress"].toObject();
    const QString text = tr("文件：%1\n保存位置：%2\n来源：%3\n%4  ·  连接 %5  ·  本次 P2P 接收 %6  ·  P2P 速度 %7/s  ·  其他来源 %8%9")
        .arg(item["name"].toString(), item["directory"].toString(), item["source"].toString(), p["stage"].toString())
        .arg(p["peers"].toInt()).arg(p["p2PBytes"].isNull() ? tr("等待统计") : bytes(p["p2PBytes"].toDouble()), bytes(p["p2PSpeed"].toDouble()),
            p["otherBytes"].isNull() ? tr("等待统计") : bytes(p["otherBytes"].toDouble()), item["error"].toString().isEmpty() ? "" : tr("\n失败原因：") + item["error"].toString());
    if (details->toPlainText() != text) details->setPlainText(text);
}

void MainWindow::command(const QString &action, const QString &id)
{
    if (!available) return;
    client.call("downloads.command", {action, id}, this, [this](const QJsonValue &result, const QString &error) {
        if (!error.isEmpty()) showError(error); else { notice->clear(); applyState(result.toObject()); }
    });
}

void MainWindow::createDownload()
{
    if (!available || closing) return;
    auto *dialog = new NewDownloadDialog(client, defaultDirectory, this); dialog->setAttribute(Qt::WA_DeleteOnClose);
    connect(dialog, &NewDownloadDialog::added, this, [this](const QJsonObject &state, const QString &directory) { defaultDirectory = directory; notice->clear(); applyState(state); });
    dialog->open();
}

void MainWindow::openDirectory()
{
    const QString path = selected()["directory"].toString();
    if (!QDir(path).exists()) { showError(tr("保存目录尚未创建，下载开始后可打开。")); return; }
    if (!QDesktopServices::openUrl(QUrl::fromLocalFile(path))) showError(tr("无法打开保存目录，请在任务详情中复制路径。"));
}

void MainWindow::showError(const QString &message) { notice->setText(message); }

void MainWindow::closeEvent(QCloseEvent *event)
{
    if (shutdownComplete) { event->accept(); return; }
    event->ignore();
    if (closing) return;
    closing = true; poll.stop(); setEnabled(false); setWindowTitle(tr("正在暂停任务并保存下载列表…")); client.stop();
}
