#include "MainWindow.h"
#include "Dialogs.h"
#include "FileManager.h"
#include <QAction>
#include <QApplication>
#include <QButtonGroup>
#include <QClipboard>
#include <QCloseEvent>
#include <QContextMenuEvent>
#include <QDesktopServices>
#include <QDir>
#include <QFileInfo>
#include <QFormLayout>
#include <QFrame>
#include <QHeaderView>
#include <QHBoxLayout>
#include <QLabel>
#include <QLineEdit>
#include <QMenu>
#include <QMessageBox>
#include <QPlainTextEdit>
#include <QPushButton>
#include <QShortcut>
#include <QSignalBlocker>
#include <QSpinBox>
#include <QStackedWidget>
#include <QStandardPaths>
#include <QStatusBar>
#include <QTableView>
#include <QToolButton>
#include <QUrl>
#include <QVBoxLayout>

namespace {
QLabel *label(const QString &text, const char *role = nullptr)
{
    auto *value = new QLabel(text); value->setTextFormat(Qt::PlainText);
    if (role) value->setProperty("role", role);
    return value;
}
QPushButton *button(const QString &text, const QString &name)
{
    auto *value = new QPushButton(text); value->setObjectName(name); value->setAccessibleName(text); value->setCursor(Qt::PointingHandCursor); return value;
}
QFrame *card() { auto *frame = new QFrame; frame->setProperty("role", "card"); return frame; }
QLineEdit *detailField(const QString &name, const QString &accessible)
{
    auto *value = new QLineEdit; value->setObjectName(name); value->setAccessibleName(accessible);
    value->setReadOnly(true); value->setProperty("role", "detailValue"); value->setMinimumWidth(0); value->setMinimumHeight(26);
    return value;
}
void setDetail(QLineEdit *field, const QString &text)
{
    if (field->text() == text) return;
    field->setText(text); field->setCursorPosition(0); field->setToolTip(text);
}
}

MainWindow::MainWindow(BackendClient &backend, QWidget *parent) : QMainWindow(parent), client(backend), model(this), filter(this)
{
    setObjectName("mainWindow"); setWindowTitle(tr("简易下载器 · 下载管理"));
    resize(1440, 900); setMinimumSize(1100, 760);
    defaultDirectory = QStandardPaths::writableLocation(QStandardPaths::DownloadLocation);
    auto *root = new QWidget; auto *outer = new QHBoxLayout(root); outer->setContentsMargins(0, 0, 0, 0); outer->setSpacing(0);
    auto *sidebar = new QWidget; sidebar->setObjectName("sidebar"); sidebar->setFixedWidth(200);
    auto *side = new QVBoxLayout(sidebar); side->setContentsMargins(16, 28, 16, 20); side->setSpacing(8);
    auto *brand = label(tr("简易下载器"), "title"); brand->setStyleSheet("font-size: 22px;"); side->addWidget(brand);
    side->addWidget(label("SIMPLE DOWNLOADER", "muted")); side->addSpacing(28);
    side->addWidget(label(tr("下载管理"), "muted")); side->addSpacing(4);
    auto *group = new QButtonGroup(this); group->setExclusive(true);
    const QStringList categories { tr("全部任务"), tr("正在下载"), tr("等待 / 暂停"), tr("已完成"), tr("下载失败") };
    for (int i = 0; i < categories.size(); ++i) {
        auto *nav = button(categories[i], "category" + QString::number(i)); nav->setProperty("role", "nav"); nav->setCheckable(true);
        group->addButton(nav, i); navigation.append(nav); side->addWidget(nav);
    }
    navigation[0]->setChecked(true);
    connect(group, &QButtonGroup::idClicked, this, [this, categories](int id) {
        currentCategory = id; filter.setCategory(id); heading->setText(categories[id]); updateEmpty(); updateSelection();
    });
    side->addStretch();
    auto *update = button(tr("检查更新"), "checkUpdates"); update->setProperty("role", "nav"); side->addWidget(update);
    connect(update, &QPushButton::clicked, this, [this] { auto *dialog = new UpdateDialog(client, version, this); dialog->setAttribute(Qt::WA_DeleteOnClose); dialog->open(); });
    side->addWidget(label(tr("本地下载 · 文件由你掌握"), "muted"));
    outer->addWidget(sidebar);
    auto *content = new QWidget; auto *body = new QVBoxLayout(content); body->setContentsMargins(24, 24, 24, 16); body->setSpacing(8);
    auto *header = new QHBoxLayout; auto *title = new QVBoxLayout; title->setSpacing(4);
    heading = label(categories[0], "title"); title->addWidget(heading);
    title->addWidget(label(tr("添加来源、查看进度，双击已完成任务打开文件。"), "muted")); header->addLayout(title); header->addStretch();
    add = button(tr("新建下载"), "newDownload"); add->setProperty("role", "primary"); add->setMinimumWidth(136); add->setToolTip(tr("新建下载  Ctrl+N"));
    header->addWidget(add); body->addLayout(header);
    connect(add, &QPushButton::clicked, this, &MainWindow::createDownload);
    auto *overview = card(); overview->setObjectName("overview"); auto *metrics = new QHBoxLayout(overview); metrics->setContentsMargins(20, 8, 20, 8); metrics->setSpacing(24);
    for (int i = 0; i < 4; ++i) {
        auto *column = new QVBoxLayout; column->setSpacing(2);
        column->addWidget(label(QStringList{tr("总下载速度"), tr("正在下载"), tr("已完成"), tr("下载失败")}[i], "muted"));
        auto *value = label("—", i == 3 ? "errorMetric" : "metric"); value->setObjectName(QStringList{"speedValue", "runningValue", "doneValue", "failedValue"}[i]); column->addWidget(value);
        if (i == 0) speedValue = value; else if (i == 1) runningValue = value; else if (i == 2) doneValue = value; else failedValue = value;
        metrics->addLayout(column, 1);
    }
    body->addWidget(overview);
    auto *locator = new QHBoxLayout; locator->setSpacing(16);
    search = new QLineEdit; search->setObjectName("search"); search->setAccessibleName(tr("搜索下载任务")); search->setPlaceholderText(tr("搜索文件名或来源  Ctrl+F")); search->setClearButtonEnabled(true); search->setMinimumWidth(220);
    locator->addWidget(search, 1);
    summary = label(tr("正在连接下载服务…"), "muted"); summary->setObjectName("taskSummary"); locator->addWidget(summary); body->addLayout(locator);
    connect(search, &QLineEdit::textChanged, this, [this](const QString &text) { filter.setSearch(text); updateEmpty(); updateSelection(); });
    auto *toolbar = new QHBoxLayout; toolbar->setSpacing(8);
    auto *scope = label(tr("全部任务"), "muted"); scope->setToolTip(tr("下列操作作用于全部任务，不受分类和搜索条件影响。")); toolbar->addWidget(scope); toolbar->addSpacing(4);
    pauseAll = button(tr("全部暂停"), "pauseAll"); resumeAll = button(tr("全部继续"), "resumeAll"); clear = button(tr("清理已完成"), "clearCompleted");
    pauseAll->setToolTip(tr("暂停全部可暂停任务，包括当前筛选条件以外的任务。"));
    resumeAll->setToolTip(tr("继续全部暂停和失败任务，不受当前筛选条件影响。"));
    clear->setToolTip(tr("移除全部已完成任务的记录，保留本地文件。"));
    toolbar->addWidget(pauseAll); toolbar->addWidget(resumeAll); toolbar->addWidget(clear); toolbar->addStretch();
    auto *parallelLabel = label(tr("同时下载"), "muted"); toolbar->addWidget(parallelLabel);
    parallel = new QSpinBox; parallel->setObjectName("parallel"); parallel->setAccessibleName(tr("同时下载任务数")); parallel->setRange(1, 8); parallel->setValue(3); parallel->setFixedWidth(72); parallelLabel->setBuddy(parallel);
    parallel->setToolTip(tr("最多同时运行 1–8 个任务，超出时自动排队。降低上限不会中断已有下载。")); toolbar->addWidget(parallel);
    body->addLayout(toolbar);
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
    table->setToolTip(tr("双击已完成任务或按 Enter 打开文件；右键查看更多操作，Ctrl+C 复制下载链接。"));
    table->installEventFilter(this); table->viewport()->installEventFilter(this);
    connect(table, &QTableView::doubleClicked, this, [this](const QModelIndex &index) { openDownloadedFile(index.data(Qt::UserRole).toJsonObject()); });
    table->setSelectionBehavior(QAbstractItemView::SelectRows); table->setSelectionMode(QAbstractItemView::SingleSelection); table->setEditTriggers(QAbstractItemView::NoEditTriggers);
    table->setShowGrid(false); table->setAlternatingRowColors(false); table->setWordWrap(false); table->setHorizontalScrollBarPolicy(Qt::ScrollBarAlwaysOff); table->setMinimumHeight(180);
    table->verticalHeader()->hide(); table->verticalHeader()->setDefaultSectionSize(56);
    auto *tableHeader = table->horizontalHeader(); tableHeader->setDefaultAlignment(Qt::AlignLeft | Qt::AlignVCenter); tableHeader->setHighlightSections(false);
    tableHeader->setSectionResizeMode(0, QHeaderView::Stretch);
    for (int i = 1; i < 5; ++i) tableHeader->setSectionResizeMode(i, QHeaderView::Fixed);
    table->setColumnWidth(1, 96); table->setColumnWidth(2, 144); table->setColumnWidth(3, 108); table->setColumnWidth(4, 196);
    table->setItemDelegateForColumn(2, new ProgressDelegate(table));
    copyLinkAction = new QAction(tr("复制下载链接"), this); copyLinkAction->setObjectName("copyDownloadLink");
    copyNameAction = new QAction(tr("复制文件名"), this); copyNameAction->setObjectName("copyFileName");
    copyPathAction = new QAction(tr("复制保存路径"), this); copyPathAction->setObjectName("copySavePath");
    copyLinkAction->setShortcut(QKeySequence::Copy); copyLinkAction->setShortcutContext(Qt::WidgetShortcut);
    table->addAction(copyLinkAction); table->addAction(copyNameAction); table->addAction(copyPathAction);
    connect(copyLinkAction, &QAction::triggered, this, [this] { copyTaskValue("source", tr("已复制下载来源。")); });
    connect(copyNameAction, &QAction::triggered, this, [this] { copyTaskValue("name", tr("已复制文件名。")); });
    connect(copyPathAction, &QAction::triggered, this, [this] { copyTaskValue("directory", tr("已复制保存路径。")); });
    stack = new QStackedWidget; stack->setObjectName("taskStack"); stack->addWidget(table);
    auto *empty = new QWidget; auto *emptyLayout = new QVBoxLayout(empty); emptyLayout->setContentsMargins(16, 16, 16, 16); emptyLayout->setSpacing(8); emptyLayout->addStretch();
    emptyTitle = label("", "emptyTitle"); emptyTitle->setObjectName("emptyTitle"); emptyTitle->setAlignment(Qt::AlignCenter);
    emptyHint = label("", "muted"); emptyHint->setObjectName("emptyHint"); emptyHint->setAlignment(Qt::AlignCenter); emptyHint->setWordWrap(true);
    emptyLayout->addWidget(emptyTitle); emptyLayout->addWidget(emptyHint);
    auto *emptyActions = new QHBoxLayout; emptyActions->addStretch(); emptyAction = button("", "emptyAction"); emptySecondary = button(tr("查看全部任务"), "emptySecondary"); emptyActions->addWidget(emptyAction); emptyActions->addWidget(emptySecondary); emptyActions->addStretch(); emptyLayout->addLayout(emptyActions); emptyLayout->addStretch(); stack->addWidget(empty);
    connect(emptyAction, &QPushButton::clicked, this, [this] {
        if (!available) return;
        if (model.rowCount() == 0) createDownload();
        else if (!search->text().trimmed().isEmpty()) search->clear();
        else navigation[0]->click();
    });
    connect(emptySecondary, &QPushButton::clicked, this, [this] { search->clear(); navigation[0]->click(); });
    listLayout->addWidget(stack, 1); body->addWidget(listCard, 1);
    auto *recordHint = label(tr("移除记录时可选择删除本地文件；清理已完成保留本地文件。"), "muted"); body->addWidget(recordHint);
    auto *detailCard = card(); detailCard->setObjectName("detailCard"); auto *detailLayout = new QVBoxLayout(detailCard); detailLayout->setContentsMargins(16, 12, 16, 12); detailLayout->setSpacing(8);
    auto *detailHeader = new QHBoxLayout; detailHeader->setSpacing(8); detailTitle = label(tr("任务详情")); detailTitle->setStyleSheet("font-weight: 600;"); detailHeader->addWidget(detailTitle, 1);
    pause = button(tr("暂停任务"), "pauseTask"); resume = button(tr("继续下载"), "resumeTask"); folder = button(tr("打开目录"), "openFolder"); remove = button(tr("移除记录"), "removeTask");
    copyLink = button(copyLinkAction->text(), "copyLinkButton");
    copyLink->setToolTip(tr("复制原始下载链接；本地种子任务复制种子文件路径。任务列表中可按 Ctrl+C。"));
    connect(copyLink, &QPushButton::clicked, copyLinkAction, &QAction::trigger);
    connect(copyLinkAction, &QAction::changed, this, [this] {
        copyLink->setText(copyLinkAction->text()); copyLink->setAccessibleName(copyLinkAction->text()); copyLink->setEnabled(copyLinkAction->isEnabled());
    });
    remove->setToolTip(tr("移除所选任务的记录；存在下载文件或续传文件时，可选择一并删除。"));
    detailHeader->addWidget(pause); detailHeader->addWidget(resume); detailHeader->addWidget(folder); detailHeader->addWidget(copyLink); detailHeader->addWidget(remove); detailLayout->addLayout(detailHeader);
    selectionHint = label(tr("选中一个任务，查看文件位置、来源和可用操作。"), "muted"); selectionHint->setObjectName("selectionHint"); detailLayout->addWidget(selectionHint);
    detailBody = new QWidget; detailBody->setObjectName("detailBody"); auto *detailBodyLayout = new QVBoxLayout(detailBody); detailBodyLayout->setContentsMargins(0, 0, 0, 0); detailBodyLayout->setSpacing(4);
    errorRow = new QWidget; auto *errorLayout = new QHBoxLayout(errorRow); errorLayout->setContentsMargins(0, 0, 0, 0); errorLayout->addWidget(label(tr("失败原因"), "error"));
    detailError = detailField("detailError", tr("失败原因")); detailError->setProperty("role", "errorValue"); errorLayout->addWidget(detailError, 1); detailBodyLayout->addWidget(errorRow);
    auto *fields = new QFormLayout; fields->setContentsMargins(0, 0, 0, 0); fields->setVerticalSpacing(2); fields->setHorizontalSpacing(12);
    detailName = detailField("detailName", tr("文件名称")); detailDirectory = detailField("detailDirectory", tr("保存位置")); detailSource = detailField("detailSource", tr("下载来源"));
    fields->addRow(tr("文件名称"), detailName); fields->addRow(tr("保存位置"), detailDirectory); fields->addRow(tr("下载来源"), detailSource); detailBodyLayout->addLayout(fields);
    transferToggle = new QToolButton; transferToggle->setObjectName("transferToggle"); transferToggle->setText(tr("传输信息")); transferToggle->setAccessibleName(tr("展开或收起传输信息")); transferToggle->setCheckable(true); transferToggle->setArrowType(Qt::RightArrow); transferToggle->setToolButtonStyle(Qt::ToolButtonTextBesideIcon); transferToggle->setCursor(Qt::PointingHandCursor); detailBodyLayout->addWidget(transferToggle, 0, Qt::AlignLeft);
    details = new QPlainTextEdit; details->setObjectName("taskDetails"); details->setAccessibleName(tr("传输信息")); details->setProperty("role", "details"); details->setReadOnly(true); details->setFixedHeight(66); details->hide(); detailBodyLayout->addWidget(details);
    connect(transferToggle, &QToolButton::toggled, this, [this](bool expanded) { transferToggle->setArrowType(expanded ? Qt::DownArrow : Qt::RightArrow); details->setVisible(expanded); });
    detailLayout->addWidget(detailBody); body->addWidget(detailCard);
    connect(pause, &QPushButton::clicked, this, [this] { command("pause", selected()["id"].toString()); });
    connect(resume, &QPushButton::clicked, this, [this] { command("resume", selected()["id"].toString()); });
    connect(remove, &QPushButton::clicked, this, [this] { command("remove", selected()["id"].toString()); });
    connect(folder, &QPushButton::clicked, this, &MainWindow::openDirectory);
    taskMenu = new QMenu(this); taskMenu->setObjectName("taskContextMenu"); taskMenu->setAccessibleName(tr("任务操作")); taskMenu->setToolTipsVisible(true);
    openFileAction = taskMenu->addAction(tr("打开文件")); openFileAction->setObjectName("menuOpenFile");
    connect(openFileAction, &QAction::triggered, this, [this] { openDownloadedFile(selected()); });
    const auto addMenuButton = [this](QPushButton *source, const QString &name) {
        auto *action = taskMenu->addAction(source->text()); action->setObjectName(name); action->setToolTip(source->toolTip());
        connect(action, &QAction::triggered, source, &QPushButton::click); menuButtons.append({action, source});
    };
    addMenuButton(folder, "menuOpenFolder"); taskMenu->addSeparator();
    addMenuButton(resume, "menuResumeTask"); addMenuButton(pause, "menuPauseTask"); taskMenu->addSeparator();
    taskMenu->addAction(copyLinkAction); taskMenu->addAction(copyNameAction); taskMenu->addAction(copyPathAction); taskMenu->addSeparator();
    addMenuButton(remove, "menuRemoveTask");
    connect(taskMenu, &QMenu::aboutToHide, this, [this] { menuTaskId.clear(); });
    connect(table->selectionModel(), &QItemSelectionModel::selectionChanged, this, &MainWindow::updateSelection);
    auto *bottom = new QHBoxLayout; notice = label("", "error"); notice->setObjectName("notice"); notice->setWordWrap(true); notice->setMinimumHeight(20); bottom->addWidget(notice, 1);
    footer = label(tr("正在连接下载服务…"), "muted"); footer->setObjectName("serviceStatus"); bottom->addWidget(footer); body->addLayout(bottom);
    outer->addWidget(content, 1); setCentralWidget(root);
    statusBar()->setAccessibleName(tr("操作反馈")); statusBar()->setSizeGripEnabled(false);
    auto *newKey = new QShortcut(QKeySequence("Ctrl+N"), this); connect(newKey, &QShortcut::activated, this, &MainWindow::createDownload);
    auto *searchKey = new QShortcut(QKeySequence("Ctrl+F"), this); connect(searchKey, &QShortcut::activated, this, [this] { search->setFocus(); search->selectAll(); });
    auto *deleteKey = new QShortcut(QKeySequence::Delete, table); deleteKey->setContext(Qt::WidgetShortcut);
    connect(deleteKey, &QShortcut::activated, this, [this] { if (remove->isEnabled()) command("remove", selected()["id"].toString()); });
    for (const auto key : { QKeySequence(Qt::SHIFT | Qt::Key_F10), QKeySequence(Qt::Key_Menu) }) {
        auto *menuKey = new QShortcut(key, table); menuKey->setContext(Qt::WidgetShortcut);
        connect(menuKey, &QShortcut::activated, this, [this] { showTaskMenu({}, true); });
    }
    for (const auto key : { Qt::Key_Return, Qt::Key_Enter }) {
        auto *openKey = new QShortcut(QKeySequence(key), table); openKey->setContext(Qt::WidgetShortcut);
        connect(openKey, &QShortcut::activated, this, [this] { openDownloadedFile(selected()); });
    }
    connect(&client, &BackendClient::ready, this, &MainWindow::refresh);
    connect(&client, &BackendClient::failed, this, [this](const QString &message) {
        available = false; serviceFailed = true; poll.stop(); showError(message);
        if (removalDialog) removalDialog->reject();
        footer->setText(tr("下载服务不可用")); speedValue->setText("—"); runningValue->setText("—"); doneValue->setText("—"); failedValue->setText("—");
        updateEmpty(); updateSelection(); add->setEnabled(false); parallel->setEnabled(false);
    });
    connect(&client, &BackendClient::stopped, this, [this] {
        // Defer the final close: an already exited backend stops inside closeEvent.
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
        if (!error.isEmpty()) showError(error);
        else { available = true; serviceFailed = false; add->setEnabled(true); parallel->setEnabled(true); applyState(result.toObject()); }
    });
}

void MainWindow::applyState(const QJsonObject &state)
{
    const QString id = selected()["id"].toString(); model.update(state["items"].toArray());
    if (!id.isEmpty()) for (int row = 0; row < filter.rowCount(); ++row)
        if (filter.index(row, 0).data(Qt::UserRole).toJsonObject()["id"].toString() == id) {
            if (table->currentIndex().row() != row || !table->selectionModel()->hasSelection()) table->selectRow(row);
            break;
        }
    const QSignalBlocker blocker(parallel); parallel->setValue(state["maxParallel"].toInt(3));
    if (defaultDirectory.isEmpty() || version.isEmpty()) defaultDirectory = state["defaultDirectory"].toString(defaultDirectory);
    version = state["version"].toString();
    int active = 0, done = 0, pending = 0, failed = 0, pausable = 0, resumable = 0; double speed = 0;
    for (const auto &value : model.items()) {
        const auto item = value.toObject(); const int status = item["status"].toInt();
        active += status == 1 || status == 2; done += status == 4; pending += status == 0 || status == 3; failed += status == 5;
        pausable += status == 0 || status == 1; resumable += status == 3 || status == 5;
        if (status == 1) speed += item["progress"].toObject()["speed"].toDouble();
    }
    speedValue->setText(bytes(speed) + "/s"); runningValue->setText(QString::number(active)); doneValue->setText(QString::number(done)); failedValue->setText(QString::number(failed));
    const QList<int> counts { model.rowCount(), active, pending, done, failed };
    const QStringList names { tr("全部任务"), tr("正在下载"), tr("等待 / 暂停"), tr("已完成"), tr("下载失败") };
    for (int i = 0; i < navigation.size(); ++i) { navigation[i]->setText(names[i] + "   " + QString::number(counts[i])); navigation[i]->setAccessibleName(names[i] + tr("，%1 个任务").arg(counts[i])); }
    pauseAll->setEnabled(available && !removing && pausable > 0); resumeAll->setEnabled(available && !commandOperation && !removing && resumable > 0); clear->setEnabled(available && !removing && done > 0);
    footer->setText("v" + version + tr("  ·  下载服务已连接"));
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
    emptyAction->setVisible(available); emptySecondary->setVisible(available && currentCategory != 0);
    if (!available) {
        emptyTitle->setText(serviceFailed ? tr("下载服务暂不可用") : tr("正在连接下载服务…"));
        emptyHint->setText(serviceFailed ? tr("请检查程序目录是否完整，然后重新打开应用。已有任务记录将在下次启动时恢复。") : tr("连接完成后，将在这里显示你的下载任务。"));
        summary->setText(serviceFailed ? tr("服务不可用 · 列表暂不更新") : tr("正在连接下载服务…"));
    } else {
        summary->setText(tr("显示 %1 / %2 个任务").arg(filter.rowCount()).arg(model.rowCount()));
        if (model.rowCount() == 0) {
            emptyTitle->setText(tr("还没有下载任务")); emptyHint->setText(tr("粘贴下载链接或选择种子文件，开始你的第一个下载。")); emptyAction->setText(tr("新建下载")); emptySecondary->hide();
        } else if (!search->text().trimmed().isEmpty()) {
            emptyTitle->setText(tr("没有找到匹配任务")); emptyHint->setText(tr("正在“%1”中搜索，可清空关键词或查看全部任务。").arg(heading->text())); emptyAction->setText(tr("清空搜索"));
        } else {
            emptyTitle->setText(tr("当前分类没有任务")); emptyHint->setText(tr("“%1”中暂时没有任务，可以查看其他分类。").arg(heading->text())); emptyAction->setText(tr("查看全部任务")); emptySecondary->hide();
        }
    }
    emptyAction->setAccessibleName(emptyAction->text());
}

void MainWindow::updateSelection()
{
    const auto item = selected(); const bool selectedItem = !item.isEmpty(); const bool has = selectedItem && available; const int status = item["status"].toInt(-1);
    const QString source = item["source"].toString();
    const bool localTorrent = QDir::isAbsolutePath(source) && QFileInfo(source).suffix().compare("torrent", Qt::CaseInsensitive) == 0;
    copyLinkAction->setText(localTorrent ? tr("复制种子路径") : tr("复制下载链接"));
    copyLinkAction->setEnabled(!closing && selectedItem && !source.isEmpty());
    copyNameAction->setEnabled(!closing && selectedItem && !item["name"].toString().isEmpty());
    copyPathAction->setEnabled(!closing && selectedItem && !item["directory"].toString().isEmpty());
    const bool canChange = has && !closing && !commandOperation && !removing;
    pause->setEnabled(canChange && (status == 0 || status == 1)); resume->setEnabled(canChange && (status == 3 || status == 5));
    resume->setText(status == 5 ? tr("重试下载") : tr("继续下载")); resume->setAccessibleName(resume->text()); remove->setEnabled(canChange && status != 1 && status != 2); folder->setEnabled(has);
    updateTaskMenu();
    if (!available || closing || removing) { pauseAll->setEnabled(false); resumeAll->setEnabled(false); clear->setEnabled(false); }
    detailBody->setVisible(selectedItem); selectionHint->setVisible(!selectedItem);
    if (!selectedItem) { detailTitle->setText(tr("任务详情")); return; }
    detailTitle->setText(tr("任务详情 · ") + item["statusText"].toString() + (available ? "" : tr("（最后记录）")));
    setDetail(detailName, item["name"].toString()); setDetail(detailDirectory, item["directory"].toString()); setDetail(detailSource, item["source"].toString());
    setDetail(detailError, item["error"].toString()); errorRow->setVisible(!item["error"].toString().isEmpty());
    const auto p = item["progress"].toObject();
    const QString text = tr("%1  ·  连接 %2\n本次 P2P 接收 %3  ·  P2P 速度 %4/s  ·  其他来源 %5")
        .arg(p["stage"].toString()).arg(p["peers"].toInt())
        .arg(p["p2PBytes"].isNull() ? tr("等待统计") : bytes(p["p2PBytes"].toDouble()), bytes(p["p2PSpeed"].toDouble()),
            p["otherBytes"].isNull() ? tr("等待统计") : bytes(p["otherBytes"].toDouble()));
    if (details->toPlainText() != text) details->setPlainText(text);
}

void MainWindow::command(const QString &action, const QString &id)
{
    if (!available || closing || commandOperation || removing) return;
    if (action == "remove") { removeRecord(id); return; }
    if (action == "resume" || action == "resumeAll") {
        commandOperation = new DownloadOperation(client, this); resume->setEnabled(false); resumeAll->setEnabled(false); updateTaskMenu();
        connect(commandOperation, &DownloadOperation::finished, this, [this](const QJsonObject &state, const QString &error, bool cancelled) {
            commandOperation = nullptr;
            if (closing) return;
            if (!error.isEmpty()) showError(error);
            else if (cancelled) notice->setText(tr("已取消下载。"));
            else { notice->clear(); applyState(state); }
            updateSelection(); refresh();
        });
        commandOperation->command(action, id); return;
    }
    client.call("downloads.command", {action, id}, this, [this](const QJsonValue &result, const QString &error) {
        if (!error.isEmpty()) showError(error); else { notice->clear(); applyState(result.toObject()); }
    });
}

void MainWindow::removeRecord(const QString &id)
{
    if (id.isEmpty()) return;
    const QString name = selected()["name"].toString();
    removing = true; updateSelection();
    client.call("downloads.removePreflight", {id}, this, [this, id, name](const QJsonValue &result, const QString &error) {
        if (closing) return;
        if (!error.isEmpty()) { removing = false; showError(error); updateSelection(); refresh(); return; }
        if (!result.toObject()["hasPhysicalFiles"].toBool()) { finishRemoval(id, false); return; }
        auto *dialog = new QMessageBox(QMessageBox::Question, tr("移除记录"), tr("是否同时删除本地文件？"), QMessageBox::NoButton, this);
        dialog->setObjectName("removeRecordDialog"); dialog->setAttribute(Qt::WA_DeleteOnClose);
        dialog->setTextFormat(Qt::PlainText); dialog->setInformativeText(tr("任务：%1\n可一并删除已下载文件和续传文件，删除后无法继续原下载。").arg(name));
        auto *deleteFiles = dialog->addButton(tr("删除文件并移除"), QMessageBox::DestructiveRole); deleteFiles->setObjectName("deletePhysicalFiles");
        auto *keepFiles = dialog->addButton(tr("仅移除记录"), QMessageBox::AcceptRole); keepFiles->setObjectName("keepPhysicalFiles");
        auto *cancel = dialog->addButton(tr("取消"), QMessageBox::RejectRole); cancel->setObjectName("cancelRemoval");
        dialog->setDefaultButton(keepFiles); dialog->setEscapeButton(cancel); dialog->setWindowModality(Qt::WindowModal);
        removalDialog = dialog;
        connect(dialog, &QDialog::finished, this, [this, id, dialog, deleteFiles, keepFiles](int) {
            removalDialog = nullptr;
            if (closing) return;
            if (available && (dialog->clickedButton() == deleteFiles || dialog->clickedButton() == keepFiles))
                finishRemoval(id, dialog->clickedButton() == deleteFiles);
            else { removing = false; updateSelection(); refresh(); }
        });
        dialog->open();
    });
}

void MainWindow::finishRemoval(const QString &id, bool deletePhysical)
{
    client.call("downloads.remove", {id, deletePhysical}, this, [this, deletePhysical](const QJsonValue &result, const QString &error) {
        removing = false;
        if (closing) return;
        if (!error.isEmpty()) showError(error);
        else { notice->clear(); applyState(result.toObject()); statusBar()->showMessage(deletePhysical ? tr("已移除记录并删除本地文件。") : tr("已移除记录，保留本地文件。"), 3000); }
        updateSelection(); refresh();
    });
}

void MainWindow::createDownload()
{
    if (!available || closing) return;
    auto *dialog = new NewDownloadDialog(client, defaultDirectory, this); dialog->setAttribute(Qt::WA_DeleteOnClose);
    connect(dialog, &NewDownloadDialog::added, this, [this](const QJsonObject &state, const QString &directory) { defaultDirectory = directory; notice->clear(); applyState(state); });
    dialog->open();
}

void MainWindow::openDownloadedFile(const QJsonObject &item)
{
    if (!available || closing || item.isEmpty()) return;
    if (item["status"].toInt(-1) != 4) { showError(tr("下载尚未完成，完成后可双击打开文件。")); return; }
    const QString directory = item["directory"].toString(), name = item["name"].toString();
    if (!QDir::isAbsolutePath(directory) || name.isEmpty() || name == "." || name == ".." ||
        QFileInfo(name).fileName() != name || name.contains(':')) {
        showError(tr("文件保存位置无效，请在任务详情中检查路径。")); return;
    }
    if (!QDir(directory).exists()) { showError(tr("保存目录已被移动或删除，请在任务详情中检查路径。")); return; }
    const QFileInfo file(QDir(directory).filePath(name));
    const QString source = item["source"].toString();
    const bool bt = source.startsWith("magnet:", Qt::CaseInsensitive) ||
        (QDir::isAbsolutePath(source) && QFileInfo(source).suffix().compare("torrent", Qt::CaseInsensitive) == 0);
    // The SDK saves a multi-file torrent directly under its save directory; its
    // display name does not necessarily identify a file or an enclosing folder.
    const bool openFolder = bt && !file.isFile();
    if (!file.isFile() && !openFolder) { showError(tr("下载文件已被移动或删除，请点击“打开目录”查看。")); return; }
    const QString path = openFolder ? QDir(directory).absolutePath() : file.absoluteFilePath();
    if (QDesktopServices::openUrl(QUrl::fromLocalFile(path))) notice->clear();
    else showError(openFolder ? tr("无法打开保存目录，请在任务详情中复制路径。") : tr("无法打开下载文件，请点击“打开目录”后手动打开。"));
}

void MainWindow::openDirectory()
{
    const auto item = selected();
    if (!available || closing || item.isEmpty()) return;
    const QString directory = item["directory"].toString(), name = item["name"].toString();
    if (!QDir::isAbsolutePath(directory) || name.isEmpty() || name == "." || name == ".." ||
        QFileInfo(name).fileName() != name || name.contains(':')) {
        showError(tr("文件保存位置无效，请在任务详情中检查路径。")); return;
    }
    if (!QDir(directory).exists()) { showError(tr("保存目录尚未创建或已被移动，请在任务详情中检查路径。")); return; }
    const QString path = QDir(directory).absolutePath();
    const QFileInfo file(QDir(path).filePath(name));
    if (!file.exists()) {
        if (QDesktopServices::openUrl(QUrl::fromLocalFile(path))) notice->clear();
        else showError(tr("无法打开保存目录，请在任务详情中复制路径。"));
        return;
    }
    FileManager::reveal(file.absoluteFilePath(), this, [this, path, id = item["id"].toString()](bool selectedFile) {
        if (closing || !available || selected()["id"].toString() != id) return;
        if (selectedFile) notice->clear();
        else if (QDesktopServices::openUrl(QUrl::fromLocalFile(path)))
            showError(tr("已打开保存目录，但无法选中文件，请在目录中查找。"));
        else showError(tr("无法打开保存目录，请在任务详情中复制路径。"));
    });
}

void MainWindow::showError(const QString &message) { notice->setText(message); }

bool MainWindow::eventFilter(QObject *watched, QEvent *event)
{
    if ((watched == table || watched == table->viewport()) && event->type() == QEvent::ContextMenu) {
        const auto *context = static_cast<QContextMenuEvent *>(event);
        const QPoint position = watched == table ? table->viewport()->mapFrom(table, context->pos()) : context->pos();
        showTaskMenu(position, context->reason() == QContextMenuEvent::Keyboard);
        event->accept(); return true;
    }
    return QMainWindow::eventFilter(watched, event);
}

void MainWindow::showTaskMenu(const QPoint &position, bool keyboard)
{
    if (taskMenu->isVisible()) taskMenu->close();
    if (closing) return;
    if (!keyboard) {
        const auto index = table->indexAt(position);
        if (!index.isValid()) return;
        table->selectionModel()->setCurrentIndex(index, QItemSelectionModel::ClearAndSelect | QItemSelectionModel::Rows);
    }
    const auto item = selected();
    if (item.isEmpty()) return;
    table->setFocus(); table->scrollTo(table->currentIndex());
    menuTaskId = item["id"].toString(); updateTaskMenu();
    const QPoint anchor = keyboard ? table->visualRect(table->currentIndex()).bottomLeft() : position;
    taskMenu->popup(table->viewport()->mapToGlobal(anchor));
}

void MainWindow::updateTaskMenu()
{
    if (!taskMenu) return;
    const auto item = selected();
    if (taskMenu->isVisible() && (closing || item["id"].toString() != menuTaskId)) taskMenu->close();
    openFileAction->setEnabled(!closing && available && !item.isEmpty() && item["status"].toInt(-1) == 4);
    for (const auto &[action, source] : menuButtons) {
        const bool changesTask = source == pause || source == resume || source == remove;
        action->setText(source->text()); action->setEnabled(!closing && source->isEnabled() && (!changesTask || !commandOperation));
    }
}

void MainWindow::copyTaskValue(const QString &key, const QString &message)
{
    if (closing) return;
    const QString value = selected()[key].toString();
    if (value.isEmpty()) return;
    // Preserve the original URL, including its escapes, query and fragment.
    QApplication::clipboard()->setText(value);
    statusBar()->showMessage(message, 3000);
}

void MainWindow::closeEvent(QCloseEvent *event)
{
    if (shutdownComplete) { event->accept(); return; }
    event->ignore();
    if (closing) return;
    closing = true;
    if (removalDialog) removalDialog->reject();
    updateSelection();
    if (commandOperation) commandOperation->cancel();
    poll.stop(); setEnabled(false); setWindowTitle(tr("正在暂停任务并保存下载列表…")); client.stop();
}
