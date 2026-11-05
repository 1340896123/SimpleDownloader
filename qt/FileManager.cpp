#include "FileManager.h"
#include <QDir>
#include <QObject>
#include <QThread>
#include <memory>
#include <utility>
#ifdef Q_OS_WIN
#define NOMINMAX
#include <windows.h>
#include <shlobj.h>
#endif

namespace {
bool revealPath(const QString &path)
{
#ifdef Q_OS_WIN
    if (FAILED(CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED | COINIT_DISABLE_OLE1DDE))) return false;
    const auto nativePath = QDir::toNativeSeparators(path).toStdWString();
    auto *item = ILCreateFromPathW(nativePath.c_str());
    const bool selected = item && SUCCEEDED(SHOpenFolderAndSelectItems(item, 0, nullptr, 0));
    if (item) ILFree(item);
    CoUninitialize();
    return selected;
#else
    Q_UNUSED(path);
    return false;
#endif
}
}

void FileManager::reveal(const QString &path, QObject *context, std::function<void(bool)> finished)
{
    auto result = std::make_shared<bool>(false);
    auto *thread = QThread::create([path, result] { *result = revealPath(path); });
    QObject::connect(thread, &QThread::finished, context, [result, finished = std::move(finished)] { finished(*result); });
    QObject::connect(thread, &QThread::finished, thread, &QObject::deleteLater);
    thread->start();
}
