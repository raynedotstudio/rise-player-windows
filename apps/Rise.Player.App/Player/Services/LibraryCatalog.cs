using System;
using Rise.Library;
using Rise.Library.Native;

namespace Rise.App.Player.Services;

// The browsable library the hub pages read: sections, scoped views and search, built in the Rust core.
// Built on first use and again after the index or the hidden list changes, so pages never rebuild it themselves.
internal sealed class LibraryCatalog : IDisposable
{
    private readonly LibraryIndexer indexer;
    private readonly object gate = new();
    private RiseHubCatalog? current;
    private bool disposed;

    internal LibraryCatalog(LibraryIndexer indexer)
    {
        this.indexer = indexer;
        indexer.IndexChanged += OnSourceChanged;
        LibraryHiddenStore.Changed += OnSourceChanged;
    }

    // Raised after the catalog is invalidated, so open pages can re-read it.
    internal event EventHandler? Changed;

    // The current catalog, or null when the index cannot be read (the failure is logged and retried on next use).
    internal RiseHubCatalog? Current
    {
        get
        {
            lock (gate)
            {
                if (disposed) return null;
                if (current is not null) return current;
                try
                {
                    return current = indexer.OpenCatalog(LibraryHiddenStore.Paths);
                }
                catch (RiseCoreException ex)
                {
                    AppLog.Append("library.log", $"Could not build the library catalog: {ex}");
                    return null;
                }
            }
        }
    }

    // A call already running on the old catalog finishes safely: its handle is released only after the call returns.
    private void OnSourceChanged(object? sender, EventArgs e)
    {
        lock (gate)
        {
            current?.Dispose();
            current = null;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        indexer.IndexChanged -= OnSourceChanged;
        LibraryHiddenStore.Changed -= OnSourceChanged;
        lock (gate)
        {
            disposed = true;
            current?.Dispose();
            current = null;
        }
    }
}
