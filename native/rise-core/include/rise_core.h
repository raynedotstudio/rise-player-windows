#pragma once

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef struct RiseLibraryDb RiseLibraryDb;
typedef struct RisePlaybackQueue RisePlaybackQueue;

typedef struct RiseMediaTags {
    char* title;
    char* artist;
    char* album;
    char* genre;
    uint32_t year;
    uint32_t track_number;
    uint64_t duration_ms;
    double rating;
    uint8_t has_rating;
    uint8_t is_video;
    uint8_t* artwork_ptr;
    size_t artwork_len;
} RiseMediaTags;

typedef struct RiseIndexedItem {
    char* path;
    char* name;
    char* extension;
    int64_t size_bytes;
    int64_t modified_ticks;
    int64_t created_ticks;
    char* title;
    char* album;
    char* artist;
    char* genre;
    uint32_t year;
    int64_t duration_ms;
    double rating;
    uint8_t has_rating;
    uint32_t track_number;
} RiseIndexedItem;

int32_t rise_read_tags(const char* path_utf8, uint8_t include_artwork, RiseMediaTags* out_tags);
void rise_free_tags(RiseMediaTags* tags);

int32_t rise_write_tags(
    const char* path_utf8,
    const char* title_utf8,
    const char* artist_utf8,
    const char* album_utf8,
    const char* album_artist_utf8,
    const char* genre_utf8,
    uint32_t track_number,
    uint32_t track_count,
    uint32_t year,
    const uint8_t* artwork_ptr,
    size_t artwork_len);

RiseLibraryDb* rise_library_open(const char* db_path_utf8);
void rise_library_close(RiseLibraryDb* handle);

int32_t rise_library_scan(
    RiseLibraryDb* handle,
    const char* const* folders,
    size_t folder_count,
    const char* const* extensions,
    size_t extension_count,
    uint8_t* out_changed);

uint8_t rise_library_get_last_indexed(RiseLibraryDb* handle, int64_t* out_ticks);

int32_t rise_library_query_items(
    RiseLibraryDb* handle,
    size_t offset,
    size_t limit,
    const char* search_utf8,
    RiseIndexedItem** out_items,
    size_t* out_count,
    size_t* out_total_count);

void rise_library_free_items(RiseIndexedItem* items, size_t count);

int32_t rise_normalize_search_text(const char* input_utf8, uint8_t* out_buf, size_t out_cap);

int32_t rise_score_search_entry(
    const char* title_utf8,
    const char* artist_utf8,
    const char* album_utf8,
    const char* filename_utf8,
    const char* normalized_lyrics_utf8,
    const char* normalized_query_utf8);

int32_t rise_contains_normalized(const char* text_utf8, const char* normalized_query_utf8);

int32_t rise_score_youtube_candidate(
    const char* track_title_utf8,
    int64_t track_duration_ms,
    const char* candidate_title_utf8,
    int64_t candidate_duration_ms);

void rise_bgra_copy_opaque(
    const uint8_t* src_ptr,
    size_t src_stride,
    uint8_t* dst_ptr,
    size_t width,
    size_t height);

int32_t rise_sample_caption_luminance(
    const uint8_t* pixels_ptr,
    size_t width,
    size_t height,
    double caption_left,
    double caption_width,
    double caption_height,
    double image_width,
    double image_height,
    double image_left,
    double image_top,
    double tint);

int32_t rise_is_spherical_video_file(const char* path_utf8);
int32_t rise_is_spherical_video_bytes(const uint8_t* data_ptr, size_t data_len, const char* extension_utf8);

int32_t rise_album_match_key(const char* input_utf8, uint8_t* out_buf, size_t out_cap);
int32_t rise_is_same_album(const char* apple_album_utf8, const char* youtube_album_utf8);

int32_t rise_extract_dominant_bgra(
    const uint8_t* pixels_ptr,
    size_t width,
    size_t height,
    uint8_t* out_r,
    uint8_t* out_g,
    uint8_t* out_b);

void rise_free_string(char* ptr_utf8);

void rise_normalize_youtube_track(
    const char* title_utf8,
    const char* author_utf8,
    char** out_title,
    char** out_artist);

RisePlaybackQueue* rise_queue_create(void);
void rise_queue_destroy(RisePlaybackQueue* handle);
size_t rise_queue_count(const RisePlaybackQueue* handle);
size_t rise_queue_index(const RisePlaybackQueue* handle);
void rise_queue_set_index(RisePlaybackQueue* handle, size_t index);
int32_t rise_queue_replace(RisePlaybackQueue* handle, const char* const* paths, size_t path_count, size_t index);
int32_t rise_queue_remove_at(RisePlaybackQueue* handle, size_t position);
void rise_queue_move(RisePlaybackQueue* handle, size_t from, size_t to);
void rise_queue_clear(RisePlaybackQueue* handle);
int32_t rise_queue_step_next(RisePlaybackQueue* handle, uint8_t repeat_all, uint8_t shuffling);
int32_t rise_queue_step_previous(RisePlaybackQueue* handle, uint8_t repeat_all, uint8_t shuffling);
ptrdiff_t rise_queue_next_index(const RisePlaybackQueue* handle, uint8_t repeat_all, uint8_t shuffling);

double rise_resolve_video_aspect(double width, double height, double rotation, double reported_aspect);

int32_t rise_is_apple_music_url(const char* url_utf8);
int32_t rise_apple_music_lookup_id(const char* url_utf8, char** out_id);
int32_t rise_parse_spotify_url(const char* url_utf8, uint8_t* out_kind, char** out_id);

int32_t rise_mpv_is_enabled(const char* value_utf8);
double rise_mpv_parse_positive(const char* value_utf8);
int32_t rise_mpv_try_parse_finite(const char* value_utf8, double* out_val);
uint8_t rise_next_repeat_mode(uint8_t current, uint8_t queue_has_multiple);
uint8_t rise_toggled_fit_mode(uint8_t current);

int32_t rise_compute_cd_disc_id(
    int32_t lead_out_lba,
    const int32_t* track_numbers,
    const int32_t* track_start_lbas,
    const uint8_t* track_is_audio,
    size_t track_count,
    char** out_id);

typedef struct RisePlayerPageMetrics {
    uint8_t compact_layout;
    double page_padding;
    double horizontal_margin;
    double music_margin;
    double controls_padding;
    double card_margin;
    double subtitle_side_margin;
} RisePlayerPageMetrics;

typedef struct RiseControlsRevealInput {
    uint8_t has_media;
    uint8_t is_playing;
    uint8_t controls_show_when_paused;
    uint8_t pointer_inside;
    uint8_t leaving;
    uint8_t active;
    uint8_t keyboard_controls;
    uint8_t touch_controls;
    uint8_t keyboard_focus;
    int32_t open_flyouts;
    uint8_t scrubbing;
    uint8_t show_properties;
    uint8_t is_busy;
    uint8_t has_error;
} RiseControlsRevealInput;

double rise_clamp_sidebar_width(double requested, double window_width);
RisePlayerPageMetrics rise_player_page_metrics(double window_width, double column_width);
double rise_detail_artwork_size(double content_width);
int32_t rise_should_reveal_controls(RiseControlsRevealInput input);
uint8_t rise_decide_controls_surface(uint8_t has_media, uint8_t reveal, uint8_t surface_visible, uint8_t hiding);
int32_t rise_window_hover_is_inside(int32_t point_x, int32_t point_y, int32_t left, int32_t top, int32_t right, int32_t bottom);
int32_t rise_window_hover_within_leave_grace(int64_t left_timestamp, int64_t now, int64_t grace_ticks);

typedef struct RiseSphericalViewState {
    double yaw;
    double pitch;
    double fov;
} RiseSphericalViewState;

RiseSphericalViewState rise_spherical_view_look(RiseSphericalViewState view, double yaw_degrees, double pitch_degrees);
RiseSphericalViewState rise_spherical_view_zoom(RiseSphericalViewState view, double fov_degrees);
void rise_spherical_drag_delta(
    double fov,
    double from_x,
    double from_y,
    double to_x,
    double to_y,
    double surface_width,
    double surface_height,
    double* out_yaw,
    double* out_pitch);

typedef struct RiseSeekToolTipPosition {
    double left;
    double top;
} RiseSeekToolTipPosition;

typedef struct RisePlayerArtworkSizes {
    double artwork;
    double compact_artwork;
    double info_max_width;
    double compact_card_max_width;
} RisePlayerArtworkSizes;

typedef struct RiseMusicNowPlayingLayoutResult {
    uint8_t placement;
    double artwork_size;
    double info_max_width;
    double column_spacing;
    double row_spacing;
} RiseMusicNowPlayingLayoutResult;

double rise_controls_lift_compact_card(uint8_t revealed, double controls_height, double lift_gap);
double rise_controls_lift_music_card(uint8_t revealed, double seek_slider_height);
int32_t rise_controls_lift_should_animate(double target, double last);
RiseSeekToolTipPosition rise_place_seek_tooltip(
    double slider_origin_x,
    double slider_origin_y,
    double slider_x,
    double tip_width,
    double tip_height,
    double window_width);
RisePlayerArtworkSizes rise_calculate_player_artwork_sizes(double window_width, double window_height);
RiseMusicNowPlayingLayoutResult rise_calculate_music_now_playing_layout(
    double left_area_width,
    double available_height,
    double natural_info_width,
    double stacked_info_height);

int32_t rise_render_playlist(
    uint8_t format,
    const char* const* entries,
    size_t entry_count,
    const char* description_utf8,
    char** out_text);

uint32_t rise_transport_visible_controls(uint32_t bar, uint32_t available, uint32_t in_queue_header);
uint32_t rise_calculate_transport_controls(
    double available_width,
    const uint32_t* control_ids,
    const double* control_widths,
    size_t width_count,
    double fixed_right_width,
    uint8_t video,
    const char* layout_text_utf8,
    uint8_t time_on_seek_bar,
    uint8_t shuffle_repeat_in_queue);

typedef struct RiseMpvEngine RiseMpvEngine;

RiseMpvEngine* rise_mpv_open(const char* library_path_utf8);
void rise_mpv_destroy(RiseMpvEngine* handle);
int32_t rise_mpv_command(RiseMpvEngine* handle, const char* const* args, size_t arg_count);
int32_t rise_mpv_set_property_string(RiseMpvEngine* handle, const char* name_utf8, const char* value_utf8);
int32_t rise_mpv_get_property_string(RiseMpvEngine* handle, const char* name_utf8, char** out_value);
int32_t rise_mpv_wait_event(RiseMpvEngine* handle, double timeout_seconds, int32_t* out_event_id, int32_t* out_error);

int32_t rise_parse_apple_music_tracks_json(const char* json_utf8, char** out_tracks_json);
int32_t rise_parse_spotify_embed_html_json(const char* html_utf8, char** out_tracks_json);

int32_t rise_settings_load_json(const char* path_utf8, char** out_json);
int32_t rise_settings_save_json(const char* path_utf8, const char* json_utf8);

int32_t rise_parse_lrc_json(const char* content_utf8, char** out_lines_json);
int32_t rise_classify_media_device(
    const char* id_utf8,
    const char* name_utf8,
    const char* manufacturer_utf8,
    const char* model_utf8,
    int32_t wpd_device_type,
    uint8_t is_mass_storage,
    uint8_t has_ipod_control,
    uint8_t* out_kind);

#ifdef __cplusplus
}
#endif
