using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace WSLCC.App.ViewModels;

/// <summary>
/// An <see cref="ObservableCollection{T}"/> that swaps its whole content with one change
/// notification, so a list bound to it lays out once instead of once per row.
/// </summary>
public sealed class BulkObservableCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IEnumerable<T> items)
    {
        Items.Clear();
        foreach (var item in items)
            Items.Add(item);

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
