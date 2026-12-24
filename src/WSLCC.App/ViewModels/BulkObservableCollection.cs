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
        // Read before the list is emptied: the new content may be made from the old one.
        var content = items.ToList();
        Items.Clear();
        foreach (var item in content)
            Items.Add(item);

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
