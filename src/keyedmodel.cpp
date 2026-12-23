#include "keyedmodel.h"

QVariant KeyedModel::data(const QModelIndex &index, int role) const {
    if (role != Qt::UserRole || !index.isValid() || index.row() >= m_entries.size())
        return {};
    return m_entries[index.row()];
}

void KeyedModel::sync(const QList<QVariantMap> &entries) {
    auto find = [](const QList<QVariantMap> &in, const QVariant &id) {
        for (int i = 0; i < in.size(); ++i)
            if (in[i]["id"] == id)
                return i;
        return -1;
    };
    for (int row = int(m_entries.size()) - 1; row >= 0; --row) {
        if (find(entries, m_entries[row]["id"]) < 0) {
            beginRemoveRows({}, row, row);
            m_entries.removeAt(row);
            endRemoveRows();
        }
    }
    for (const QVariantMap &entry : entries) {
        const int row = find(m_entries, entry["id"]);
        if (row < 0) {
            const int end = int(m_entries.size());
            beginInsertRows({}, end, end);
            m_entries << entry;
            endInsertRows();
        } else if (m_entries[row] != entry) {
            m_entries[row] = entry;
            emit dataChanged(index(row), index(row));
        }
    }
}
