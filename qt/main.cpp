#include "BackendClient.h"
#include "MainWindow.h"
#include "Theme.h"
#include <QApplication>
#include <QCommandLineParser>
#include <QDir>
#include <QIcon>

int main(int argc, char *argv[])
{
    QApplication app(argc, argv);
    app.setApplicationName("SimpleDownloader"); app.setApplicationVersion(APP_VERSION); app.setOrganizationName("SimpleDownloader");
    applyTheme(app);
    QCommandLineParser parser; parser.setApplicationDescription("简易下载器 · Qt + .NET"); parser.addHelpOption(); parser.addVersionOption();
    parser.addOption({"backend", "Path to the .NET backend executable", "path"});
    parser.addOption({"data-directory", "Isolated history and proxy settings directory", "path"});
    parser.process(app);
    BackendClient client;
    MainWindow window(client);
    app.setWindowIcon(QIcon(":/icons/Thunder.ico"));
    window.show();
    client.start(parser.isSet("backend") ? parser.value("backend") : QDir(QCoreApplication::applicationDirPath()).filePath("SimpleDownloader.Backend.exe"), parser.value("data-directory"));
    return app.exec();
}
