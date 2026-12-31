using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>
/// How this assembly reaches the rules it shares with the macOS and Linux apps, which live in <c>rise-player-core/rise-core</c>.
/// </summary>
internal static class CoreCall
{
    public static CoreJson Json => CoreJson.Default;

    public static RiseArguments With(string name, string? value) => new RiseArguments().Add(name, value);

    public static RiseArguments With<T>(string name, T value, JsonTypeInfo<T> type) => new RiseArguments().Add(name, value, type);

    /// <summary>The name the core has for a value.</summary>
    public static string NameOf<T>(T value) where T : struct, Enum => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    /// <summary>Calls a rule with its arguments.</summary>
    public static T? Ask<T>(string method, RiseArguments arguments, JsonTypeInfo<T> result) =>
        RiseCall.Invoke(method, arguments, [], result);

    /// <summary>Reads a service's response.</summary>
    public static T? Read<T>(string method, string response, JsonTypeInfo<T> result, RiseArguments? arguments = null) =>
        RiseCall.Invoke(method, arguments, response, result);
}

/// <summary>Lengths cross as whole milliseconds.</summary>
internal sealed class MillisecondsConverter : JsonConverter<TimeSpan>
{
    public override TimeSpan Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        TimeSpan.FromMilliseconds(reader.GetInt64());

    public override void Write(Utf8JsonWriter writer, TimeSpan value, JsonSerializerOptions options) =>
        writer.WriteNumberValue((long)value.TotalMilliseconds);
}

/// <summary>Moments cross as Unix milliseconds.</summary>
internal sealed class UnixMillisecondsConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64());

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteNumberValue(value.ToUnixTimeMilliseconds());
}

internal sealed class NamedConverter<T>() : JsonStringEnumConverter<T>(JsonNamingPolicy.CamelCase) where T : struct, Enum;

internal sealed record ReleaseDto(string Title, uint Year, int TrackCount);
internal sealed record PlacedAlbumDto(int? Owned, int? Release, uint Year);
internal sealed record PlacementDto(PlacedAlbumDto[] Albums, HashSet<int> Placed);
internal sealed record ListedSongDto(string Title, string? QueuePath);
internal sealed record ListedAlbumDto(string Title, uint Year, ListedSongDto[] Songs);
internal sealed record MergedSongDto(int? Owned, int[]? Listed, int TrackNumber);
internal sealed record SongGroupDto(string Album, uint Year, MergedSongDto[] Songs);
internal sealed record StyledText(string Text, bool IsBold, bool IsItalic, bool IsLineBreak);
internal sealed record FoundDto(string Title, string Artist, string Album);
internal sealed record StreamAddressDto(string? Address, string? Problem);
internal sealed record ArtistStartDto(string Key, StreamingArtistCatalog Start, bool HasMore);
internal sealed record TransportLayoutDto(string[] Left, string[] Center, string[] Right, string[] Overflow, string Text);

// Every record that crosses. This is apart from the contexts that write files, whose names must never change.
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    IgnoreReadOnlyProperties = true,
    Converters =
    [
        typeof(MillisecondsConverter),
        typeof(UnixMillisecondsConverter),
        typeof(NamedConverter<ApplePicture>),
        typeof(NamedConverter<AppleMusicLinkKind>),
        typeof(NamedConverter<LinkMiss>),
        typeof(NamedConverter<NoticeKind>),
        typeof(NamedConverter<ShareLinkService>),
        typeof(NamedConverter<ExploreTab>),
        typeof(NamedConverter<ExtensionActionKind>),
        typeof(NamedConverter<ExtensionRemoval>),
        typeof(NamedConverter<ExtensionRuntime>),
        typeof(NamedConverter<SearchCategory>),
        typeof(NamedConverter<ServicePlayerProblem>),
        typeof(NamedConverter<SidebarEdit>),
        typeof(NamedConverter<SoloistKeyStage>),
        typeof(NamedConverter<SoloistProblem>),
        typeof(NamedConverter<SoloistStatus>),
        typeof(NamedConverter<SphereLayout>),
        typeof(NamedConverter<OpenRefusal>),
        typeof(NamedConverter<AfterEnd>),
        typeof(NamedConverter<AfterFailure>),
        typeof(NamedConverter<SentAction>),
        typeof(NamedConverter<OpenLookUp>),
        typeof(NamedConverter<PictureKind>),
        typeof(NamedConverter<PlaybackEngine>),
        typeof(NamedConverter<PreviousAction>),
        typeof(NamedConverter<QueueMoved>),
        typeof(NamedConverter<Rise.Library.LibraryHubKind>),
        typeof(NamedConverter<RenewedPart>),
        typeof(NamedConverter<RequestPriority>),
        typeof(NamedConverter<RiseMediaKind>),
        typeof(NamedConverter<StreamFailureKind>),
        typeof(NamedConverter<StreamingCardSize>),
        typeof(NamedConverter<StreamingItemKind>),
        typeof(NamedConverter<StreamingNotice>),
        typeof(NamedConverter<StreamingProblem>),
        typeof(NamedConverter<StreamingProvider>),
        typeof(NamedConverter<StreamingRefKind>),
        typeof(NamedConverter<StreamingSectionLayout>),
        typeof(NamedConverter<StreamingSignInStep.StageName>),
        typeof(NamedConverter<TintTone>),
    ])]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(double?))]
[JsonSerializable(typeof(double[]))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(int?))]
[JsonSerializable(typeof(int[]))]
[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(long))]
[JsonSerializable(typeof(long?))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(string[][]))]
[JsonSerializable(typeof(Dictionary<string, double>))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(AccentShades))]
[JsonSerializable(typeof(AppFolders))]
[JsonSerializable(typeof(PictureFolders))]
[JsonSerializable(typeof(PictureKind))]
[JsonSerializable(typeof(Launch))]
[JsonSerializable(typeof(LaunchPlan))]
[JsonSerializable(typeof(PlaybackAction[]))]
[JsonSerializable(typeof(SongsEntry))]
[JsonSerializable(typeof(FoundSongs))]
[JsonSerializable(typeof(SongOnAlbum[]))]
[JsonSerializable(typeof(PlaylistSong[]))]
[JsonSerializable(typeof(PageHero))]
[JsonSerializable(typeof(SystemAccent))]
[JsonSerializable(typeof(AlbumOrderSong[]))]
[JsonSerializable(typeof(AlbumPlace))]
[JsonSerializable(typeof(MoreAlbums))]
[JsonSerializable(typeof(HubEntry[]))]
[JsonSerializable(typeof(PlayerNews))]
[JsonSerializable(typeof(ShownNotice[]))]
[JsonSerializable(typeof(WindowSize))]
[JsonSerializable(typeof(ExtensionKey[]))]
[JsonSerializable(typeof(NativeMenuItem))]
[JsonSerializable(typeof(SidebarDevice[]))]
[JsonSerializable(typeof(SongRow))]
[JsonSerializable(typeof(SongPlaying))]
[JsonSerializable(typeof(SongIds[]))]
[JsonSerializable(typeof(ArtistPlace))]
[JsonSerializable(typeof(LengthRange[]))]
[JsonSerializable(typeof(OnlineVisualiser[]))]
[JsonSerializable(typeof(PageGrouping))]
[JsonSerializable(typeof(PresetName))]
[JsonSerializable(typeof(RowGroup[]))]
[JsonSerializable(typeof(SettingsAreaDto))]
[JsonSerializable(typeof(ShareLinkService))]
[JsonSerializable(typeof(TitleGroups))]
[JsonSerializable(typeof(UsualFilters))]
[JsonSerializable(typeof(VisualiserTuning))]
[JsonSerializable(typeof(AppleMusicLink))]
[JsonSerializable(typeof(AppleMusicPage))]
[JsonSerializable(typeof(ApplePicture))]
[JsonSerializable(typeof(AppRelease))]
[JsonSerializable(typeof(CoreRelease))]
[JsonSerializable(typeof(ArtistStartDto))]
[JsonSerializable(typeof(CatalogAlbum[]))]
[JsonSerializable(typeof(CatalogEntry[]))]
[JsonSerializable(typeof(CdContents))]
[JsonSerializable(typeof(CdDiscNames))]
[JsonSerializable(typeof(CdLookupRelease))]
[JsonSerializable(typeof(CdRipFormat))]
[JsonSerializable(typeof(CdText))]
[JsonSerializable(typeof(ChapterItem[]))]
[JsonSerializable(typeof(ChapterPlace))]
[JsonSerializable(typeof(PreviousAction))]
[JsonSerializable(typeof(AfterEnd))]
[JsonSerializable(typeof(AfterFailure))]
[JsonSerializable(typeof(AfterSent))]
[JsonSerializable(typeof(SentPath))]
[JsonSerializable(typeof(MissedSettings))]
[JsonSerializable(typeof(LoadingEnd))]
[JsonSerializable(typeof(NamedSong))]
[JsonSerializable(typeof(NamedSong[]))]
[JsonSerializable(typeof(PlacedSong))]
[JsonSerializable(typeof(ExpandedLinks))]
[JsonSerializable(typeof(OpenStart))]
[JsonSerializable(typeof(PlaybackEngine))]
[JsonSerializable(typeof(PlaybackNow))]
[JsonSerializable(typeof(PlaybackTick))]
[JsonSerializable(typeof(QueueMove))]
[JsonSerializable(typeof(QueueMoved))]
[JsonSerializable(typeof(ConcertDetails))]
[JsonSerializable(typeof(UpcomingConcert[]))]
[JsonSerializable(typeof(LocalConcert[]))]
[JsonSerializable(typeof(ConcertsPage))]
[JsonSerializable(typeof(ImportedPlugins))]
[JsonSerializable(typeof(RenewedPart[]))]
[JsonSerializable(typeof(StreamingMenu))]
[JsonSerializable(typeof(StreamingItemKind))]
[JsonSerializable(typeof(StreamingHomeItem))]
[JsonSerializable(typeof(QueueWindow))]
[JsonSerializable(typeof(AlbumSong[]))]
[JsonSerializable(typeof(DirectStream))]
[JsonSerializable(typeof(DiscAddress))]
[JsonSerializable(typeof(ExploreTab))]
[JsonSerializable(typeof(ExploreTab[]))]
[JsonSerializable(typeof(ExtensionAnswer<ExtensionListing>))]
[JsonSerializable(typeof(ExtensionAnswer<ExtensionListing[]>))]
[JsonSerializable(typeof(ExtensionAction))]
[JsonSerializable(typeof(ExtensionAnswer<RemovedExtension>))]
[JsonSerializable(typeof(ExtensionAnswer<StartingExtension[]>))]
[JsonSerializable(typeof(ExtensionAnswer<string>))]
[JsonSerializable(typeof(ExtensionHostDto))]
[JsonSerializable(typeof(ExtensionListing))]
[JsonSerializable(typeof(FoundDto[]))]
[JsonSerializable(typeof(ListedAlbumDto[]))]
[JsonSerializable(typeof(List<SidebarEntry>))]
[JsonSerializable(typeof(MediaItem))]
[JsonSerializable(typeof(MpvChoices))]
[JsonSerializable(typeof(MusicTrack))]
[JsonSerializable(typeof(MusicTrack[]))]
[JsonSerializable(typeof(OpenedStream))]
[JsonSerializable(typeof(Opening))]
[JsonSerializable(typeof(OpenRefusal?))]
[JsonSerializable(typeof(IReadOnlyList<OwnedAlbum>))]
[JsonSerializable(typeof(IReadOnlyList<OwnedSong>))]
[JsonSerializable(typeof(PageColours))]
[JsonSerializable(typeof(PixelArea))]
[JsonSerializable(typeof(PlacementDto))]
[JsonSerializable(typeof(StreamingLibraryStatus))]
[JsonSerializable(typeof(ReleaseDto[]))]
[JsonSerializable(typeof(RemoteTrackInfo))]
[JsonSerializable(typeof(RequestPriority))]
[JsonSerializable(typeof(SongDetails))]
[JsonSerializable(typeof(TintTone))]
[JsonSerializable(typeof(SavedPlaylist))]
[JsonSerializable(typeof(SavedPlaylist[]))]
[JsonSerializable(typeof(NewPlaylist))]
[JsonSerializable(typeof(PlaylistSong[]))]
[JsonSerializable(typeof(long[]))]
[JsonSerializable(typeof(LikedSongs))]
[JsonSerializable(typeof(StreamingProvider[]))]
[JsonSerializable(typeof(StreamingLibraryStatus[]))]
[JsonSerializable(typeof(CreatedPlaylist))]
[JsonSerializable(typeof(PlaylistSummary[]))]
[JsonSerializable(typeof(SearchCategory))]
[JsonSerializable(typeof(SearchCategory[]))]
[JsonSerializable(typeof(SearchQuestion))]
[JsonSerializable(typeof(SearchStep))]
[JsonSerializable(typeof(SearchMatches[]))]
[JsonSerializable(typeof(SearchCandidate[]))]
[JsonSerializable(typeof(SearchSectionPlan[]))]
[JsonSerializable(typeof(InsertedDiscs))]
[JsonSerializable(typeof(IReadOnlyList<SettingsSearchEntry>))]
[JsonSerializable(typeof(SongGroupDto[]))]
[JsonSerializable(typeof(PlayerEventDto))]
[JsonSerializable(typeof(PlayerOrderDto))]
[JsonSerializable(typeof(PlayerSettingsDto))]
[JsonSerializable(typeof(ServicePlayerOpened))]
[JsonSerializable(typeof(SidebarEdit))]
[JsonSerializable(typeof(SoloistKeyPage))]
[JsonSerializable(typeof(SpotifyDevice[]))]
[JsonSerializable(typeof(SoloistKeyStep))]
[JsonSerializable(typeof(SoloistProblem?))]
[JsonSerializable(typeof(SoloistStatus))]
[JsonSerializable(typeof(SphereLayout))]
[JsonSerializable(typeof(SphereLayout?))]
[JsonSerializable(typeof(SphericalView))]
[JsonSerializable(typeof(StationSong))]
[JsonSerializable(typeof(StreamAddressDto))]
[JsonSerializable(typeof(StreamingAlbumSongs[]))]
[JsonSerializable(typeof(StreamingArtistCatalog))]
[JsonSerializable(typeof(StreamingArtistRef))]
[JsonSerializable(typeof(StreamingHomeFeed))]
[JsonSerializable(typeof(StreamingAccountProfile))]
[JsonSerializable(typeof(StreamingHomeItem[]))]
[JsonSerializable(typeof(StreamingHomeTitles))]
[JsonSerializable(typeof(StreamingItemOrigin))]
[JsonSerializable(typeof(StreamingItemRef))]
[JsonSerializable(typeof(Equaliser))]
[JsonSerializable(typeof(StreamingPlaylistDetails))]
[JsonSerializable(typeof(StreamingProvider))]
[JsonSerializable(typeof(StreamingProvider?))]
[JsonSerializable(typeof(StreamingResolution))]
[JsonSerializable(typeof(StreamingSearchResults))]
[JsonSerializable(typeof(StreamingSession))]
[JsonSerializable(typeof(StreamingSignInLook))]
[JsonSerializable(typeof(StreamingSignInPage))]
[JsonSerializable(typeof(StreamingSignInStep))]
[JsonSerializable(typeof(PerformanceSettings))]
[JsonSerializable(typeof(StyledText[]))]
[JsonSerializable(typeof(SubtitleStyle))]
[JsonSerializable(typeof(TransportLayoutDto))]
[JsonSerializable(typeof(VisualiserShelf))]
[JsonSerializable(typeof(VisualiserSubject))]
[JsonSerializable(typeof(YtDlpInfo))]
internal sealed partial class CoreJson : JsonSerializerContext;
