#pragma once

#include <QAbstractListModel>
#include <QVariantMap>

// Rows that keep their identity: a new set of entries is matched to the old
// one by its "id", so a view keeps the delegates of what stayed. That is what
// lets a terminal live on while the layout around it changes.
class KeyedModel : public QAbstractListModel {
    Q_OBJECT

public:
    using QAbstractListModel::QAbstractListModel;

    int rowCount(const QModelIndex &parent = {}) const override { return parent.isValid() ? 0 : int(m_entries.size()); }
    QVariant data(const QModelIndex &index, int role) const override;
    QHash<int, QByteArray> roleNames() const override { return {{Qt::UserRole, "entry"}}; }

    void sync(const QList<QVariantMap> &entries);

private:
    QList<QVariantMap> m_entries;
};
