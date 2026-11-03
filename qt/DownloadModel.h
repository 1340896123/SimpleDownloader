#pragma once
#include <QAbstractTableModel>
#include <QJsonArray>
#include <QJsonObject>
#include <QSortFilterProxyModel>
#include <QStyledItemDelegate>

QString bytes(double value);
class DownloadModel : public QAbstractTableModel
{
    Q_OBJECT
public:
    explicit DownloadModel(QObject *parent = nullptr) : QAbstractTableModel(parent) {}
    int rowCount(const QModelIndex &parent = {}) const override { return parent.isValid() ? 0 : rows.size(); }
    int columnCount(const QModelIndex &parent = {}) const override { return parent.isValid() ? 0 : 5; }
    QVariant data(const QModelIndex &index, int role = Qt::DisplayRole) const override;
    QVariant headerData(int section, Qt::Orientation orientation, int role) const override;
    void update(const QJsonArray &items);
    QJsonObject item(int row) const { return row >= 0 && row < rows.size() ? rows[row].toObject() : QJsonObject(); }
    QJsonArray items() const { return rows; }
private:
    QJsonArray rows;
};

class DownloadFilter : public QSortFilterProxyModel
{
public:
    explicit DownloadFilter(QObject *parent = nullptr) : QSortFilterProxyModel(parent) {}
    void setCategory(int value) { category = value; invalidateFilter(); }
    void setSearch(const QString &value) { search = value.trimmed(); invalidateFilter(); }
protected:
    bool filterAcceptsRow(int row, const QModelIndex &) const override;
private:
    int category = 0;
    QString search;
};

class ProgressDelegate : public QStyledItemDelegate
{
public:
    explicit ProgressDelegate(QObject *parent = nullptr) : QStyledItemDelegate(parent) {}
    void paint(QPainter *painter, const QStyleOptionViewItem &option, const QModelIndex &index) const override;
};
