using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Data;
using Rise.Library;
using Windows.Foundation;

namespace Rise.App.Player;

/// <summary>
/// Incremental, SQLite-backed virtualizing collection that fetches pre-paged slices from <see cref="LibraryIndexer.QueryPage"/>
/// so large libraries avoid materializing all rows at once.
/// </summary>
public sealed partial class PagedLibraryCollection<T> : IList<T>, IList, INotifyCollectionChanged, ISupportIncrementalLoading
{
    private readonly LibraryIndexer indexer;
    private readonly Func<IndexedMediaItem, T> projector;
    private readonly string? search;
    private readonly int pageSize;
    private readonly List<T> loaded = new();
    private int totalCount = int.MaxValue;
    private bool isLoading;

    public PagedLibraryCollection(
        LibraryIndexer indexer,
        Func<IndexedMediaItem, T> projector,
        string? search = null,
        int pageSize = 100)
    {
        this.indexer = indexer;
        this.projector = projector;
        this.search = search;
        this.pageSize = Math.Max(1, pageSize);
    }

    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    public bool HasMoreItems => loaded.Count < totalCount;

    public IAsyncOperation<LoadMoreItemsResult> LoadMoreItemsAsync(uint count) =>
        LoadPageAsync((int)Math.Max(count, (uint)pageSize)).AsAsyncOperation();

    private async Task<LoadMoreItemsResult> LoadPageAsync(int requestedCount)
    {
        if (isLoading || !HasMoreItems) return new LoadMoreItemsResult { Count = 0 };
        isLoading = true;
        try
        {
            var offset = loaded.Count;
            var (items, total) = await Task.Run(() =>
            {
                var page = indexer.QueryPage(offset, requestedCount, search, out var count);
                var projected = new List<T>(page.Count);
                foreach (var item in page) projected.Add(projector(item));
                return (projected, count);
            });

            totalCount = total;
            if (items.Count == 0) return new LoadMoreItemsResult { Count = 0 };

            var startIndex = loaded.Count;
            loaded.AddRange(items);
            CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, items, startIndex));
            return new LoadMoreItemsResult { Count = (uint)items.Count };
        }
        finally
        {
            isLoading = false;
        }
    }

    public int Count => loaded.Count;
    public bool IsReadOnly => true;
    public bool IsFixedSize => false;
    public bool IsSynchronized => false;
    public object SyncRoot => this;

    public T this[int index]
    {
        get => loaded[index];
        set => throw new NotSupportedException();
    }

    object? IList.this[int index]
    {
        get => loaded[index];
        set => throw new NotSupportedException();
    }

    public int IndexOf(T item) => loaded.IndexOf(item);
    public bool Contains(T item) => loaded.Contains(item);
    public void CopyTo(T[] array, int arrayIndex) => loaded.CopyTo(array, arrayIndex);
    public IEnumerator<T> GetEnumerator() => loaded.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => loaded.GetEnumerator();
    public int Add(object? value) => throw new NotSupportedException();
    public void Add(T item) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public bool Contains(object? value) => value is T t && loaded.Contains(t);
    public int IndexOf(object? value) => value is T t ? loaded.IndexOf(t) : -1;
    public void Insert(int index, T item) => throw new NotSupportedException();
    public void Insert(int index, object? value) => throw new NotSupportedException();
    public void Remove(object? value) => throw new NotSupportedException();
    public bool Remove(T item) => throw new NotSupportedException();
    public void RemoveAt(int index) => throw new NotSupportedException();
    public void CopyTo(Array array, int index) => ((ICollection)loaded).CopyTo(array, index);
}
