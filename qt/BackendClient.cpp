#include "BackendClient.h"
#include <QJsonDocument>
#include <QPointer>

BackendClient::BackendClient(QObject *parent) : QObject(parent)
{
    connect(&process, &QProcess::started, this, &BackendClient::ready);
    connect(&process, &QProcess::readyReadStandardOutput, this, &BackendClient::read);
    // Drain stderr without exposing credentials or deployment output in the UI.
    connect(&process, &QProcess::readyReadStandardError, this, [this] { process.readAllStandardError(); });
    connect(&process, &QProcess::errorOccurred, this, [this](QProcess::ProcessError error) {
        if (error == QProcess::FailedToStart) { failPending(tr("无法启动下载服务，请重新安装程序。")); emit failed(tr("无法启动 .NET 下载服务，请检查安装目录是否完整。")); emit stopped(); }
    });
    connect(&process, qOverload<int, QProcess::ExitStatus>(&QProcess::finished), this, [this](int, QProcess::ExitStatus) {
        failPending(tr("下载服务已断开，请重新打开程序。"));
        if (!stopping) emit failed(tr("下载服务意外退出，请重新打开程序。任务记录会在下次启动时恢复。"));
        emit stopped();
    });
}

void BackendClient::start(const QString &program, const QString &dataDirectory)
{
    QStringList args { "--rpc" };
    if (!dataDirectory.isEmpty()) args << "--data-directory" << dataDirectory;
    process.setProgram(program); process.setArguments(args);
    process.setProcessChannelMode(QProcess::SeparateChannels);
    process.start();
}

qint64 BackendClient::call(const QString &method, const QJsonArray &params, QObject *owner, Reply callback, int timeout)
{
    const qint64 id = nextId++;
    QPointer<QObject> guard(owner);
    if (!running()) { QTimer::singleShot(0, owner, [callback] { callback({}, tr("下载服务尚未就绪。")); }); return id; }
    auto *timer = new QTimer(this); timer->setSingleShot(true);
    pending.insert(id, { [guard, callback](const QJsonValue &result, const QString &error) { if (guard) callback(result, error); }, timer });
    connect(timer, &QTimer::timeout, this, [this, id] {
        if (!pending.contains(id)) return;
        cancel(id); const auto entry = pending.take(id); entry.timer->deleteLater();
        entry.callback({}, tr("操作超时，请重试。"));
    });
    timer->start(timeout);
    send({ {"jsonrpc", "2.0"}, {"id", id}, {"method", method}, {"params", params} });
    return id;
}

void BackendClient::send(const QJsonObject &message)
{
    process.write(QJsonDocument(message).toJson(QJsonDocument::Compact) + '\n');
}

void BackendClient::cancel(qint64 id)
{
    if (running()) send({ {"jsonrpc", "2.0"}, {"method", "$/cancelRequest"}, {"params", QJsonObject{{"id", id}}} });
}

void BackendClient::respond(const QJsonValue &id, const QJsonValue &result)
{
    send({ {"jsonrpc", "2.0"}, {"id", id}, {"result", result} });
}

void BackendClient::respondError(const QJsonValue &id, const QString &message)
{
    send({ {"jsonrpc", "2.0"}, {"id", id}, {"error", QJsonObject{{"code", -32800}, {"message", message}}} });
}

void BackendClient::read()
{
    buffer += process.readAllStandardOutput();
    if (buffer.size() > 16 * 1024 * 1024) { process.kill(); emit failed(tr("下载服务返回的数据过大。")); return; }
    qsizetype newline;
    while ((newline = buffer.indexOf('\n')) >= 0) {
        const auto line = buffer.left(newline); buffer.remove(0, newline + 1);
        QJsonParseError error;
        const auto doc = QJsonDocument::fromJson(line, &error);
        if (error.error != QJsonParseError::NoError || !doc.isObject()) { process.kill(); return; }
        const auto message = doc.object();
        if (message.contains("method")) {
            if (message.contains("id")) emit request(message["method"].toString(), message["id"], message["params"].toArray());
            else emit notification(message["method"].toString(), message["params"].toObject());
        } else {
            const auto id = message["id"].toInteger();
            if (!pending.contains(id)) continue;
            const auto entry = pending.take(id); entry.timer->stop(); entry.timer->deleteLater();
            entry.callback(message["result"], message.contains("error") ? message["error"].toObject()["message"].toString(tr("操作失败，请重试。")) : QString());
        }
    }
}

void BackendClient::failPending(const QString &message)
{
    const auto entries = pending; pending.clear();
    for (const auto &entry : entries) { entry.timer->stop(); entry.timer->deleteLater(); entry.callback({}, message); }
}

void BackendClient::stop()
{
    if (stopping) return;
    stopping = true;
    if (process.state() == QProcess::NotRunning) { emit stopped(); return; }
    // EOF disconnects JSON-RPC; the service then pauses workers and saves its queue.
    process.closeWriteChannel();
    QTimer::singleShot(15000, this, [this] { if (process.state() != QProcess::NotRunning) process.kill(); });
}
