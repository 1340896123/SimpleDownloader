#pragma once
#include <QJsonArray>
#include <QJsonObject>
#include <QObject>
#include <QProcess>
#include <QTimer>
#include <functional>

class BackendClient : public QObject
{
    Q_OBJECT
public:
    using Reply = std::function<void(const QJsonValue &, const QString &)>;
    explicit BackendClient(QObject *parent = nullptr);
    void start(const QString &program, const QString &dataDirectory = {});
    qint64 call(const QString &method, const QJsonArray &params, QObject *owner, Reply callback, int timeout = 15000);
    void cancel(qint64 id);
    void respond(const QJsonValue &id, const QJsonValue &result);
    void respondError(const QJsonValue &id, const QString &message);
    void stop();
    bool running() const { return process.state() == QProcess::Running && !stopping; }
signals:
    void ready();
    void failed(const QString &message);
    void stopped();
    void notification(const QString &method, const QJsonObject &params);
    void request(const QString &method, const QJsonValue &id, const QJsonArray &params);
private:
    struct Pending { Reply callback; QTimer *timer; };
    QProcess process;
    QByteArray buffer;
    QHash<qint64, Pending> pending;
    qint64 nextId = 1;
    bool stopping = false;
    void send(const QJsonObject &message);
    void read();
    void failPending(const QString &message);
};
