using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace Rise.App.Player.Services;

/// <summary>Pictures of the artists that play: a photo from Apple Music, and more of them from Spotify while it is signed in.</summary>
internal static class ArtistPictures
{
    private static readonly string[] Joins = [", ", " & ", " feat. ", " ft. ", " featuring ", " with ", " x "];
    private static readonly ConcurrentDictionary<string, Uri[]> Known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>One photo of the artist; null when there is none.</summary>
    internal static async Task<Uri?> PhotoAsync(string? artist)
    {
        foreach (var name in NamesIn(artist))
            if (await ArtistCardArtwork.LoadAsync(name, ApplePicture.Photo, PlayerSettingsStore.Instance, RequestPriority.Page) is { } photo) return photo;
        return null;
    }

    /// <summary>
    /// All there are of these artists, by turns so that each is seen as often as the others. None while pictures from the
    /// internet are turned off.
    /// </summary>
    internal static async Task<Uri[]> AllAsync(IEnumerable<string> artists)
    {
        if (!PlayerSettingsStore.Instance.InternetArtistArt) return [];
        var asked = artists.Select(OfAsync).ToArray();
        // When one fails, the others still have theirs.
        try { await Task.WhenAll(asked); }
        catch (Exception ex) when (asked.Any(one => one is { IsCompletedSuccessfully: true, Result.Length: > 0 }))
        {
            AppLog.Append("visualiser.log", $"Not every artist has pictures: {ex.Message}");
        }
        var galleries = asked.Where(one => one is { IsCompletedSuccessfully: true, Result.Length: > 0 }).Select(one => one.Result).ToArray();
        if (galleries.Length == 0) return [];
        // Those with fewer start over.
        return [.. Enumerable.Range(0, galleries.Max(gallery => gallery.Length)).SelectMany(i => galleries.Select(gallery => gallery[i % gallery.Length]))];
    }

    private static async Task<Uri[]> OfAsync(string artist)
    {
        if (Known.TryGetValue(artist, out var known)) return known;
        var photo = PhotoAsync(artist);
        Uri[] gallery = [];
        foreach (var name in NamesIn(artist))
        {
            gallery = [.. (await StreamingShell.Client.ArtistPicturesAsync(name) ?? []).Select(url => new Uri(url))];
            if (gallery.Length > 0) break;
        }
        var all = (await photo is { } first ? gallery.Append(first) : gallery).ToArray();
        // It may only have been the connection.
        if (all.Length > 0) Known[artist] = all;
        return all;
    }

    /// <summary>The cover as a picture; null without one.</summary>
    internal static async Task<ImageSource?> CoverAsync(byte[]? cover, int width)
    {
        if (cover is not { Length: > 0 }) return null;
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(cover);
            await writer.StoreAsync();
        }
        stream.Seek(0);
        var picture = new BitmapImage { DecodePixelWidth = width };
        await picture.SetSourceAsync(stream);
        return picture;
    }

    // The credit as it is, as some bands have such a word in their name, and then the first artist in it.
    private static IEnumerable<string> NamesIn(string? artist)
    {
        if (string.IsNullOrWhiteSpace(artist)) yield break;
        yield return artist;
        var ends = Joins.Select(join => artist.IndexOf(join, StringComparison.OrdinalIgnoreCase)).Where(at => at > 0).ToArray();
        if (ends.Length > 0) yield return artist[..ends.Min()].Trim();
    }
}
