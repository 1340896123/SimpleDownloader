#pragma once
#include <QString>
#include <functional>

class QObject;

namespace FileManager {
// Opens the parent folder and selects path. The callback runs on context's thread
// and is discarded if context is destroyed before the shell operation finishes.
void reveal(const QString &path, QObject *context, std::function<void(bool)> finished);
}
