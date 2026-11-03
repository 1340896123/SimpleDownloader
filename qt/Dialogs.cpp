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

NewDownloadDialog::NewDownloadDialog(BackendClient &backend, const QString &directory, QWidget *parent) : QDialog(parent), client(backend)
{
    setObjectName("newDownloadDialog"); setWindowTitle(tr("新建下载 · 简易下载器")); resize(720, 800); setMinimumSize(660, 740);
    auto *layout = new QVBoxLayout(this); layout->setContentsMargins(28, 24, 28, 24); layout->setSpacing(12);
    layout->addWidget(label(tr("新建下载"), "title"));
    layout->addWidget(label(tr("添加链接或种子文件，任务将自动开始；超出并行上限时排队。"), "muted"));
    source = new QPlainTextEdit; source->setObjectName("source"); source->setAccessibleName(tr("下载来源")); source->setPlaceholderText(tr("在此粘贴下载链接，每行一个；也可以选择多个 .torrent 文件")); source->setMinimumHeight(110); source->setMaximumHeight(170);
    auto *sourceLabel = label(tr("下载来源")); sourceLabel->setBuddy(source); layout->addWidget(sourceLabel); layout->addWidget(source, 1);
    auto *sourceTools = new QHBoxLayout; hint = label(tr("支持 HTTP、HTTPS、FTP、magnet、thunder 和 .torrent"), "muted"); sourceTools->addWidget(hint, 1);
    auto *torrent = button(tr("选择种子"), "chooseTorrent"); sourceTools->addWidget(torrent); layout->addLayout(sourceTools);
    destination = input("destination", tr("保存位置")); destination->setText(directory);
    auto *destinationLabel = label(tr("保存位置")); destinationLabel->setBuddy(destination); layout->addWidget(destinationLabel);
    auto *pathRow = new QHBoxLayout; pathRow->addWidget(destination, 1); auto *browse = button(tr("选择目录"), "chooseDirectory"); pathRow->addWidget(browse); layout->addLayout(pathRow);
    fileName = input("fileName", tr("文件名（可选）")); fileName->setPlaceholderText(tr("留空时从下载来源自动获取"));
    auto *nameLabel = label(tr("文件名（可选）")); nameLabel->setBuddy(fileName); layout->addWidget(nameLabel); layout->addWidget(fileName);
    auto *proxyRow = new QHBoxLayout; useProxy = new QCheckBox(tr("使用 Cloudflare 代理")); useProxy->setObjectName("useProxy"); proxyRow->addWidget(useProxy); proxyRow->addStretch();
    quickConnect = button(tr("一键获取"), "quickConnect"); proxyRow->addWidget(quickConnect); layout->addLayout(proxyRow);
    auto *proxyForm = new QFormLayout; proxyForm->setSpacing(10);
    proxyUrl = input("proxyUrl", tr("代理地址")); proxyUrl->setPlaceholderText("https://example.workers.dev");
    proxyToken = input("proxyToken", tr("访问口令")); proxyToken->setEchoMode(QLineEdit::Password);
    proxyForm->addRow(tr("代理地址"), proxyUrl); proxyForm->addRow(tr("访问口令"), proxyToken); layout->addLayout(proxyForm);
    layout->addWidget(label(tr("代理仅用于 HTTP / HTTPS。首次一键获取需在浏览器授权 Cloudflare。"), "muted"));
    error = label("", "error"); error->setObjectName("addError"); error->setAccessibleName(tr("新建下载提示")); error->setMinimumHeight(42); layout->addWidget(error);
    auto *actions = new QHBoxLayout; actions->addStretch(); auto *cancel = button(tr("取消"), "cancelAdd"); submit = button(tr("添加下载"), "submitDownload", true); actions->addWidget(cancel); actions->addWidget(submit); layout->addLayout(actions);
    connect(cancel, &QPushButton::clicked, this, &NewDownloadDialog::reject);
    connect(submit, &QPushButton::clicked, this, &NewDownloadDialog::addDownloads);
    connect(source, &QPlainTextEdit::textChanged, this, &NewDownloadDialog::refreshInputs);
    connect(useProxy, &QCheckBox::toggled, this, &NewDownloadDialog::refreshInputs);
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
        if (!message.isEmpty()) { error->setText(tr("无法读取代理配置，请重新填写。")); return; }
        const auto connection = result.toObject(); proxyUrl->setText(connection["url"].toString()); proxyToken->setText(connection["token"].toString());
        useProxy->setChecked(!proxyUrl->text().isEmpty() && !proxyToken->text().isEmpty());
    });
    refreshInputs(); QTimer::singleShot(0, source, qOverload<>(&QWidget::setFocus));
}

void NewDownloadDialog::refreshInputs()
{
    const auto sources = source->toPlainText().split('\n', Qt::SkipEmptyParts); const auto value = sources.value(0).trimmed();
    fileName->setEnabled(sources.size() <= 1 && !value.startsWith("magnet:", Qt::CaseInsensitive) && !value.endsWith(".torrent", Qt::CaseInsensitive));
    proxyUrl->setEnabled(useProxy->isChecked()); proxyToken->setEnabled(useProxy->isChecked());
    hint->setText(sources.size() > 1 ? tr("已识别 %1 个来源，批量任务自动获取文件名。").arg(sources.size()) : tr("支持 HTTP、HTTPS、FTP、magnet、thunder 和 .torrent"));
}

void NewDownloadDialog::addDownloads()
{
    if (busy) return;
    QJsonArray sources; for (const auto &line : source->toPlainText().split('\n')) if (!line.trimmed().isEmpty()) sources.append(line.trimmed());
    if (sources.isEmpty() || sources.size() > 200) { error->setText(tr("一次请添加 1–200 个下载来源。")); source->setFocus(); return; }
    if (destination->text().trimmed().isEmpty()) { error->setText(tr("请选择保存位置。")); destination->setFocus(); return; }
    busy = true; submit->setEnabled(false); quickConnect->setEnabled(false); error->setText(tr("正在添加任务…"));
    QJsonObject options { {"sources", sources}, {"directory", destination->text().trimmed()}, {"fileName", fileName->isEnabled() ? fileName->text() : ""},
        {"useProxy", useProxy->isChecked()}, {"proxyUrl", proxyUrl->text().trimmed()}, {"proxyToken", proxyToken->text()} };
    client.call("downloads.add", {options}, this, [this](const QJsonValue &result, const QString &message) {
        busy = false; submit->setEnabled(true); quickConnect->setEnabled(true);
        if (!message.isEmpty()) { error->setText(message); return; }
        emit added(result.toObject(), destination->text().trimmed()); accept();
    });
}

void NewDownloadDialog::reject() { if (!busy) QDialog::reject(); }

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
