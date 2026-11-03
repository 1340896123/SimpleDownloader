#include "DownloadModel.h"
#include <QApplication>
#include <QColor>
#include <QPainter>

QString bytes(double value)
{
    static const QStringList units { "B", "KB", "MB", "GB", "TB" };
    int unit = 0;
    while (value >= 1024 && unit < units.size() - 1) { value /= 1024; ++unit; }
    return QString::number(value, 'f', unit == 0 ? 0 : 1) + " " + units[unit];
}

QVariant DownloadModel::headerData(int section, Qt::Orientation orientation, int role) const
{
    if (orientation != Qt::Horizontal || role != Qt::DisplayRole) return {};
    return QStringList { tr("文件名称"), tr("状态"), tr("下载进度"), tr("速度"), tr("大小") }.value(section);
}

QVariant DownloadModel::data(const QModelIndex &index, int role) const
{
    if (!index.isValid()) return {};
    const auto row = item(index.row()); const auto progress = row["progress"].toObject();
    if (role == Qt::UserRole) return row;
    if (role == Qt::UserRole + 1) return row["percent"].toDouble();
    if (role == Qt::ToolTipRole) return row["name"].toString() + "\n" + row["source"].toString();
    if (role == Qt::ForegroundRole && index.column() == 1) {
        const int status = row["status"].toInt();
        return QColor(status == 4 ? "#15803D" : status == 5 ? "#B91C1C" : status == 1 ? "#2563EB" : "#475569");
    }
    if (role == Qt::DisplayRole) {
        switch (index.column()) {
        case 0: return row["name"].toString();
        case 1: return row["statusText"].toString();
        case 2: return QString::number(row["percent"].toDouble(), 'f', 1) + "%";
        case 3: return bytes(progress["speed"].toDouble()) + "/s";
        case 4: return progress["total"].toDouble() > 0 ? bytes(progress["downloaded"].toDouble()) + " / " + bytes(progress["total"].toDouble()) : tr("等待获取");
        }
    }
    return {};
}

void DownloadModel::update(const QJsonArray &items)
{
    bool same = rows.size() == items.size();
    for (int i = 0; same && i < rows.size(); ++i) same = rows[i].toObject()["id"] == items[i].toObject()["id"];
    if (!same) { beginResetModel(); rows = items; endResetModel(); }
    else if (rows != items) { rows = items; if (!rows.isEmpty()) emit dataChanged(index(0, 0), index(rows.size() - 1, 4)); }
}

bool DownloadFilter::filterAcceptsRow(int row, const QModelIndex &) const
{
    const auto item = static_cast<DownloadModel *>(sourceModel())->item(row);
    const int status = item["status"].toInt();
    const bool matches = category == 0 || (category == 1 && (status == 1 || status == 2)) ||
        (category == 2 && (status == 0 || status == 3)) || (category == 3 && status == 4) || (category == 4 && status == 5);
    return matches && (search.isEmpty() || item["name"].toString().contains(search, Qt::CaseInsensitive) || item["source"].toString().contains(search, Qt::CaseInsensitive));
}

void ProgressDelegate::paint(QPainter *painter, const QStyleOptionViewItem &option, const QModelIndex &index) const
{
    auto base = option; initStyleOption(&base, index); base.text.clear();
    QApplication::style()->drawControl(QStyle::CE_ItemViewItem, &base, painter);
    painter->save(); painter->setRenderHint(QPainter::Antialiasing);
    const QRectF track(option.rect.left() + 12, option.rect.center().y() + 8, option.rect.width() - 28, 5);
    const double percent = index.data(Qt::UserRole + 1).toDouble();
    painter->setPen(QColor("#334155"));
    painter->drawText(option.rect.adjusted(12, -8, -16, -8), Qt::AlignVCenter | Qt::AlignLeft, index.data().toString());
    painter->setPen(Qt::NoPen); painter->setBrush(QColor("#E2E8F0")); painter->drawRoundedRect(track, 2.5, 2.5);
    painter->setBrush(QColor(percent >= 100 ? "#16A34A" : "#2563EB"));
    if (percent > 0) painter->drawRoundedRect(QRectF(track.topLeft(), QSizeF(track.width() * percent / 100, track.height())), 2.5, 2.5);
    painter->restore();
}
