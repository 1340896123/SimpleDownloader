#pragma once
#include "BackendClient.h"
#include "DownloadModel.h"
#include <QMainWindow>
#include <QTimer>

class QLabel;
class QLineEdit;
class QPlainTextEdit;
class QPushButton;
class QSpinBox;
class QStackedWidget;
class QTableView;

class MainWindow : public QMainWindow
{
    Q_OBJECT
public:
    explicit MainWindow(BackendClient &client, QWidget *parent = nullptr);
    void refresh();
protected:
    void closeEvent(QCloseEvent *event) override;
private:
    BackendClient &client;
    DownloadModel model;
    DownloadFilter filter;
    QTimer poll;
    QTableView *table;
    QStackedWidget *stack;
    QLineEdit *search;
    QSpinBox *parallel;
    QLabel *heading, *summary, *notice, *speedValue, *runningValue, *doneValue, *detailTitle, *footer;
    QPlainTextEdit *details;
    QPushButton *add, *pause, *resume, *remove, *folder, *pauseAll, *resumeAll, *clear;
    QList<QPushButton *> navigation;
    QString defaultDirectory, version;
    bool fetching = false, closing = false, shutdownComplete = false, available = false;
    QJsonObject selected() const;
    void applyState(const QJsonObject &state);
    void updateSelection();
    void updateEmpty();
    void command(const QString &action, const QString &id = {});
    void createDownload();
    void openDirectory();
    void showError(const QString &message);
};
