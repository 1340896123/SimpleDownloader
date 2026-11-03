#pragma once
#include "BackendClient.h"
#include <QDialog>

class QLabel;
class QLineEdit;
class QPlainTextEdit;
class QPushButton;
class QCheckBox;
class QComboBox;
class QProgressBar;
class QToolButton;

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
