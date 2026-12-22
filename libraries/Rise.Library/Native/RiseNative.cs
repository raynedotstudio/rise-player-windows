using System.Runtime.InteropServices;

namespace Rise.Library.Native;

/// <summary>
/// Raw imports of <c>rise_core</c> (see <c>native/rise-ffi/include/rise_core.h</c>). Nothing outside
/// this assembly calls these directly: the typed facades check statuses and own every buffer.
/// </summary>
internal static unsafe partial class RiseNative
{
    private const string Lib = "rise_core";

    // General
    [LibraryImport(Lib)] internal static partial uint rise_abi_version();
    [LibraryImport(Lib)] internal static partial void rise_buffer_free(RiseBuffer buffer);
    [LibraryImport(Lib)] internal static partial RiseStatus rise_last_error_message(out RiseBuffer buffer);

    // Media
    [LibraryImport(Lib)] internal static partial RiseStatus rise_media_format_tables(out RiseBuffer json);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_media_read_tags(
        string path, [MarshalAs(UnmanagedType.U1)] bool includeArtwork, out RiseBuffer tagsJson, out RiseBuffer artwork);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_media_write_tags(string path, string editJson, byte* artwork, nuint artworkLength);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_media_is_spherical_file(string path, [MarshalAs(UnmanagedType.U1)] out bool spherical);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_media_is_spherical_bytes(
        byte* data, nuint length, string extension, [MarshalAs(UnmanagedType.U1)] out bool spherical);

    [LibraryImport(Lib)]
    internal static partial double rise_media_display_aspect(double width, double height, double rotationDegrees, double reportedAspect);

    // Imaging
    [LibraryImport(Lib)]
    internal static partial RiseStatus rise_imaging_copy_bgra_opaque(
        byte* src, nuint srcLength, nuint srcStride, byte* dst, nuint dstLength, nuint width, nuint height);

    [LibraryImport(Lib)]
    internal static partial RiseStatus rise_imaging_caption_needs_light_foreground(
        byte* pixels, nuint length, nuint width, nuint height, in CaptionRegion region, [MarshalAs(UnmanagedType.U1)] out bool light);

    [LibraryImport(Lib)]
    internal static partial RiseStatus rise_imaging_dominant_colour(byte* pixels, nuint length, nuint width, nuint height, out Rgb colour);

    // Library index
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_library_open(string dbPath, out nint library);

    [LibraryImport(Lib)] internal static partial void rise_library_close(nint library);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_library_scan(LibraryIndexHandle library, string requestJson, out RiseBuffer summaryJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_library_query(
        LibraryIndexHandle library, nuint offset, nuint limit, string? search, out RiseBuffer pageJson);

    [LibraryImport(Lib)] internal static partial RiseStatus rise_library_last_indexed(LibraryIndexHandle library, out long unixMs);

    // Search
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_search_normalize(string text, out RiseBuffer normalized);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_search_score_entry(
        string? title, string? artist, string? album, string? fileName, string? normalizedLyrics, string normalizedTerm, out int score);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_search_contains(string text, string normalizedQuery, [MarshalAs(UnmanagedType.U1)] out bool contains);

    // Playlists
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_playlist_read(string path, out RiseBuffer playlistJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_playlist_write(string path, string entriesJson, string? description);

    // Playback
    [LibraryImport(Lib)]
    internal static partial RiseStatus rise_repeat_mode_next(byte current, [MarshalAs(UnmanagedType.U1)] bool queueHasMultiple, out byte next);

    [LibraryImport(Lib)] internal static partial RiseStatus rise_queue_create(ulong seed, out nint queue);
    [LibraryImport(Lib)] internal static partial void rise_queue_destroy(nint queue);
    [LibraryImport(Lib)] internal static partial RiseStatus rise_queue_snapshot(QueueHandle queue, ulong knownRevision, out RiseBuffer snapshotJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_queue_replace(QueueHandle queue, string pathsJson, nuint index, [MarshalAs(UnmanagedType.U1)] out bool changed);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_queue_insert(QueueHandle queue, nuint at, string pathsJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_queue_append(QueueHandle queue, string pathsJson);

    [LibraryImport(Lib)] internal static partial RiseStatus rise_queue_remove_at(QueueHandle queue, nuint position, [MarshalAs(UnmanagedType.U1)] out bool wasCurrent);
    [LibraryImport(Lib)] internal static partial RiseStatus rise_queue_swap(QueueHandle queue, nuint a, nuint b);
    [LibraryImport(Lib)] internal static partial RiseStatus rise_queue_move(QueueHandle queue, nuint from, nuint to);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] internal static partial RiseStatus rise_queue_arrange(QueueHandle queue, string orderJson, [MarshalAs(UnmanagedType.U1)] bool shuffling);
    [LibraryImport(Lib)] internal static partial RiseStatus rise_queue_clear(QueueHandle queue);
    [LibraryImport(Lib)] internal static partial RiseStatus rise_queue_set_index(QueueHandle queue, nuint index);
    [LibraryImport(Lib)] internal static partial RiseStatus rise_queue_set_shuffle_position(QueueHandle queue, nuint position);
    [LibraryImport(Lib)] internal static partial RiseStatus rise_queue_reset_shuffle(QueueHandle queue);
    [LibraryImport(Lib)] internal static partial RiseStatus rise_queue_rebuild_shuffle(QueueHandle queue, nuint first);

    [LibraryImport(Lib)]
    internal static partial RiseStatus rise_queue_refresh_shuffle(
        QueueHandle queue, [MarshalAs(UnmanagedType.U1)] bool shuffling, [MarshalAs(UnmanagedType.U1)] out bool keepShuffling);

    [LibraryImport(Lib)]
    internal static partial RiseStatus rise_queue_can_step(
        QueueHandle queue, [MarshalAs(UnmanagedType.U1)] bool repeatAll, [MarshalAs(UnmanagedType.U1)] bool shuffling,
        [MarshalAs(UnmanagedType.U1)] out bool previous, [MarshalAs(UnmanagedType.U1)] out bool next);

    [LibraryImport(Lib)]
    internal static partial RiseStatus rise_queue_step_previous(
        QueueHandle queue, [MarshalAs(UnmanagedType.U1)] bool repeatAll, [MarshalAs(UnmanagedType.U1)] bool shuffling,
        [MarshalAs(UnmanagedType.U1)] out bool moved);

    [LibraryImport(Lib)]
    internal static partial RiseStatus rise_queue_step_next(
        QueueHandle queue, [MarshalAs(UnmanagedType.U1)] bool repeatAll, [MarshalAs(UnmanagedType.U1)] bool shuffling,
        [MarshalAs(UnmanagedType.U1)] out bool moved);

    [LibraryImport(Lib)]
    internal static partial RiseStatus rise_queue_next_index(
        QueueHandle queue, [MarshalAs(UnmanagedType.U1)] bool repeatAll, [MarshalAs(UnmanagedType.U1)] bool shuffling,
        [MarshalAs(UnmanagedType.U1)] out bool has, out nuint index);

    [LibraryImport(Lib)]
    internal static partial RiseStatus rise_queue_playback_order(QueueHandle queue, [MarshalAs(UnmanagedType.U1)] bool shuffling, out RiseBuffer orderJson);

    [LibraryImport(Lib)]
    internal static partial RiseStatus rise_queue_track_end_action(
        QueueHandle queue, byte repeat, [MarshalAs(UnmanagedType.U1)] bool shuffling, out TrackEndAction action);

    [LibraryImport(Lib)]
    internal static partial RiseStatus rise_queue_preload_index(
        QueueHandle queue, byte repeat, [MarshalAs(UnmanagedType.U1)] bool shuffling,
        [MarshalAs(UnmanagedType.U1)] out bool has, out nuint index);

    // Library hub
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_hub_catalog_open(LibraryIndexHandle library, string hiddenJson, string extraJson, out nint catalog);

    [LibraryImport(Lib)] internal static partial void rise_hub_catalog_close(nint catalog);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_hub_catalog_entries(HubCatalogHandle catalog, string requestJson, out RiseBuffer entriesJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_hub_catalog_rows_for_paths(HubCatalogHandle catalog, string pathsJson, out RiseBuffer entriesJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_hub_catalog_artists_in(HubCatalogHandle catalog, string creditsJson, out RiseBuffer namesJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_hub_catalog_search(HubCatalogHandle catalog, string requestJson, out RiseBuffer sectionsJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_hub_catalog_available_filters(HubCatalogHandle catalog, string query, out RiseBuffer filtersJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_hub_catalog_suggest(HubCatalogHandle catalog, string query, out RiseBuffer suggestionsJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_hub_catalog_set_lyrics(HubCatalogHandle catalog, string path, string text);

    [LibraryImport(Lib)]
    internal static partial RiseStatus rise_hub_catalog_index_sidecar_lyrics(HubCatalogHandle catalog, out RiseBuffer missingJson);

    // Settings
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_settings_open(string path, out nint settings, out SettingsOpened opened);

    [LibraryImport(Lib)] internal static partial void rise_settings_close(nint settings);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_settings_get(SettingsHandle settings, string key, out RiseBuffer valueJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_settings_set(SettingsHandle settings, string key, string valueJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_settings_remove(SettingsHandle settings, string key);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_settings_list_change(
        SettingsHandle settings, string key, string itemsJson, [MarshalAs(UnmanagedType.U1)] bool add);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_settings_import(SettingsHandle settings, string valuesJson, out nuint count);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_settings_resume_get(
        SettingsHandle settings, string path, [MarshalAs(UnmanagedType.U1)] out bool has, out long ms);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_settings_resume_update(
        SettingsHandle settings, string path, long positionMs, long durationMs, [MarshalAs(UnmanagedType.U1)] out bool changed);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_settings_resume_clear(SettingsHandle settings, string? path);

    // Session rules
    [LibraryImport(Lib)]
    internal static partial RiseStatus rise_resume_update(
        long positionMs, long durationMs, [MarshalAs(UnmanagedType.U1)] bool hasPrevious, long previousMs, out ResumeUpdate update);

    [LibraryImport(Lib)]
    internal static partial RiseStatus rise_resume_start(
        [MarshalAs(UnmanagedType.U1)] bool hasStored, long storedMs, [MarshalAs(UnmanagedType.U1)] bool autoResume,
        [MarshalAs(UnmanagedType.U1)] bool resumable, out ResumeStartKind kind, out long ms);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_recent_parse(string stored, out RiseBuffer itemsJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_recent_record(string stored, string itemJson, out RiseBuffer updated);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_recent_remove(string stored, string path, out RiseBuffer updated);

    // Streaming
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_streaming_parse_link(string url, out RiseBuffer linkJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_streaming_parse_apple_music_tracks(string json, out RiseBuffer tracksJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_streaming_parse_spotify_embed(string html, out RiseBuffer tracksJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_streaming_parse_spotify_entity(string json, out RiseBuffer tracksJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_streaming_score_youtube_candidate(
        string trackTitle, long trackDurationMs, string candidateTitle, long candidateDurationMs, out int score);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_streaming_is_same_album(string a, string b, [MarshalAs(UnmanagedType.U1)] out bool same);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_streaming_album_match_key(string text, out RiseBuffer key);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_streaming_normalize_youtube_track(string title, string author, out RiseBuffer trackJson);

    // Stream URLs and the track match cache
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_stream_plan(string url, out StreamPlan plan);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_stream_response_kind(string mediaType, out StreamResponseKind kind);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_stream_has_drm(string manifest, [MarshalAs(UnmanagedType.U1)] out bool drm);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_stream_extract_media_url(string html, string baseUrl, out RiseBuffer url);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_stream_url_usable_until(string url, long now, out long usableUntil);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_resolution_cache_open(string path, out nint cache);

    [LibraryImport(Lib)] internal static partial void rise_resolution_cache_close(nint cache);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_resolution_cache_get(
        ResolutionCacheHandle cache, string title, string? artist, string? album, long durationSecs, long now, out RiseBuffer videoId);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_resolution_cache_put(
        ResolutionCacheHandle cache, string title, string? artist, string? album, long durationSecs, string videoId, long now);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_resolution_cache_remove(
        ResolutionCacheHandle cache, string title, string? artist, string? album, long durationSecs);

    // Extensions
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_extension_manifest_parse(string json, long hostApi, string rid, out RiseBuffer manifestJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_extension_glyph(string hex, out RiseBuffer glyph);

    // CD, lyrics, devices
    [LibraryImport(Lib)] internal static partial RiseStatus rise_cd_parse_toc(byte* data, nuint length, out RiseBuffer tocJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_cd_musicbrainz_disc_id(string tocJson, out RiseBuffer discId);

    [LibraryImport(Lib)] internal static partial RiseStatus rise_cd_parse_text(byte* packs, nuint length, out RiseBuffer textJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_lyrics_parse_lrc(string content, out RiseBuffer linesJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_device_classify(string descriptorJson, out RiseBuffer kindJson);
}
