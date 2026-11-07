#pragma once
#include "BackendClient.h"
#include <QDialog>
#include <QPointer>

class QLabel;
class QLineEdit;
class QPlainTextEdit;
class QPushButton;
class QCheckBox;
class QComboBox;
class QProgressBar;
class QToolButton;

class DownloadConflictDialog : public QDialog
{
    Q_OBJECT
public:
    explicit DownloadConflictDialog(const QJsonObject &conflict, QWidget *parent = nullptr);
    QJsonObject resolution() const { return choice; }
private:
    QJsonObject choice;
};

// One asynchronous operation owns preflight, user choices, and final submission.
class DownloadOperation : public QObject
{
    Q_OBJECT
public:
    DownloadOperation(BackendClient &client, QWidget *parent);
    void add(const QJsonObject &options);
    void command(const QString &action, const QString &id);
    bool waitingForChoice() const { return !dialog.isNull(); }
    void cancel();
signals:
    void finished(const QJsonObject &state, const QString &error, bool cancelled);
private:
    BackendClient &client;
    QPointer<QWidget> window;
    QPointer<DownloadConflictDialog> dialog;
    QJsonObject options;
    QJsonArray resolutions;
    QString action, id;
    bool adding = false, done = false, recheckedAfterSubmit = false;
    QJsonArray parameters() const;
    void preflight();
    void submit();
    void finish(const QJsonObject &state = {}, const QString &error = {}, bool cancelled = false);
};

class NewDownloadDialog : public QDialog
{
    Q_OBJECT
public:
    NewDownloadDialog(BackendClient &client, const QString &directory, QWidget *parent = nullptr);
signals:
    void added(const QJsonObject &state, const QString &directory);
protected:
    void reject() override;
private:
    BackendClient &client;
    QPlainTextEdit *source;
    QLineEdit *destination, *fileName, *proxyUrl, *proxyToken;
    QCheckBox *useProxy;
    QLabel *hint, *error, *nameHint, *proxyStatus;
    QWidget *formBody, *proxyBody;
    QToolButton *proxyToggle;
    QPushButton *submit, *quickConnect, *cancelAdd;
    bool busy = false;
    QPointer<DownloadOperation> operation;
    void refreshInputs();
    void addDownloads();
};

class CloudflareDialog : public QDialog
{
    Q_OBJECT
public:
    CloudflareDialog(BackendClient &client, const QString &url, const QString &token, QWidget *parent = nullptr);
signals:
    void connected(const QJsonObject &connection);
protected:
    void reject() override;
private:
    BackendClient &client;
    QString url, token;
    QLabel *status;
    QPlainTextEdit *explanation;
    QProgressBar *progress;
    QComboBox *accounts;
    QPushButton *confirm, *retry, *cancelButton;
    QJsonValue accountRequest;
    qint64 requestId = 0;
    bool busy = false, cancelling = false;
    void connectProxy();
};

class UpdateDialog : public QDialog
{
    Q_OBJECT
public:
    UpdateDialog(BackendClient &client, const QString &currentVersion, QWidget *parent = nullptr);
private:
    BackendClient &client;
    QLabel *status, *description;
    QPlainTextEdit *notes;
    QPushButton *retry, *download;
    QString downloadUrl;
    qint64 requestId = 0;
    void check();
};
