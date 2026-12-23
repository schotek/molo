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
    // Everything before the place is settled, so a row is only ever moved up.
    for (int place = 0; place < entries.size(); ++place) {
        const QVariantMap &entry = entries[place];
        const int row = find(m_entries, entry["id"]);
        if (row < 0) {
            beginInsertRows({}, place, place);
            m_entries.insert(place, entry);
            endInsertRows();
            continue;
        }
        if (row != place) {
            beginMoveRows({}, row, row, {}, place);
            m_entries.move(row, place);
            endMoveRows();
        }
        if (m_entries[place] != entry) {
            m_entries[place] = entry;
            emit dataChanged(index(place), index(place));
        }
    }
}
