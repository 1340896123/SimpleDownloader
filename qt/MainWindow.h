#pragma once
#include "BackendClient.h"
#include "DownloadModel.h"
#include <QMainWindow>
#include <QPointer>
#include <QTimer>

class QAction;
class QLabel;
class QLineEdit;
class QMenu;
class QMessageBox;
class QPlainTextEdit;
class QPushButton;
class QSpinBox;
class QStackedWidget;
class QTableView;
class QToolButton;
class DownloadOperation;

class MainWindow : public QMainWindow
{
    Q_OBJECT
public:
    explicit MainWindow(BackendClient &client, QWidget *parent = nullptr);
    void refresh();
protected:
    void closeEvent(QCloseEvent *event) override;
    bool eventFilter(QObject *watched, QEvent *event) override;
private:
    BackendClient &client;
    DownloadModel model;
    DownloadFilter filter;
    QTimer poll;
    QTableView *table;
    QStackedWidget *stack;
    QLineEdit *search;
    QSpinBox *parallel;
    QLabel *heading, *summary, *notice, *speedValue, *runningValue, *doneValue, *failedValue, *detailTitle, *footer;
    QLabel *emptyTitle, *emptyHint, *selectionHint;
    QLineEdit *detailName, *detailDirectory, *detailSource, *detailError;
    QWidget *detailBody, *errorRow;
    QToolButton *transferToggle;
    QPlainTextEdit *details;
    QPushButton *add, *pause, *resume, *remove, *folder, *pauseAll, *resumeAll, *clear, *emptyAction, *emptySecondary;
    QPushButton *copyLink;
    QAction *copyLinkAction, *copyNameAction, *copyPathAction;
    QMenu *taskMenu = nullptr;
    QAction *openFileAction;
    QList<QPair<QAction *, QPushButton *>> menuButtons;
    QString menuTaskId;
    QList<QPushButton *> navigation;
    QString defaultDirectory, version;
    bool fetching = false, closing = false, shutdownComplete = false, available = false, serviceFailed = false;
    bool removing = false;
    QPointer<QMessageBox> removalDialog;
    QPointer<DownloadOperation> commandOperation;
    int currentCategory = 0;
    QJsonObject selected() const;
    void applyState(const QJsonObject &state);
    void updateSelection();
    void updateEmpty();
    void showTaskMenu(const QPoint &position, bool keyboard = false);
    void updateTaskMenu();
    void command(const QString &action, const QString &id = {});
    void removeRecord(const QString &id);
    void finishRemoval(const QString &id, bool deletePhysical);
    void createDownload();
    void openDownloadedFile(const QJsonObject &item);
    void openDirectory();
    void copyTaskValue(const QString &key, const QString &message);
    void showError(const QString &message);
};
