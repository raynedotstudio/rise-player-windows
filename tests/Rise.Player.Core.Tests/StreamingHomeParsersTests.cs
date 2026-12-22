using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.App.Player;

namespace Rise.Player.Core.Tests;

[TestClass]
public sealed class StreamingHomeParsersTests
{
    [TestMethod]
    public void SpotifyParseProfile_ExtractsDisplayNameProductAndAvatar()
    {
        const string json = """
        {
          "id": "user123",
          "display_name": "Alex",
          "product": "premium",
          "images": [ { "url": "https://i.scdn.co/image/avatar.jpg" } ]
        }
        """;

        var profile = SpotifyHomeParser.ParseProfile(json);

        Assert.IsTrue(profile.IsSignedIn);
        Assert.AreEqual(StreamingProvider.Spotify, profile.Provider);
        Assert.AreEqual("Alex", profile.DisplayName);
        Assert.AreEqual("Spotify Premium", profile.Subtitle);
        Assert.AreEqual("https://i.scdn.co/image/avatar.jpg", profile.AvatarUrl);
    }

    [TestMethod]
    public void SpotifyParseTracks_DeduplicatesPlayHistoryAndParsesDuration()
    {
        const string json = """
        {
          "items": [
            {
              "track": {
                "id": "t1",
                "name": "Track One",
                "duration_ms": 185000,
                "artists": [ { "name": "Artist A" }, { "name": "Artist B" } ],
                "album": { "name": "Album X", "release_date": "2024-05-10", "images": [ { "url": "https://img/1.jpg" } ] },
                "external_urls": { "spotify": "https://open.spotify.com/track/t1" }
              }
            },
            {
              "track": {
                "id": "t1",
                "name": "Track One",
                "duration_ms": 185000,
                "artists": [ { "name": "Artist A" } ]
              }
            }
          ]
        }
        """;

        var tracks = SpotifyHomeParser.ParseTracks(json, wrappedInPlayHistory: true);

        Assert.AreEqual(1, tracks.Count);
        Assert.AreEqual("Track One", tracks[0].Title);
        Assert.AreEqual("Artist A, Artist B", tracks[0].Subtitle);
        Assert.AreEqual(TimeSpan.FromSeconds(185), tracks[0].Duration);
        Assert.AreEqual(2024u, tracks[0].Year);
        Assert.AreEqual("https://open.spotify.com/track/t1", tracks[0].ExternalUrl);
    }

    [TestMethod]
    public void AppleMusicParseRecommendations_ParsesShelvesAndScalesArtwork()
    {
        const string json = """
        {
          "data": [
            {
              "attributes": { "title": { "stringForDisplay": "Top Picks for You" } },
              "relationships": {
                "contents": {
                  "data": [
                    {
                      "id": "123",
                      "type": "albums",
                      "attributes": {
                        "name": "Midnight",
                        "artistName": "Luna",
                        "trackCount": 12,
                        "releaseDate": "2023-11-01",
                        "artwork": { "url": "https://is1-ssl.mzstatic.com/image/thumb/{w}x{h}bb.jpg" }
                      }
                    }
                  ]
                }
              }
            }
          ]
        }
        """;

        var sections = AppleMusicHomeParser.ParseRecommendations(json);

        Assert.AreEqual(1, sections.Count);
        Assert.AreEqual("Top Picks for You", sections[0].Title);
        Assert.AreEqual(StreamingSectionLayout.HorizontalCards, sections[0].Layout);
        Assert.AreEqual(1, sections[0].Items.Count);
        Assert.AreEqual("Midnight", sections[0].Items[0].Title);
        Assert.AreEqual("https://is1-ssl.mzstatic.com/image/thumb/600x600bb.jpg", sections[0].Items[0].ArtworkUrl);
        Assert.AreEqual(12, sections[0].Items[0].TrackCount);
        Assert.AreEqual(2023u, sections[0].Items[0].Year);
    }

    private static StreamingHomeItem ShelfItem(StreamingItemKind kind) =>
        new("1", "Item", "", null, null, null, TimeSpan.Zero, 0, 0, kind, StreamingProvider.AppleMusic);

    [TestMethod]
    public void AppleMusicShelfLayout_FollowsAppleDisplayKind()
    {
        StreamingHomeItem[] albums = [ShelfItem(StreamingItemKind.Album)];
        Assert.AreEqual((StreamingSectionLayout.HorizontalCards, StreamingCardSize.Large), AppleMusicHomeParser.ShelfLayout("MusicSuperHeroShelf", albums, 3));
        Assert.AreEqual((StreamingSectionLayout.TrackList, StreamingCardSize.Small), AppleMusicHomeParser.ShelfLayout("MusicTrackLockupShelf", albums, 0));
        Assert.AreEqual((StreamingSectionLayout.HorizontalCards, StreamingCardSize.Small), AppleMusicHomeParser.ShelfLayout("MusicCircleCoverShelf", albums, 0));
        Assert.AreEqual((StreamingSectionLayout.HorizontalCards, StreamingCardSize.Medium), AppleMusicHomeParser.ShelfLayout("MusicCoverShelf", albums, 0));
    }

    [TestMethod]
    public void AppleMusicShelfLayout_WithoutDisplayKind_FollowsContents()
    {
        StreamingHomeItem[] songs = [ShelfItem(StreamingItemKind.Track)];
        StreamingHomeItem[] albums = [ShelfItem(StreamingItemKind.Album)];
        Assert.AreEqual(StreamingSectionLayout.TrackList, AppleMusicHomeParser.ShelfLayout(null, songs, 2).Layout);
        Assert.AreEqual(StreamingCardSize.Large, AppleMusicHomeParser.ShelfLayout(null, albums, 0).Size);
        Assert.AreEqual(StreamingCardSize.Medium, AppleMusicHomeParser.ShelfLayout(null, albums, 1).Size);
    }

    [TestMethod]
    public void AppleMusicParseAmpResources_LinksLibraryPlaylistsToTheLibrary()
    {
        const string json = """
            { "data": [ { "id": "p.ZOAXxMLtRX3OYx", "type": "library-playlists", "attributes": {
                "name": "Road Trip",
                "playParams": { "id": "p.ZOAXxMLtRX3OYx", "kind": "playlist", "isLibrary": true, "globalId": "pl.u-8aAVZAmCNg6ZrP" } } } ] }
            """;

        var item = AppleMusicHomeParser.ParseAmpResources(json, StreamingItemKind.Playlist, "gb")[0];

        Assert.AreEqual("https://music.apple.com/library/playlist/p.ZOAXxMLtRX3OYx", item.ExternalUrl);
    }

    [TestMethod]
    public void AppleMusicParseAmpResources_KeepsStationsAsStationsInAnyShelf()
    {
        const string json = """
            { "data": [ { "id": "ra.1234", "type": "stations", "attributes": { "name": "Chill Radio" } } ] }
            """;

        var item = AppleMusicHomeParser.ParseAmpResources(json, StreamingItemKind.Playlist, "gb")[0];

        Assert.AreEqual(StreamingItemKind.Station, item.Kind);
        Assert.AreEqual("https://music.apple.com/gb/station/ra.1234", item.ExternalUrl);
    }

    [TestMethod]
    public void AppleMusicParseRssChart_ScalesArtworkAndSetsKind()
    {
        const string json = """
        {
          "feed": {
            "results": [
              {
                "id": "999",
                "name": "Chart Hit",
                "artistName": "Star",
                "artworkUrl100": "https://is1-ssl.mzstatic.com/image/thumb/100x100bb.jpg",
                "url": "https://music.apple.com/us/album/999",
                "releaseDate": "2025-01-15"
              }
            ]
          }
        }
        """;

        var items = AppleMusicHomeParser.ParseRssChart(json, StreamingItemKind.Album);

        Assert.AreEqual(1, items.Count);
        Assert.AreEqual(StreamingItemKind.Album, items[0].Kind);
        Assert.AreEqual("https://is1-ssl.mzstatic.com/image/thumb/600x600bb.jpg", items[0].ArtworkUrl);
        Assert.AreEqual(2025u, items[0].Year);
    }

    [TestMethod]
    public void AppleMusicParseSocialProfile_ExtractsNameHandleAndAvatar()
    {
        const string json = """
        {
          "data": [
            {
              "attributes": {
                "name": "Jamie Appleseed",
                "handle": "@jamie",
                "artwork": { "url": "https://is1-ssl.mzstatic.com/image/thumb/{w}x{h}bb.jpg" }
              }
            }
          ]
        }
        """;

        var profile = AppleMusicHomeParser.ParseSocialProfile(json, "United Kingdom");

        Assert.IsNotNull(profile);
        Assert.IsTrue(profile.IsSignedIn);
        Assert.AreEqual("Jamie Appleseed", profile.DisplayName);
        Assert.AreEqual("@jamie · United Kingdom", profile.Subtitle);
        Assert.AreEqual("https://is1-ssl.mzstatic.com/image/thumb/200x200bb.jpg", profile.AvatarUrl);
    }

    [TestMethod]
    public void SpotifyParsePathfinderProfile_ExtractsNameUsernameAndLargestAvatar()
    {
        const string json = """
        {
          "data": {
            "me": {
              "profile": {
                "name": "Alex",
                "username": "alex99",
                "avatar": {
                  "sources": [
                    { "width": 64, "url": "https://i.scdn.co/image/small.jpg" },
                    { "width": 300, "url": "https://i.scdn.co/image/large.jpg" }
                  ]
                }
              }
            }
          }
        }
        """;

        var profile = SpotifyHomeParser.ParsePathfinderProfile(json);

        Assert.IsNotNull(profile);
        Assert.IsTrue(profile.IsSignedIn);
        Assert.AreEqual(StreamingProvider.Spotify, profile.Provider);
        Assert.AreEqual("Alex", profile.DisplayName);
        Assert.AreEqual("Spotify • alex99", profile.Subtitle);
        Assert.AreEqual("https://i.scdn.co/image/large.jpg", profile.AvatarUrl);
    }

    [TestMethod]
    public void SpotifyParsePathfinderHomeSections_ParsesShortsPlaylistsAlbumsAndArtists()
    {
        const string json = """
        {
          "data": {
            "home": {
              "sectionContainer": {
                "sections": {
                  "items": [
                    {
                      "data": { "__typename": "HomeShortsSectionData" },
                      "sectionItems": {
                        "items": [
                          {
                            "content": {
                              "__typename": "PlaylistResponseWrapper",
                              "data": {
                                "uri": "spotify:playlist:pl1",
                                "name": "Daily Mix 1",
                                "ownerV2": { "data": { "name": "Spotify" } },
                                "content": { "totalCount": 50 },
                                "images": { "items": [ { "sources": [ { "width": 300, "url": "https://img/pl1.jpg" } ] } ] }
                              }
                            }
                          }
                        ]
                      }
                    },
                    {
                      "data": { "__typename": "HomeGenericSectionData", "title": { "transformedLabel": "Jump back in" } },
                      "sectionItems": {
                        "items": [
                          {
                            "content": {
                              "__typename": "AlbumResponseWrapper",
                              "data": {
                                "uri": "spotify:album:al1",
                                "name": "Skyfall",
                                "artists": { "items": [ { "profile": { "name": "Adele" } } ] },
                                "coverArt": { "sources": [ { "width": 640, "url": "https://img/al1.jpg" } ] },
                                "date": { "isoString": "2012-10-05T00:00:00Z" }
                              }
                            }
                          },
                          {
                            "content": {
                              "__typename": "ArtistResponseWrapper",
                              "data": {
                                "uri": "spotify:artist:ar1",
                                "profile": { "name": "Selena Gomez" },
                                "visuals": { "avatarImage": { "sources": [ { "width": 320, "url": "https://img/ar1.jpg" } ] } }
                              }
                            }
                          }
                        ]
                      }
                    }
                  ]
                }
              }
            }
          }
        }
        """;

        var sections = SpotifyHomeParser.ParsePathfinderHomeSections(json);

        Assert.AreEqual(2, sections.Count);
        Assert.AreEqual("Jump back in", sections[0].Title);
        Assert.AreEqual(StreamingSectionLayout.Grid, sections[0].Layout);
        Assert.AreEqual("Daily Mix 1", sections[0].Items[0].Title);
        Assert.AreEqual("https://open.spotify.com/playlist/pl1", sections[0].Items[0].ExternalUrl);

        Assert.AreEqual("Jump back in", sections[1].Title);
        Assert.AreEqual(StreamingSectionLayout.HorizontalCards, sections[1].Layout);
        Assert.AreEqual(2, sections[1].Items.Count);
        Assert.AreEqual("Skyfall", sections[1].Items[0].Title);
        Assert.AreEqual("Adele", sections[1].Items[0].Subtitle);
        Assert.AreEqual(2012u, sections[1].Items[0].Year);
        Assert.AreEqual("Selena Gomez", sections[1].Items[1].Title);
        Assert.AreEqual(StreamingItemKind.Artist, sections[1].Items[1].Kind);
    }

    [TestMethod]
    public void SpotifyParsePathfinderLibraryAndTracks_ParsesItems()
    {
        const string libJson = """
        {
          "data": {
            "me": {
              "libraryV3": {
                "items": [
                  {
                    "item": {
                      "__typename": "PlaylistResponseWrapper",
                      "data": { "uri": "spotify:playlist:p1", "name": "My Playlist" }
                    }
                  },
                  {
                    "item": {
                      "__typename": "AlbumResponseWrapper",
                      "data": { "uri": "spotify:album:a1", "name": "My Album", "artists": { "items": [ { "profile": { "name": "Artist" } } ] } }
                    }
                  },
                  {
                    "item": {
                      "__typename": "ArtistResponseWrapper",
                      "data": { "uri": "spotify:artist:r1", "profile": { "name": "My Artist" } }
                    }
                  }
                ]
              }
            }
          }
        }
        """;

        const string tracksJson = """
        {
          "data": {
            "me": {
              "library": {
                "tracks": {
                  "items": [
                    {
                      "track": {
                        "_uri": "spotify:track:t1",
                        "data": {
                          "name": "Liked Track",
                          "duration": { "totalMilliseconds": 200000 },
                          "artists": { "items": [ { "profile": { "name": "Band" } } ] },
                          "albumOfTrack": { "name": "Record", "coverArt": { "sources": [ { "width": 300, "url": "https://img/t1.jpg" } ] } }
                        }
                      }
                    }
                  ]
                }
              }
            }
          }
        }
        """;

        var (playlists, albums, artists) = SpotifyHomeParser.ParsePathfinderLibrary(libJson);
        var tracks = SpotifyHomeParser.ParsePathfinderLibraryTracks(tracksJson);

        Assert.AreEqual(1, playlists.Count);
        Assert.AreEqual("My Playlist", playlists[0].Title);
        Assert.AreEqual(1, albums.Count);
        Assert.AreEqual("My Album", albums[0].Title);
        Assert.AreEqual(1, artists.Count);
        Assert.AreEqual("My Artist", artists[0].Title);

        Assert.AreEqual(1, tracks.Count);
        Assert.AreEqual("Liked Track", tracks[0].Title);
        Assert.AreEqual("Band", tracks[0].Subtitle);
        Assert.AreEqual(TimeSpan.FromSeconds(200), tracks[0].Duration);
        Assert.AreEqual("https://open.spotify.com/track/t1", tracks[0].ExternalUrl);
    }

    [TestMethod]
    public void AppleMusicParseAmpResources_KeepsMusicVideosAsVideosInAnyShelf()
    {
        const string json = """
            { "data": [ { "id": "1445864491", "type": "music-videos", "attributes": { "name": "Bad Guy", "artistName": "Billie Eilish",
              "artwork": { "url": "https://img.example/{w}x{h}{c}.{f}" } } } ] }
            """;

        var item = AppleMusicHomeParser.ParseAmpResources(json, StreamingItemKind.Track, "gb").Single();

        // Not a song to queue in Apple Music's player, and not an album to open.
        Assert.AreEqual(StreamingItemKind.MusicVideo, item.Kind);
        Assert.AreEqual("https://music.apple.com/gb/music-video/1445864491", item.ExternalUrl);
        Assert.AreEqual("https://img.example/640x360bb.jpg", item.ArtworkUrl);
    }
}
