using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Rise.App.Player;

/// <summary>
/// Holds display metadata for remote tracks by their queue path, and caches their artwork for the session.
/// Artwork requests for the same URL are coalesced so an album's shared cover is downloaded once.
/// </summary>
internal static class RemoteTrackRegistry
{
    private const int MaxArtworkBytes = 8 * 1024 * 1024;
    private const int MaxCachedArtwork = 64;
    private static readonly ConcurrentDictionary<string, RemoteTrackInfo> Tracks = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, byte[]> Artwork = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, Task<byte[]?>> ArtworkTasks = new(StringComparer.Ordinal);
    private static readonly System.Collections.Concurrent.ConcurrentQueue<string> ArtworkOrder = new();

    internal static void Register(string path, RemoteTrackInfo info) => Tracks[path] = info;

    internal static bool TryGet(string path, out RemoteTrackInfo info) => Tracks.TryGetValue(path, out info!);

    internal static byte[]? GetCachedArtwork(string path) =>
        Tracks.TryGetValue(path, out var info) && info.ArtworkUrl is not null && Artwork.TryGetValue(info.ArtworkUrl, out var data)
            ? data
            : null;

    internal static Task<byte[]?> GetArtworkAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!Tracks.TryGetValue(path, out var info) || info.ArtworkUrl is null)
            return Task.FromResult<byte[]?>(null);
        if (Artwork.TryGetValue(info.ArtworkUrl, out var cached))
            return Task.FromResult<byte[]?>(cached);

        // Started off this thread, so the download is registered before it can finish and take itself off the list.
        var task = ArtworkTasks.GetOrAdd(info.ArtworkUrl, static url => Task.Run(() => FetchArtworkAsync(url)));
        return cancellationToken.CanBeCanceled ? task.WaitAsync(cancellationToken) : task;
    }

    private static async Task<byte[]?> FetchArtworkAsync(string url)
    {
        try
        {
            // Covers whose links expire are saved with the library and read from there.
            var data = Uri.TryCreate(url, UriKind.Absolute, out var address) && address.IsFile
                ? await File.ReadAllBytesAsync(address.LocalPath).ConfigureAwait(false)
                : await StreamingHttp.GetBytesAsync(url, MaxArtworkBytes).ConfigureAwait(false);
            if (data is { Length: > 0 })
            {
                if (Artwork.TryAdd(url, data))
                {
                    ArtworkOrder.Enqueue(url);
                    while (Artwork.Count > MaxCachedArtwork && ArtworkOrder.TryDequeue(out var oldest))
                        Artwork.TryRemove(oldest, out _);
                }
                return data;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
        }
        finally
        {
            // The picture itself is kept in Artwork while there is room. A download is only shared while it runs, so
            // a failed one can be tried again and a dropped picture does not stay in memory through its task.
            ArtworkTasks.TryRemove(url, out _);
        }
        return null;
    }
}
