using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace SequenceTraceExplorer.Common
{
    public sealed class BulkObservableCollection<T> : ObservableCollection<T>
    {
        public void ReplaceAll(IReadOnlyList<T> items)
        {
            CheckReentrancy();

            Items.Clear();
            if (Items is List<T> list && list.Capacity < items.Count)
            {
                list.Capacity = items.Count;
            }

            for (int i = 0; i < items.Count; i++)
            {
                Items.Add(items[i]);
            }

            OnPropertyChanged(new PropertyChangedEventArgs("Count"));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }
}
