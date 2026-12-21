use serde::{Deserialize, Serialize};
use std::fs;
use std::path::Path;

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(default)]
pub struct PlayerSettings {
    pub theme: String,
    pub language: String,
    pub volume: f64,
    pub volume_boost_percent: i32,
    pub crossfade_enabled: bool,
    pub crossfade_seconds: i32,
    pub seek_back_seconds: i32,
    pub seek_forward_seconds: i32,
    pub embed_external_subtitles: bool,
    pub audio_device: String,
    pub cd_rip_format: String,
    pub cd_rip_bitrate: i32,
    pub streaming_enabled: bool,
    pub stream_quality: String,
    pub browser_cookies: bool,
    pub visualiser_colour_source: String,
    pub custom_colour: String,
    pub hub_material: String,
    pub acrylic_opacity: i32,
    pub window_glaze_enabled: bool,
    pub window_glaze_opacity: i32,
    pub notice_timeout_seconds: i32,
    pub controls_show_when_paused: bool,
    pub controls_dismiss_seconds: i32,
    pub auto_resume: bool,
    pub auto_resize: bool,
    pub start_in_content_hub: bool,
    pub show_recent_media: bool,
    pub sidebar_width: f64,
    pub content_hub_sidebar_width: f64,
}

impl Default for PlayerSettings {
    fn default() -> Self {
        Self {
            theme: "Default".to_string(),
            language: "en-GB".to_string(),
            volume: 1.0,
            volume_boost_percent: 0,
            crossfade_enabled: false,
            crossfade_seconds: 3,
            seek_back_seconds: 10,
            seek_forward_seconds: 30,
            embed_external_subtitles: true,
            audio_device: String::new(),
            cd_rip_format: "FLAC".to_string(),
            cd_rip_bitrate: 320,
            streaming_enabled: true,
            stream_quality: "High".to_string(),
            browser_cookies: false,
            visualiser_colour_source: "AlbumArt".to_string(),
            custom_colour: "#FF3B30".to_string(),
            hub_material: "Mica".to_string(),
            acrylic_opacity: 80,
            window_glaze_enabled: true,
            window_glaze_opacity: 75,
            notice_timeout_seconds: 5,
            controls_show_when_paused: false,
            controls_dismiss_seconds: 3,
            auto_resume: true,
            auto_resize: false,
            start_in_content_hub: true,
            show_recent_media: true,
            sidebar_width: 260.0,
            content_hub_sidebar_width: 240.0,
        }
    }
}

impl PlayerSettings {
    pub fn sanitized(mut self) -> Self {
        self.volume = self.volume.clamp(0.0, 1.0);
        self.volume_boost_percent = self.volume_boost_percent.clamp(0, 100);
        self.crossfade_seconds = self.crossfade_seconds.clamp(1, 12);
        self.acrylic_opacity = self.acrylic_opacity.clamp(10, 100);
        self.window_glaze_opacity = self.window_glaze_opacity.clamp(0, 75);
        self.notice_timeout_seconds = self.notice_timeout_seconds.clamp(1, 60);
        self.controls_dismiss_seconds = self.controls_dismiss_seconds.clamp(1, 30);
        self
    }

    pub fn load_or_default(path: &Path) -> Self {
        let Ok(raw) = fs::read_to_string(path) else {
            return Self::default();
        };
        serde_json::from_str::<Self>(&raw)
            .map(Self::sanitized)
            .unwrap_or_default()
    }

    pub fn save_atomic(&self, path: &Path) -> std::io::Result<()> {
        if let Some(parent) = path.parent() {
            fs::create_dir_all(parent)?;
        }
        let sanitized = self.clone().sanitized();
        let json = serde_json::to_string_pretty(&sanitized)
            .map_err(|e| std::io::Error::new(std::io::ErrorKind::InvalidData, e))?;
        let tmp = path.with_extension("json.tmp");
        fs::write(&tmp, json)?;
        fs::rename(tmp, path)?;
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn settings_roundtrip_and_clamp() {
        let dir = std::env::temp_dir().join("rise_core_settings_test");
        let _ = fs::remove_dir_all(&dir);
        let file = dir.join("settings.json");

        let mut s = PlayerSettings::default();
        s.volume = 2.5;
        s.volume_boost_percent = 150;
        s.theme = "Dark".to_string();
        s.save_atomic(&file).expect("save");

        let loaded = PlayerSettings::load_or_default(&file);
        assert_eq!(loaded.volume, 1.0);
        assert_eq!(loaded.volume_boost_percent, 100);
        assert_eq!(loaded.theme, "Dark");
        let _ = fs::remove_dir_all(&dir);
    }
}
