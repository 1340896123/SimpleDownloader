#include "Dialogs.h"
#include <QCheckBox>
#include <QComboBox>
#include <QDesktopServices>
#include <QFileDialog>
#include <QFormLayout>
#include <QHBoxLayout>
#include <QLabel>
#include <QLineEdit>
#include <QPlainTextEdit>
#include <QProgressBar>
#include <QPushButton>
#include <QRegularExpression>
#include <QScrollArea>
#include <QToolButton>
#include <QTimer>
#include <QUrl>
#include <QVBoxLayout>

namespace {
QLabel *label(const QString &text, const char *role = nullptr)
{
    auto *value = new QLabel(text); value->setWordWrap(true); value->setTextFormat(Qt::PlainText); if (role) value->setProperty("role", role); return value;
}
QLineEdit *input(const QString &name, const QString &accessible)
{
    auto *value = new QLineEdit; value->setObjectName(name); value->setAccessibleName(accessible); return value;
}
QPushButton *button(const QString &text, const QString &name, bool primary = false)
{
    auto *value = new QPushButton(text); value->setObjectName(name); value->setAccessibleName(text); value->setCursor(Qt::PointingHandCursor);
    value->setAutoDefault(false); if (primary) value->setProperty("role", "primary"); return value;
}
}

DownloadConflictDialog::DownloadConflictDialog(const QJsonObject &conflict, QWidget *parent) : QDialog(parent)
{
    setObjectName("downloadConflictDialog"); setWindowTitle(tr("发现同名文件 · 简易下载器"));
    resize(660, 420); setMinimumWidth(600);
    auto *layout = new QVBoxLayout(this); layout->setContentsMargins(24, 20, 24, 20); layout->setSpacing(12);
    layout->addWidget(label(tr("发现同名文件"), "title"));
    auto *reason = label(conflict["reason"].toString()); reason->setObjectName("conflictReason"); layout->addWidget(reason);
    auto *form = new QFormLayout; form->setSpacing(8);
    auto *name = input("conflictFileName", tr("同名文件")); name->setReadOnly(true); name->setText(conflict["fileName"].toString());
    auto *directory = input("conflictDirectory", tr("保存位置")); directory->setReadOnly(true); directory->setText(conflict["directory"].toString());
    auto *alias = input("conflictAlias", tr("别名")); alias->setText(conflict["suggestedName"].toString());
    form->addRow(tr("同名文件"), name); form->addRow(tr("保存位置"), directory); form->addRow(tr("别名"), alias); layout->addLayout(form);
    layout->addWidget(label(tr("别名下载将保留原文件，可修改上方建议的名称。"), "muted"));
    auto *warning = label(tr("重新下载将覆盖原文件并从头下载，清除已有续传进度。"), "error"); warning->setObjectName("restartWarning"); layout->addWidget(warning);
    auto *error = label("", "error"); error->setObjectName("conflictError"); error->setMinimumHeight(24); layout->addWidget(error);
    auto *actions = new QHBoxLayout; actions->addStretch();
    auto *cancel = button(tr("取消下载"), "cancelConflict");
    auto *restart = button(tr("重新下载"), "restartConflict"); restart->setEnabled(conflict["canRestart"].toBool());
    if (!restart->isEnabled()) restart->setToolTip(conflict["reason"].toString());
    auto *rename = button(tr("别名下载"), "renameConflict", true);
    actions->addWidget(cancel); actions->addWidget(restart); actions->addWidget(rename); layout->addLayout(actions);
    connect(cancel, &QPushButton::clicked, this, &QDialog::reject);
    connect(restart, &QPushButton::clicked, this, [this, conflict] {
        choice = {{"key", conflict["key"]}, {"action", "restart"}, {"fileName", conflict["fileName"]}}; accept();
    });
    connect(rename, &QPushButton::clicked, this, [this, conflict, alias, error] {
        const QString value = alias->text();
        static const QRegularExpression invalid(R"([<>:"/\\|?*\x00-\x1f])");
        static const QRegularExpression reserved(R"(^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(\.|$))", QRegularExpression::CaseInsensitiveOption);
        if (value.trimmed().isEmpty() || value == "." || value == ".." || value.contains(invalid) ||
            value.endsWith(' ') || value.endsWith('.') || reserved.match(value).hasMatch()) {
            error->setText(tr("文件名无效，请填写有效的 Windows 文件名。")); alias->setFocus(); return;
        }
        choice = {{"key", conflict["key"]}, {"action", "rename"}, {"fileName", value.trimmed()}}; accept();
    });
    // None of the buttons is an implicit Enter action, especially overwrite.
    QTimer::singleShot(0, alias, [alias] { alias->setFocus(); alias->selectAll(); });
}

DownloadOperation::DownloadOperation(BackendClient &backend, QWidget *parent) : QObject(parent), client(backend), window(parent)
{
    connect(&client, &BackendClient::stopped, this, [this] { finish({}, tr("下载服务已断开，请重新打开程序。")); });
}

void DownloadOperation::add(const QJsonObject &value) { adding = true; options = value; preflight(); }
void DownloadOperation::command(const QString &value, const QString &taskId) { action = value; id = taskId; preflight(); }
void DownloadOperation::cancel() { finish({}, {}, true); }

QJsonArray DownloadOperation::parameters() const
{
    if (!adding) return {action, id, resolutions};
    auto submitted = options; submitted["resolutions"] = resolutions; return {submitted};
}

void DownloadOperation::preflight()
{
    if (done) return;
    client.call(adding ? "downloads.preflight" : "downloads.commandPreflight", parameters(), this,
        [this](const QJsonValue &value, const QString &error) {
            if (done) return;
            if (!error.isEmpty()) { finish({}, error); return; }
            const auto conflicts = value.toObject()["conflicts"].toArray();
            if (conflicts.isEmpty()) { submit(); return; }
            dialog = new DownloadConflictDialog(conflicts.first().toObject(), window);
            dialog->setAttribute(Qt::WA_DeleteOnClose);
            connect(dialog, &QDialog::finished, this, [this](int result) {
                if (done) return;
                const auto choice = dialog->resolution(); dialog = nullptr;
                if (result != QDialog::Accepted) { finish({}, {}, true); return; }
                QJsonArray updated;
                for (const auto &entry : resolutions) if (entry.toObject()["key"] != choice["key"]) updated.append(entry);
                updated.append(choice); resolutions = updated; recheckedAfterSubmit = false; preflight();
            });
            dialog->open();
        });
}

void DownloadOperation::submit()
{
    if (done) return;
    client.call(adding ? "downloads.add" : "downloads.command", parameters(), this,
        [this](const QJsonValue &value, const QString &error) {
            if (done) return;
            // A target can appear between preflight and submission. Only this
            // specific rejection reopens choices; all other errors stay visible.
            if (!recheckedAfterSubmit && error == tr("存在同名文件，请先选择别名下载、重新下载或取消下载。")) {
                recheckedAfterSubmit = true; preflight(); return;
            }
            finish(value.toObject(), error);
        });
}

void DownloadOperation::finish(const QJsonObject &state, const QString &error, bool cancelled)
{
    if (done) return;
    done = true;
    if (dialog) { dialog->reject(); dialog = nullptr; }
    emit finished(state, error, cancelled); deleteLater();
}

NewDownloadDialog::NewDownloadDialog(BackendClient &backend, const QString &directory, QWidget *parent) : QDialog(parent), client(backend)
{
    setObjectName("newDownloadDialog"); setWindowTitle(tr("新建下载 · 简易下载器")); resize(720, 660); setMinimumSize(660, 600);
    auto *layout = new QVBoxLayout(this); layout->setContentsMargins(24, 20, 24, 20); layout->setSpacing(12);
    layout->addWidget(label(tr("新建下载"), "title"));
    layout->addWidget(label(tr("添加后自动开始下载，超出同时下载上限时自动排队。"), "muted"));
    auto *scroll = new QScrollArea; scroll->setObjectName("downloadFormScroll"); scroll->setFrameShape(QFrame::NoFrame); scroll->setWidgetResizable(true); scroll->setHorizontalScrollBarPolicy(Qt::ScrollBarAlwaysOff);
    formBody = new QWidget; auto *form = new QVBoxLayout(formBody); form->setContentsMargins(0, 0, 8, 0); form->setSpacing(8);
    source = new QPlainTextEdit; source->setObjectName("source"); source->setAccessibleName(tr("下载来源")); source->setPlaceholderText(tr("粘贴下载链接，每行一个；也可以选择 .torrent 文件")); source->setMinimumHeight(100); source->setMaximumHeight(140);
    source->setTabChangesFocus(true);
    auto *sourceLabel = label(tr("下载来源")); sourceLabel->setBuddy(source); form->addWidget(sourceLabel); form->addWidget(source);
    auto *sourceTools = new QHBoxLayout; hint = label(tr("支持 HTTP、HTTPS、FTP、magnet、thunder 和 .torrent"), "muted"); sourceTools->addWidget(hint, 1);
    auto *torrent = button(tr("选择种子"), "chooseTorrent"); sourceTools->addWidget(torrent); form->addLayout(sourceTools);
    destination = input("destination", tr("保存位置")); destination->setText(directory);
    auto *destinationLabel = label(tr("保存位置")); destinationLabel->setBuddy(destination); form->addWidget(destinationLabel);
    auto *pathRow = new QHBoxLayout; pathRow->addWidget(destination, 1); auto *browse = button(tr("选择目录"), "chooseDirectory"); pathRow->addWidget(browse); form->addLayout(pathRow);
    fileName = input("fileName", tr("文件名（可选）")); fileName->setPlaceholderText(tr("留空时从下载来源自动获取"));
    auto *nameLabel = label(tr("文件名（可选）")); nameLabel->setBuddy(fileName); form->addWidget(nameLabel); form->addWidget(fileName);
    nameHint = label(tr("单个普通链接可自定义文件名。"), "muted"); nameHint->setObjectName("fileNameHint"); form->addWidget(nameHint);
    auto *proxyHeader = new QHBoxLayout; proxyToggle = new QToolButton; proxyToggle->setObjectName("proxyToggle"); proxyToggle->setText(tr("Cloudflare 代理（可选）")); proxyToggle->setAccessibleName(tr("展开或收起 Cloudflare 代理设置"));
    proxyToggle->setCheckable(true); proxyToggle->setArrowType(Qt::RightArrow); proxyToggle->setToolButtonStyle(Qt::ToolButtonTextBesideIcon); proxyToggle->setCursor(Qt::PointingHandCursor); proxyHeader->addWidget(proxyToggle);
    proxyStatus = label(tr("未启用"), "muted"); proxyStatus->setObjectName("proxyStatus"); proxyHeader->addWidget(proxyStatus); proxyHeader->addStretch(); form->addLayout(proxyHeader);
    proxyBody = new QWidget; proxyBody->setObjectName("proxyBody"); auto *proxyLayout = new QVBoxLayout(proxyBody); proxyLayout->setContentsMargins(0, 0, 0, 0); proxyLayout->setSpacing(8);
    auto *proxyRow = new QHBoxLayout; useProxy = new QCheckBox(tr("使用 Cloudflare 代理")); useProxy->setObjectName("useProxy"); proxyRow->addWidget(useProxy); proxyRow->addStretch();
    quickConnect = button(tr("一键获取"), "quickConnect"); proxyRow->addWidget(quickConnect); proxyLayout->addLayout(proxyRow);
    auto *proxyForm = new QFormLayout; proxyForm->setSpacing(8);
    proxyUrl = input("proxyUrl", tr("代理地址")); proxyUrl->setPlaceholderText("https://example.workers.dev");
    proxyToken = input("proxyToken", tr("访问口令")); proxyToken->setEchoMode(QLineEdit::Password);
    proxyForm->addRow(tr("代理地址"), proxyUrl); proxyForm->addRow(tr("访问口令"), proxyToken); proxyLayout->addLayout(proxyForm);
    proxyLayout->addWidget(label(tr("仅用于 HTTP / HTTPS。首次一键获取需在浏览器授权 Cloudflare。"), "muted")); form->addWidget(proxyBody); proxyBody->hide(); form->addStretch();
    scroll->setWidget(formBody); layout->addWidget(scroll, 1);
    error = label("", "error"); error->setObjectName("addError"); error->setAccessibleName(tr("新建下载提示")); error->setMinimumHeight(24); layout->addWidget(error);
    auto *actions = new QHBoxLayout; actions->addStretch(); cancelAdd = button(tr("取消"), "cancelAdd"); submit = button(tr("添加下载"), "submitDownload", true); actions->addWidget(cancelAdd); actions->addWidget(submit); layout->addLayout(actions);
    connect(proxyToggle, &QToolButton::toggled, this, [this](bool expanded) { proxyToggle->setArrowType(expanded ? Qt::DownArrow : Qt::RightArrow); proxyBody->setVisible(expanded); });
    connect(cancelAdd, &QPushButton::clicked, this, &NewDownloadDialog::reject);
    connect(submit, &QPushButton::clicked, this, &NewDownloadDialog::addDownloads);
    connect(source, &QPlainTextEdit::textChanged, this, &NewDownloadDialog::refreshInputs);
    connect(useProxy, &QCheckBox::toggled, this, [this](bool enabled) { if (enabled) proxyToggle->setChecked(true); refreshInputs(); });
    connect(browse, &QPushButton::clicked, this, [this] { const auto path = QFileDialog::getExistingDirectory(this, tr("选择保存目录"), destination->text()); if (!path.isEmpty()) destination->setText(path); });
    connect(torrent, &QPushButton::clicked, this, [this] { const auto paths = QFileDialog::getOpenFileNames(this, tr("选择种子文件"), {}, tr("种子文件 (*.torrent)")); if (!paths.isEmpty()) source->setPlainText(paths.join('\n')); });
    connect(quickConnect, &QPushButton::clicked, this, [this] {
        auto *dialog = new CloudflareDialog(client, proxyUrl->text(), proxyToken->text(), this); dialog->setAttribute(Qt::WA_DeleteOnClose);
        connect(dialog, &CloudflareDialog::connected, this, [this](const QJsonObject &connection) {
            proxyUrl->setText(connection["url"].toString()); proxyToken->setText(connection["token"].toString()); useProxy->setChecked(connection["verified"].toBool());
            error->setText(connection["verified"].toBool() ? tr("代理已连接，地址和口令已自动保存。") : tr("代理已保存，但当前网络未能连通。请检查网络或绑定自定义域名后启用。"));
        }); dialog->open();
    });
    client.call("proxy.get", {}, this, [this](const QJsonValue &result, const QString &message) {
        if (!message.isEmpty()) { error->setText(tr("无法读取代理配置，可继续普通下载，或展开代理设置后重新填写。")); return; }
        const auto connection = result.toObject(); proxyUrl->setText(connection["url"].toString()); proxyToken->setText(connection["token"].toString());
        useProxy->setChecked(!proxyUrl->text().isEmpty() && !proxyToken->text().isEmpty());
    });
    refreshInputs(); QTimer::singleShot(0, source, qOverload<>(&QWidget::setFocus));
}

void NewDownloadDialog::refreshInputs()
{
    QStringList sources; for (const auto &line : source->toPlainText().split('\n')) if (!line.trimmed().isEmpty()) sources << line.trimmed();
    const auto value = sources.value(0); const bool automaticName = sources.size() > 1 || value.startsWith("magnet:", Qt::CaseInsensitive) || value.endsWith(".torrent", Qt::CaseInsensitive);
    fileName->setEnabled(!automaticName);
    proxyUrl->setEnabled(useProxy->isChecked()); proxyToken->setEnabled(useProxy->isChecked());
    proxyStatus->setText(useProxy->isChecked() ? tr("已启用") : tr("未启用"));
    hint->setText(sources.size() > 1 ? tr("已输入 %1 个来源，每次最多添加 200 个。").arg(sources.size()) : tr("支持 HTTP、HTTPS、FTP、magnet、thunder 和 .torrent"));
    nameHint->setText(sources.size() > 1 ? tr("批量任务分别自动获取文件名。") : automaticName ? tr("磁力和种子任务使用资源中的文件名。") : tr("单个普通链接可自定义文件名。"));
}

void NewDownloadDialog::addDownloads()
{
    if (busy) return;
    QJsonArray sources; for (const auto &line : source->toPlainText().split('\n')) if (!line.trimmed().isEmpty()) sources.append(line.trimmed());
    if (sources.isEmpty() || sources.size() > 200) { error->setText(tr("一次请添加 1–200 个下载来源。")); source->setFocus(); return; }
    if (destination->text().trimmed().isEmpty()) { error->setText(tr("请选择保存位置。")); destination->setFocus(); return; }
    const QString submittedDirectory = destination->text().trimmed();
    QJsonObject options { {"sources", sources}, {"directory", submittedDirectory}, {"fileName", fileName->isEnabled() ? fileName->text() : ""},
        {"useProxy", useProxy->isChecked()}, {"proxyUrl", proxyUrl->text().trimmed()}, {"proxyToken", proxyToken->text()} };
    busy = true; submit->setEnabled(false); submit->setText(tr("正在添加…")); submit->setAccessibleName(submit->text()); cancelAdd->setEnabled(false); formBody->setEnabled(false); error->setText(tr("正在添加任务…"));
    operation = new DownloadOperation(client, this);
    connect(operation, &DownloadOperation::finished, this, [this, submittedDirectory](const QJsonObject &result, const QString &message, bool cancelled) {
        operation = nullptr;
        busy = false; submit->setEnabled(true); submit->setText(tr("添加下载")); submit->setAccessibleName(submit->text()); cancelAdd->setEnabled(true); formBody->setEnabled(true); refreshInputs();
        if (cancelled) { error->setText(tr("已取消下载，可修改后重新添加。")); submit->setFocus(); return; }
        if (!message.isEmpty()) { error->setText(message); return; }
        emit added(result, submittedDirectory); accept();
    });
    operation->add(options);
}

void NewDownloadDialog::reject()
{
    if (operation && operation->waitingForChoice()) operation->cancel();
    if (!busy) QDialog::reject();
}

CloudflareDialog::CloudflareDialog(BackendClient &backend, const QString &url, const QString &token, QWidget *parent)
    : QDialog(parent), client(backend), url(url), token(token)
{
    setObjectName("cloudflareDialog"); setWindowTitle(tr("连接 Cloudflare 代理")); resize(640, 480);
    auto *layout = new QVBoxLayout(this); layout->setContentsMargins(28, 28, 28, 28); layout->setSpacing(16);
    layout->addWidget(label(tr("连接你的 Cloudflare"), "title")); layout->addWidget(label(tr("首次需要在浏览器登录并授权。程序会创建专用代理并生成访问口令。"), "muted"));
    status = label(tr("正在准备连接…")); status->setAccessibleName(tr("代理连接进度")); layout->addWidget(status);
    progress = new QProgressBar; progress->setRange(0, 0); progress->setTextVisible(false); layout->addWidget(progress);
    accounts = new QComboBox; accounts->setAccessibleName(tr("Cloudflare 账户")); accounts->hide(); layout->addWidget(accounts);
    explanation = new QPlainTextEdit; explanation->setReadOnly(true); explanation->setProperty("role", "details"); explanation->setAccessibleName(tr("代理连接说明")); layout->addWidget(explanation, 1);
    auto *dashboard = button(tr("打开 Cloudflare 控制台"), "openDashboard"); layout->addWidget(dashboard, 0, Qt::AlignLeft);
    connect(dashboard, &QPushButton::clicked, this, [] { QDesktopServices::openUrl(QUrl("https://dash.cloudflare.com/")); });
    auto *actions = new QHBoxLayout; actions->addStretch(); cancelButton = button(tr("取消"), "cancelConnect"); retry = button(tr("重试连接"), "retryConnect", true); confirm = button(tr("使用此账户"), "confirmAccount", true);
    actions->addWidget(cancelButton); actions->addWidget(retry); actions->addWidget(confirm); retry->hide(); confirm->hide(); layout->addLayout(actions);
    connect(cancelButton, &QPushButton::clicked, this, &CloudflareDialog::reject);
    connect(retry, &QPushButton::clicked, this, &CloudflareDialog::connectProxy);
    connect(confirm, &QPushButton::clicked, this, [this] {
        if (accountRequest.isUndefined()) return;
        client.respond(accountRequest, accounts->currentData().toString()); accountRequest = {}; accounts->hide(); confirm->hide(); progress->setRange(0, 0);
    });
    connect(&client, &BackendClient::notification, this, [this](const QString &method, const QJsonObject &params) { if (busy && !cancelling && method == "cloudflare.progress") status->setText(params["message"].toString()); });
    connect(&client, &BackendClient::request, this, [this](const QString &method, const QJsonValue &id, const QJsonArray &params) {
        if (method != "cloudflare.chooseAccount") { client.respondError(id, tr("不支持的请求。")); return; }
        if (!busy || cancelling) { client.respondError(id, tr("连接已取消。")); return; }
        accountRequest = id; accounts->clear();
        for (const auto &value : (params.isEmpty() ? QJsonArray() : params.at(0).toArray())) { const auto account = value.toObject(); accounts->addItem(account["name"].toString(), account["id"].toString()); }
        accounts->show(); confirm->show(); progress->setRange(0, 1); status->setText(tr("请选择要创建代理的 Cloudflare 账户")); accounts->setFocus();
    });
    QTimer::singleShot(0, this, &CloudflareDialog::connectProxy);
}

void CloudflareDialog::connectProxy()
{
    if (busy) return;
    busy = true; cancelling = false; retry->hide(); explanation->clear(); status->setText(tr("正在准备连接…")); progress->setRange(0, 0);
    requestId = client.call("cloudflare.connect", {url, token}, this, [this](const QJsonValue &result, const QString &message) {
        busy = false; requestId = 0; accounts->hide(); confirm->hide(); progress->setRange(0, 1);
        if (cancelling) { QDialog::reject(); return; }
        if (!message.isEmpty()) { status->setText(tr("暂时未能连接")); explanation->setPlainText(message); retry->show(); return; }
        emit connected(result.toObject()); accept();
    }, 610000);
}

void CloudflareDialog::reject()
{
    if (busy) {
        cancelling = true; client.cancel(requestId); cancelButton->setEnabled(false); status->setText(tr("正在取消连接…"));
        if (!accountRequest.isUndefined() && !accountRequest.isNull()) { client.respondError(accountRequest, tr("用户取消连接。")); accountRequest = {}; }
    } else QDialog::reject();
}

UpdateDialog::UpdateDialog(BackendClient &backend, const QString &currentVersion, QWidget *parent) : QDialog(parent), client(backend)
{
    setObjectName("updateDialog"); setWindowTitle(tr("检查更新 · 简易下载器")); resize(620, 450);
    auto *layout = new QVBoxLayout(this); layout->setContentsMargins(28, 28, 28, 28); layout->setSpacing(16);
    status = label(tr("正在检查更新…"), "title"); layout->addWidget(status);
    description = label(tr("正在连接官网，请稍候。"), "muted"); layout->addWidget(description);
    layout->addWidget(label(tr("当前版本  v") + currentVersion, "muted"));
    notes = new QPlainTextEdit; notes->setObjectName("updateNotes"); notes->setReadOnly(true); notes->setAccessibleName(tr("版本说明")); layout->addWidget(notes, 1);
    auto *actions = new QHBoxLayout; actions->addStretch(); retry = button(tr("重新检查"), "retryUpdate"); download = button(tr("在浏览器中下载"), "downloadUpdate", true); auto *close = button(tr("关闭"), "closeUpdate");
    actions->addWidget(retry); actions->addWidget(download); actions->addWidget(close); layout->addLayout(actions); download->hide();
    connect(retry, &QPushButton::clicked, this, &UpdateDialog::check);
    connect(close, &QPushButton::clicked, this, &QDialog::reject);
    connect(download, &QPushButton::clicked, this, [this] {
        if (!downloadUrl.isEmpty() && !QDesktopServices::openUrl(QUrl(downloadUrl))) description->setText(tr("无法打开浏览器，请前往 sdown.123756.xyz 下载新版。"));
    });
    connect(this, &QDialog::finished, this, [this] { if (requestId) this->client.cancel(requestId); });
    QTimer::singleShot(0, this, &UpdateDialog::check);
}

void UpdateDialog::check()
{
    retry->setEnabled(false); download->hide(); downloadUrl.clear(); status->setText(tr("正在检查更新…")); description->setText(tr("正在连接官网，请稍候。")); notes->clear();
    requestId = client.call("updates.check", {}, this, [this](const QJsonValue &value, const QString &message) {
        requestId = 0; retry->setEnabled(true);
        if (!message.isEmpty()) { status->setText(tr("暂时无法检查更新")); description->setText(tr("请检查网络连接，然后重试。现有下载不受影响。")); notes->setPlainText(message); return; }
        const auto result = value.toObject();
        if (result["isNewer"].toBool()) {
            status->setText(tr("发现新版本  v") + result["version"].toString()); description->setText(tr("发布于 %1 · 下载后请关闭本程序，再运行安装包。").arg(result["date"].toString()));
            QStringList lines; for (const auto &line : result["notes"].toArray()) lines << line.toString(); notes->setPlainText(lines.join("\n\n"));
            downloadUrl = result["downloadUrl"].toString(); download->show();
        } else { status->setText(tr("已是最新版本")); description->setText(tr("当前版本已包含官网发布的最新功能。")); }
    }, 25000);
}
