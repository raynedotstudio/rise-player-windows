using System;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class DeezerLinksTests
{
    [TestMethod]
    public void ApiUrl_SearchesForTheFirstArtistAndTheTitle()
    {
        Assert.AreEqual("https://api.deezer.com/search/track?q=" + Uri.EscapeDataString("artist:\"Clean Bandit\" track:\"Say  Hi\"") + "&limit=10",
            DeezerLinks.ApiUrl(DeezerItemKind.Track, "Say \"Hi\"", "Clean Bandit, Sean Paul & Anne-Marie"));
        Assert.AreEqual("https://api.deezer.com/search/album?q=album%3A%22Hits%22&limit=10", DeezerLinks.ApiUrl(DeezerItemKind.Album, "Hits", ""));
        Assert.AreEqual("https://api.deezer.com/search/artist?q=Dua%20Lipa&limit=10", DeezerLinks.ApiUrl(DeezerItemKind.Artist, "Dua Lipa", ""));
        Assert.AreEqual("https://www.deezer.com/search/a%20%26%20b", DeezerLinks.SearchPage(" a & b "));
    }

    [TestMethod]
    public void Find_TakesTheResultWithTheSameTitleAndArtist()
    {
        using var songs = JsonDocument.Parse("""
            {"data":[
              {"title":"Levitating (Remix)","link":"https://www.deezer.com/track/1","artist":{"name":"Dua Lipa"}},
              {"title":"Levitating","link":"https://www.deezer.com/track/2","artist":{"name":"Someone Else"}},
              {"title":"Levitating","link":"https://elsewhere.example/track/3","artist":{"name":"Dua Lipa"}},
              {"title":"levitating","link":"https://www.deezer.com/track/4","artist":{"name":"Dua Lipa"}}]}
            """);
        Assert.AreEqual("https://www.deezer.com/track/4", DeezerLinks.Find(songs.RootElement, DeezerItemKind.Track, "Levitating", "Dua Lipa feat. DaBaby"));
        Assert.IsNull(DeezerLinks.Find(songs.RootElement, DeezerItemKind.Track, "Physical", "Dua Lipa"));

        using var artists = JsonDocument.Parse("""{"data":[{"name":"Dua Lipa","link":"https://www.deezer.com/artist/5"}]}""");
        Assert.AreEqual("https://www.deezer.com/artist/5", DeezerLinks.Find(artists.RootElement, DeezerItemKind.Artist, "dua lipa", ""));
        using var error = JsonDocument.Parse("""{"error":{"code":4}}""");
        Assert.IsNull(DeezerLinks.Find(error.RootElement, DeezerItemKind.Artist, "Dua Lipa", ""));
    }
}
