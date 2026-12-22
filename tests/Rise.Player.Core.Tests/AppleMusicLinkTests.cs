using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class AppleMusicLinkTests
{
    [TestMethod]
    [DataRow("https://music.apple.com/us/playlist/todays-hits/pl.f4d106fed2bd41149aaacabb233eb5eb", "pl.f4d106fed2bd41149aaacabb233eb5eb", "us")]
    [DataRow("https://music.apple.com/gb/playlist/pl.u-8aAVZAmCNg6ZrP", "pl.u-8aAVZAmCNg6ZrP", "gb")]
    [DataRow("https://music.apple.com/us/playlist/favorites-mix/pl.pm-20e9f373919da7f9f4d2bb3d4b6e5f87", "pl.pm-20e9f373919da7f9f4d2bb3d4b6e5f87", "us")]
    [DataRow("https://music.apple.com/library/playlist/p.ZOAXxMLtRX3OYx", "p.ZOAXxMLtRX3OYx", "us")]
    public void TryParse_ReadsPlaylistsAndMixesWithOrWithoutSlug(string url, string expectedId, string expectedStorefront)
    {
        Assert.IsTrue(AppleMusicLink.TryParse(url, out var link));

        Assert.AreEqual(AppleMusicLinkKind.Playlist, link.Kind);
        Assert.AreEqual(expectedId, link.Id);
        Assert.AreEqual(expectedStorefront, link.Storefront);
    }

    [TestMethod]
    public void TryParse_AlbumLinkWithSongQueryIsASong()
    {
        Assert.IsTrue(AppleMusicLink.TryParse("https://music.apple.com/us/album/alone-again/1499378108?i=1499378115", out var link));

        Assert.AreEqual(AppleMusicLinkKind.Song, link.Kind);
        Assert.AreEqual("1499378115", link.Id);
        Assert.AreEqual("1499378115", link.LookupId);
    }

    [TestMethod]
    public void TryParse_AlbumLinkIgnoresNonNumericSongQuery()
    {
        Assert.IsTrue(AppleMusicLink.TryParse("https://music.apple.com/us/album/alone-again/1499378108?i=abc", out var link));

        Assert.AreEqual(AppleMusicLinkKind.Album, link.Kind);
        Assert.AreEqual("1499378108", link.Id);
    }

    [TestMethod]
    public void TryParse_ReadsStations()
    {
        Assert.IsTrue(AppleMusicLink.TryParse("https://music.apple.com/us/station/apple-music-1/ra.978194965", out var link));

        Assert.AreEqual(AppleMusicLinkKind.Station, link.Kind);
        Assert.IsNull(link.TracksApiPath);
        Assert.IsNull(link.LookupId);
    }

    [TestMethod]
    [DataRow("https://music.apple.com.evil.example/us/album/x/1")]
    [DataRow("https://music.apple.com/us/browse")]
    [DataRow("https://music.apple.com/us/playlist/todays-hits")]
    [DataRow("https://music.apple.com/us/album/name/not-an-id")]
    [DataRow("https://music.apple.com/us/playlist/x/pl.bad'id")]
    [DataRow("applemusic://song/123")]
    [DataRow("not a url")]
    public void TryParse_RejectsLinksWithoutAPlayableId(string url)
    {
        Assert.IsFalse(AppleMusicLink.TryParse(url, out _));
    }

    [TestMethod]
    [DataRow("https://music.apple.com/us/playlist/todays-hits/pl.abc", "catalog/us/playlists/pl.abc/tracks")]
    [DataRow("https://music.apple.com/library/playlist/p.abc", "me/library/playlists/p.abc/tracks")]
    [DataRow("https://music.apple.com/jp/album/name/123", "catalog/jp/albums/123/tracks")]
    [DataRow("https://music.apple.com/library/albums/l.abc", "me/library/albums/l.abc/tracks")]
    [DataRow("https://music.apple.com/us/song/name/456", "catalog/us/songs/456")]
    [DataRow("https://music.apple.com/us/artist/name/789", "catalog/us/artists/789/view/top-songs")]
    public void TracksApiPath_PointsAtTheCatalogOrLibrary(string url, string expectedPath)
    {
        Assert.IsTrue(AppleMusicLink.TryParse(url, out var link));

        Assert.AreEqual(expectedPath, link.TracksApiPath);
    }

    [TestMethod]
    public void LookupId_IsNullForPlaylistsAndLibraryItems()
    {
        Assert.IsTrue(AppleMusicLink.TryParse("https://music.apple.com/us/playlist/x/pl.abc", out var playlist));
        Assert.IsTrue(AppleMusicLink.TryParse("https://music.apple.com/library/albums/l.abc", out var libraryAlbum));

        Assert.IsNull(playlist.LookupId);
        Assert.IsNull(libraryAlbum.LookupId);
        Assert.IsTrue(libraryAlbum.IsLibrary);
    }

    [TestMethod]
    [DataRow("1499378115")]
    [DataRow("i.KoqXXOJfKMMBPq")]
    public void TrackUri_RoundTripsSongIds(string songId)
    {
        var path = AppleMusicTrackUri.Create(songId);

        Assert.IsTrue(AppleMusicTrackUri.TryGetSongId(path, out var parsed));
        Assert.AreEqual(songId, parsed);
    }

    [TestMethod]
    [DataRow("applemusic://song/")]
    [DataRow("applemusic://song/12a")]
    [DataRow("applemusic://song/1');alert(1)//")]
    [DataRow("applemusic://album/123")]
    [DataRow("https://music.apple.com/us/song/x/123")]
    [DataRow(null)]
    public void TrackUri_RejectsAnythingButASongId(string? path)
    {
        Assert.IsFalse(AppleMusicTrackUri.TryGetSongId(path, out _));
    }

    [TestMethod]
    public void TrackUri_RoundTripsStationIds()
    {
        var path = AppleMusicTrackUri.Create("ra.985484166");

        Assert.AreEqual("applemusic://station/ra.985484166", path);
        Assert.IsTrue(AppleMusicTrackUri.TryParse(path, out var kind, out var id));
        Assert.AreEqual(AppleMusicItemKind.Station, kind);
        Assert.AreEqual("ra.985484166", id);
        Assert.IsFalse(AppleMusicTrackUri.TryGetSongId(path, out _));
    }

    [TestMethod]
    public void TrackUri_ParsesSongsAsSongs()
    {
        Assert.IsTrue(AppleMusicTrackUri.TryParse("applemusic://song/1499378115", out var kind, out var id));
        Assert.AreEqual(AppleMusicItemKind.Song, kind);
        Assert.AreEqual("1499378115", id);
    }

    [TestMethod]
    [DataRow("applemusic://station/123")]
    [DataRow("applemusic://station/ra.1');alert(1)//")]
    [DataRow("applemusic://song/ra.123")]
    public void TrackUri_RejectsInvalidStations(string path)
    {
        Assert.IsFalse(AppleMusicTrackUri.TryGetStationId(path, out _));
        Assert.IsFalse(AppleMusicTrackUri.IsAppleMusicTrack(path));
    }

    [TestMethod]
    public void StationApiPath_ReadsTheCatalogStation()
    {
        Assert.IsTrue(AppleMusicLink.TryParse("https://music.apple.com/gb/station/chill/ra.1234", out var link));
        Assert.AreEqual("catalog/gb/stations/ra.1234", link.StationApiPath);
        Assert.IsNull(link.TracksApiPath);
    }

    [TestMethod]
    public void TrackUri_CreateRejectsInvalidIds()
    {
        Assert.ThrowsExactly<System.ArgumentException>(() => AppleMusicTrackUri.Create("pl.abc"));
    }

    [TestMethod]
    [DataRow("https://music.apple.com/gb/playlist/todays-hits/pl.abc", "catalog/gb/playlists/pl.abc")]
    [DataRow("https://music.apple.com/library/playlist/p.abc", "me/library/playlists/p.abc")]
    [DataRow("https://music.apple.com/us/album/name/123", null)]
    public void PlaylistApiPath_PointsAtThePlaylistItself(string url, string? expectedPath)
    {
        Assert.IsTrue(AppleMusicLink.TryParse(url, out var link));

        Assert.AreEqual(expectedPath, link.PlaylistApiPath);
    }

    [TestMethod]
    public void SongUrl_RoundTripsThroughTheParser()
    {
        Assert.IsTrue(AppleMusicLink.TryParse(AppleMusicLink.SongUrl("1440833098", "gb"), out var catalog));
        Assert.AreEqual(new AppleMusicLink(AppleMusicLinkKind.Song, "1440833098", "gb"), catalog);
        Assert.IsTrue(AppleMusicLink.TryParse(AppleMusicLink.SongUrl("i.abc123", "gb"), out var library));
        Assert.AreEqual(AppleMusicLinkKind.Song, library.Kind);
        Assert.AreEqual("i.abc123", library.Id);
    }

    [TestMethod]
    [DataRow("https://music.apple.com/us/music-video/bad-guy/1445864491", "1445864491", "us")]
    [DataRow("https://music.apple.com/gb/music-video/1445864491", "1445864491", "gb")]
    public void TryParse_ReadsMusicVideos(string url, string expectedId, string expectedStorefront)
    {
        Assert.IsTrue(AppleMusicLink.TryParse(url, out var link));

        Assert.AreEqual(new AppleMusicLink(AppleMusicLinkKind.MusicVideo, expectedId, expectedStorefront), link);
        Assert.AreEqual($"catalog/{expectedStorefront}/music-videos/{expectedId}", link.MusicVideoApiPath);
        // A video is watched: it is neither a list of songs nor something the public song lookup knows.
        Assert.IsNull(link.TracksApiPath);
        Assert.IsNull(link.LookupId);
    }

    [TestMethod]
    public void TryParse_RejectsAMusicVideoWithoutACatalogId()
    {
        Assert.IsFalse(AppleMusicLink.TryParse("https://music.apple.com/us/music-video/bad-guy/i.abc123", out _));
    }

    [TestMethod]
    public void MusicVideoApiPath_IsNullForOtherLinks()
    {
        Assert.IsTrue(AppleMusicLink.TryParse("https://music.apple.com/us/album/name/123", out var link));

        Assert.IsNull(link.MusicVideoApiPath);
    }

    [TestMethod]
    public void MusicVideoUrl_RoundTripsThroughTheParser()
    {
        Assert.IsTrue(AppleMusicLink.TryParse(AppleMusicLink.MusicVideoUrl("1445864491", "gb"), out var link));

        Assert.AreEqual(new AppleMusicLink(AppleMusicLinkKind.MusicVideo, "1445864491", "gb"), link);
    }
}
