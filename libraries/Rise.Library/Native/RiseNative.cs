using System.Runtime.InteropServices;

namespace Rise.Library.Native;

/// <summary>
/// Raw imports of <c>rise_core</c> (see <c>rise-player-core/rise-ffi/include/rise_core.h</c>). Nothing outside
/// this assembly calls these directly: the typed facades check statuses and own every buffer.
/// </summary>
internal static unsafe partial class RiseNative
{
    internal const string Lib = "rise_core";

    // General
    [LibraryImport(Lib)] internal static partial uint rise_abi_version();
    [LibraryImport(Lib)] internal static partial void rise_buffer_free(RiseBuffer buffer);
    [LibraryImport(Lib)] internal static partial RiseStatus rise_last_error_message(out RiseBuffer buffer);

    [LibraryImport(Lib)]
    internal static partial RiseStatus rise_call(byte* method, byte* args, byte* body, nuint bodyLength, out RiseBuffer result);

    // Media
    [LibraryImport(Lib)] internal static partial RiseStatus rise_media_format_tables(out RiseBuffer json);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_media_source(string path, out RiseMediaSource source);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_media_read_tags(
        string path, [MarshalAs(UnmanagedType.U1)] bool includeArtwork, out RiseBuffer tagsJson, out RiseBuffer artwork);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_media_write_tags(string path, string editJson, byte* artwork, nuint artworkLength);

    [LibraryImport(Lib)]
    internal static partial double rise_media_display_aspect(double width, double height, double rotationDegrees, double reportedAspect);

    // Imaging
    [LibraryImport(Lib)]
    internal static partial RiseStatus rise_imaging_copy_bgra_opaque(
        byte* src, nuint srcLength, nuint srcStride, byte* dst, nuint dstLength, nuint width, nuint height);

    [LibraryImport(Lib)]
    internal static partial RiseStatus rise_imaging_caption_needs_light_foreground(
        byte* pixels, nuint length, nuint width, nuint height, in CaptionRegion region, [MarshalAs(UnmanagedType.U1)] out bool light);

    // Looping video
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_video_loop_open(
        byte* data, nuint length, string address, uint most, delegate* unmanaged[Cdecl]<nint, byte*, void> happened, nint context,
        out uint width, out uint height, out nint video);

    [LibraryImport(Lib)] internal static partial void rise_video_loop_close(nint video);
    [LibraryImport(Lib)] internal static partial RiseStatus rise_video_loop_play(nint video, [MarshalAs(UnmanagedType.U1)] bool isPlaying);

    [LibraryImport(Lib)]
    internal static partial RiseStatus rise_video_loop_take(nint video, byte* pixels, nuint length, [MarshalAs(UnmanagedType.U1)] out bool isNew);

    // The video of a player
    [LibraryImport(Lib)]
    internal static partial RiseStatus rise_screen_open(
        RisePlayerHandle player, delegate* unmanaged[Cdecl]<nint, byte*, void> failed, nint context,
        [MarshalAs(UnmanagedType.U1)] out bool isOnCard, out nint screen);

    [LibraryImport(Lib)] internal static partial void rise_screen_close(nint screen);
    [LibraryImport(Lib)] internal static partial RiseStatus rise_screen_fit(nint screen, uint width, uint height, out nint surface);
    [LibraryImport(Lib)] internal static partial RiseStatus rise_screen_show(nint screen, [MarshalAs(UnmanagedType.U1)] bool isShown);
    [LibraryImport(Lib)] internal static partial RiseStatus rise_screen_redraw(nint screen);

    [LibraryImport(Lib)]
    internal static partial RiseStatus rise_screen_read(
        nint screen, byte* pixels, nuint length, uint width, uint height, [MarshalAs(UnmanagedType.U1)] out bool isNew);

    [LibraryImport(Lib)] internal static partial ulong rise_screen_frames(nint screen);

    // The desktop
    [LibraryImport(Lib)]
    internal static partial RiseStatus rise_desktop_listen(delegate* unmanaged[Cdecl]<nint, byte*, void> events, nint context);

    // Native extensions
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static unsafe partial RiseStatus rise_native_extension_load(string path, string dataFolder, delegate* unmanaged[Cdecl]<nint, int, byte*, byte*, ulong, void> callback, nint context, out nint extension);
    [LibraryImport(Lib)] internal static partial RiseStatus rise_native_extension_start(nint extension);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_native_extension_invoke(nint extension, string name, string? json, ulong token);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_native_extension_deliver(nint extension, string name, string? json);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_native_extension_reply(nint extension, ulong token, string? json);

    // The lyrics that are sung now
    [LibraryImport(Lib)] internal static partial RiseStatus rise_lyrics_clock_open(out nint clock);
    [LibraryImport(Lib)] internal static partial void rise_lyrics_clock_close(nint clock);
    [LibraryImport(Lib)] internal static partial RiseStatus rise_lyrics_clock_sample(nint clock, double positionMs, [MarshalAs(UnmanagedType.U1)] bool isPlaying);
    [LibraryImport(Lib)] internal static partial RiseStatus rise_lyrics_clock_jump(nint clock, double positionMs);
    [LibraryImport(Lib)] internal static unsafe partial RiseStatus rise_lyrics_clock_lines(nint clock, long* starts, nuint count);
    [LibraryImport(Lib)] internal static partial RiseLyricsNow rise_lyrics_clock_now(nint clock, double offsetMs);

    // The beat, and the network
    [LibraryImport(Lib)] internal static partial RiseStatus rise_beat_open(out nint beat);
    [LibraryImport(Lib)] internal static partial void rise_beat_close(nint beat);
    [LibraryImport(Lib)] internal static partial RiseStatus rise_beat_listen(nint beat, [MarshalAs(UnmanagedType.U1)] bool isOn);
    [LibraryImport(Lib)] internal static partial double rise_beat_next(nint beat, double elapsedMs);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] internal static partial bool rise_is_online();

    // Visualiser
    [LibraryImport(Lib)] internal static partial RiseStatus rise_visual_open(out nint visual, out nint surface);
    [LibraryImport(Lib)] internal static partial void rise_visual_close(nint visual);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_visual_change(nint visual, string changesJson);

    [LibraryImport(Lib)] internal static partial RiseStatus rise_visual_resize(nint visual, float width, float height, float scale);
    [LibraryImport(Lib)] internal static partial ulong rise_visual_frames(nint visual);

    // Conversion
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_conversion_new(string requestJson, out nint conversion);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_conversion_run(
        nint conversion, string libraryPath,
        delegate* unmanaged[Cdecl]<nint, double, byte> progress, nint context);
    [LibraryImport(Lib)] internal static partial void rise_conversion_free(nint conversion);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_conversion_stop(string source);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_rip(
        string libraryPath, string requestJson, byte* cover, nuint coverLen,
        delegate* unmanaged[Cdecl]<nint, nuint, double, byte> progress, nint context);

    // Player
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_player_open(
        string libraryPath, string settingsJson, delegate* unmanaged[Cdecl]<nint, byte*, void> events, nint context, out nint player);

    [LibraryImport(Lib)] internal static partial RiseStatus rise_player_shut_down(RisePlayerHandle player);
    [LibraryImport(Lib)] internal static partial void rise_player_close(nint player);
    [LibraryImport(Lib)] internal static partial RiseStatus rise_player_state(RisePlayerHandle player, out RisePlayerState state);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_player_load(RisePlayerHandle player, string requestJson, out RiseBuffer loadedJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_player_call(RisePlayerHandle player, string method, byte* args, out RiseBuffer answer);

    // Streaming services
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_client_open(
        string folder, string cacheFolder, RiseCoreTasks coreDoes, delegate* unmanaged[Cdecl]<nint, RiseClientEvent, ulong, byte*, nuint, byte*, nuint, nint, void> events,
        nint context, out nint client);

    [LibraryImport(Lib)] internal static partial void rise_client_close(nint client);
    [LibraryImport(Lib)] internal static partial RiseStatus rise_sink_write(nint sink, byte* data, nuint length);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_client_answer(
        RiseClientHandle client, ulong id, ushort status, byte* body, nuint length, string? url, string? mediaType);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_client_call(RiseClientHandle client, string method, byte* args, out RiseBuffer answer);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_client_start(RiseClientHandle client, ulong id, string method, byte* args);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_client_ask_library(RiseClientHandle client, ulong id, HubCatalogHandle library, string method, byte* args);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_client_ask_library(RiseClientHandle client, ulong id, nint library, string method, byte* args);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_client_call_library(RiseClientHandle client, HubCatalogHandle library, string method, byte* args, out RiseBuffer answer);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_client_call_library(RiseClientHandle client, nint library, string method, byte* args, out RiseBuffer answer);

    [LibraryImport(Lib)] internal static partial RiseStatus rise_client_cancel(RiseClientHandle client, ulong id);

    // Library index
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_library_open(string dbPath, out nint library);

    [LibraryImport(Lib)] internal static partial void rise_library_close(nint library);

    [LibraryImport(Lib)]
    internal static partial RiseStatus rise_library_listen(
        LibraryIndexHandle library, delegate* unmanaged[Cdecl]<nint, RiseLibraryEvent, byte*, void> listener, nint context);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_library_watch(LibraryIndexHandle library, string requestJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_library_scan(LibraryIndexHandle library, string requestJson, out RiseBuffer summaryJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_library_refresh(LibraryIndexHandle library, string pathsJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_library_query(
        LibraryIndexHandle library, nuint offset, nuint limit, string? search, out RiseBuffer pageJson);

    [LibraryImport(Lib)] internal static partial RiseStatus rise_library_last_indexed(LibraryIndexHandle library, out long unixMs);

    // Playlists
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_playlists_call(
        SettingsHandle settings, nint library, string folder, string method, byte* args, out RiseBuffer answer);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_settings_call(SettingsHandle settings, string method, byte* args, out RiseBuffer answer);

    // Playback
    [LibraryImport(Lib)]
    internal static partial RiseStatus rise_repeat_mode_next(byte current, [MarshalAs(UnmanagedType.U1)] bool queueHasMultiple, out byte next);

    // Web players
    [LibraryImport(Lib)] internal static partial RiseStatus rise_client_player_state(RiseClientHandle client, int service, out RiseWebState state);

    // The play queue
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
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_queue_edit(
        QueueHandle queue, string orderJson, [MarshalAs(UnmanagedType.U1)] bool shuffling, [MarshalAs(UnmanagedType.U1)] out bool changed);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_queue_add(
        QueueHandle queue, string pathsJson, [MarshalAs(UnmanagedType.U1)] bool playNext, [MarshalAs(UnmanagedType.U1)] bool shuffling);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_queue_remove(
        QueueHandle queue, string positionsJson, [MarshalAs(UnmanagedType.U1)] bool shuffling, out QueueRemoval removal);

    [LibraryImport(Lib)]
    internal static partial RiseStatus rise_queue_undo(
        QueueHandle queue, [MarshalAs(UnmanagedType.U1)] bool shuffling, [MarshalAs(UnmanagedType.U1)] out bool undone, [MarshalAs(UnmanagedType.U1)] out bool nowShuffling);

    [LibraryImport(Lib)] internal static partial RiseStatus rise_queue_clear(QueueHandle queue);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_queue_gather(
        QueueHandle queue, nuint place, string? path, [MarshalAs(UnmanagedType.U1)] bool shuffling, out QueueGathered gathered);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_queue_replace_song(QueueHandle queue, string path, string copy);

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
    internal static partial RiseStatus rise_queue_upcoming(
        QueueHandle queue, byte repeat, [MarshalAs(UnmanagedType.U1)] bool shuffling, [MarshalAs(UnmanagedType.U1)] bool stopsAfter, out RiseBuffer upcomingJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_queue_went_on_to(
        QueueHandle queue, string path, [MarshalAs(UnmanagedType.U1)] bool repeatAll, [MarshalAs(UnmanagedType.U1)] bool shuffling, [MarshalAs(UnmanagedType.U1)] out bool moved);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_queue_fill_from_folder(
        QueueHandle queue, string path, string filesJson, [MarshalAs(UnmanagedType.U1)] bool shuffling, [MarshalAs(UnmanagedType.U1)] out bool filled);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_queue_drop_under(QueueHandle queue, string root, out QueueRemoval removal);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_queue_call(QueueHandle queue, string method, byte* args, out RiseBuffer answer);

    // Library hub
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_hub_catalog_open(LibraryIndexHandle library, string hiddenJson, RiseClientHandle client, out nint catalog);

    // Without a streaming client, which is null then.
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_hub_catalog_open(LibraryIndexHandle library, string hiddenJson, nint client, out nint catalog);

    [LibraryImport(Lib)] internal static partial void rise_hub_catalog_close(nint catalog);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_hub_catalog_entries(HubCatalogHandle catalog, string requestJson, out RiseBuffer entriesJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_hub_catalog_rows_for_paths(HubCatalogHandle catalog, string pathsJson, out RiseBuffer entriesJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_hub_catalog_artists_in(HubCatalogHandle catalog, string creditsJson, out RiseBuffer namesJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_hub_catalog_call(HubCatalogHandle catalog, string method, byte* args, out RiseBuffer answer);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_hub_catalog_search(HubCatalogHandle catalog, string requestJson, out RiseBuffer sectionsJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_hub_catalog_available_filters(HubCatalogHandle catalog, string query, out RiseBuffer filtersJson);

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
    internal static partial RiseStatus rise_settings_resume_start(SettingsHandle settings, string path, out ResumeStartKind kind, out long ms);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_settings_resume_update(
        SettingsHandle settings, string path, long positionMs, long durationMs, [MarshalAs(UnmanagedType.U1)] out bool changed);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_settings_resume_clear(SettingsHandle settings, string? path);

    [LibraryImport(Lib)] internal static partial RiseStatus rise_settings_recent(SettingsHandle settings, out RiseBuffer itemsJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_settings_recent_record(SettingsHandle settings, string itemJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_settings_recent_update(SettingsHandle settings, string itemJson);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_settings_recent_clear(SettingsHandle settings, string? path);

    // Streaming
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial RiseStatus rise_streaming_parse_link(string url, out RiseBuffer linkJson);
}
