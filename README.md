<div align="center">
    <img src="https://github.com/raynedotstudio/github-resources/raw/main/branding/rise/icon_player_windows.png"
        title="Rise Player" alt="Rise Player logo" width="128" />
    <h1>Rise Player for Windows</h1>
    <p>
        <b>Brings all your media to a whole new level. 27.1 Preview is out now!</b>
    </p>
    <img src="https://github.com/raynedotstudio/github-resources/raw/main/branding/rise/screenshot_banner_27.1_windows.png"
        title="Rise Player" alt="Rise Player showing an album, a music library and Cover Flow" width="864" />
    <br/><br/>
    <a href="https://github.com/raynedotstudio/rise-player-windows/releases/latest">
        <picture>
            <source media="(prefers-color-scheme: light)" srcset="https://github.com/raynedotstudio/github-resources/raw/main/general/github_light.svg">
            <source media="(prefers-color-scheme: dark)" srcset="https://github.com/raynedotstudio/github-resources/raw/main/general/github_dark.svg">
            <img src="https://github.com/raynedotstudio/github-resources/raw/main/general/github_dark.svg" alt="Get it from GitHub" width="200"/>
        </picture>
    </a>
    <br/><br/>
    <p>Part of the Rise Media suite of applications</p>
</div>

**Rise Player** brings all of your media to a whole new level. Whether it's videos, the music stored on your devices, discs or your favourite streaming services, you'll love our player. One library for everything, with settings that are second to none.

Rise Player is a reboot of the popular indie project Rise Media Player, which was shelved in mid 2023. We said streaming services were coming soon back in 2021, and in this preview they're finally here! It's still a preview, so features and user interface elements may change. But as always, give your feedback and report issues as you find them! Enjoy.

## Appearance & design

Rise Player is built with WinUI 3 to feel at home on Windows 11, while keeping the classic features people need. It works on Windows 10 too. We use all of your favourite materials (Mica, Mica Tabbed and Acrylic), the window can take on the colours of the album or artist you're looking at, and you can move the buttons on the player to wherever you want them.

## Features

### What's new in 27.1 Preview?

- Apple Music and Spotify support! Sign in from settings to browse, search and play from your account.*1
- Fused library. Songs, albums and artists saved in Apple Music or Spotify can now show up alongside the files on your PC, on the same pages and in search.
- A new Explore page with new releases, charts, radio and recommendations from your streaming service.
- The queue has been redone. You can search it, sort it, see what you've already played, undo changes and save it as a playlist.
- Smart queue, which adds similar songs when your queue is about to run out. It uses your streaming service, or your own library if you're offline or signed out.
- Audio CDs now have their own page, with album info and artwork from MusicBrainz. You can also rip them to AAC, MP3, WMA, FLAC or ALAC.
- DVDs and Blu-rays now play too, with titles and disc menus.
- Cover Flow, favourites, and a new pop-out player.
- Thousands more visualisers to download from settings.
- Lyrics can be highlighted word by word, there's a new lyrics provider (lrcmux), and you can see song credits.
- Music videos on album pages.*2
- You can now drag a folder onto the window to add it to your library.
- Updated album pages, artist pages, search, settings and right click menus.
- Lots of work on performance and RAM usage. Some of the core has moved to Rust, with more to come.

### Included now and in previous releases

- Support for a huge range of file types and codecs with libmpv. Play videos, music, audiobooks and streams with ease.
- Animated album artwork, as well as animated artist headers and logos.
- Songs, albums, artists and videos pages with view and sorting options.
- Playlists with descriptions and custom covers. Import and export .m3u, .m3u8, .pls and .xspf.*3
- Subtitles rendered natively in WinUI with lots of customisation options, plus secondary subtitles if you need two languages at once.
- Built in visualisers, and support for Milkdrop (.milk) and Winamp Classic (.avs) presets.
- Support for 360 videos. Drag to look around.
- Edit metadata for songs, albums, artists and videos with Rise Metadata Manager, or convert them to other file types.*4
- Play links from Apple Music, Spotify and YouTube with yt-dlp.*2
- Casting, crossfade, sound profiles, chapters and keyboard shortcuts.

### Coming soon

- YouTube Music and Deezer accounts
- And more! :3

## Downloads

[Download 27.1 Preview for Windows (x64, ARM64)](https://github.com/raynedotstudio/rise-player-windows/releases/latest)

You'll need Windows 10 1903 or later. If you're on a 32-bit (x86) version of Windows, please stay on [Beta 2](https://github.com/raynedotstudio/rise-player-windows/releases/tag/v0.2.0.0-beta).

If you're new here, install the certificate first to **Local Machine > Trusted People**, then install the app. There are full steps in [getting started](https://rayne.studio/rise/help/getting-started/install/) if Windows complains about it.

> [!NOTE]
> Rise Player is still a preview, so features are subject to change and bugs may occur. Extensions are at an earlier stage than the player itself and may cause crashes.

## Help and documentation

- [Getting started](https://rayne.studio/rise/help/getting-started/install/)
- [Library and playlists](https://rayne.studio/rise/help/library/add-your-media/)
- [Player, queue, lyrics and subtitles](https://rayne.studio/rise/help/playing/the-player/)
- [Streaming services and links](https://rayne.studio/rise/help/streaming/accounts/)
- [CDs, DVDs and Blu-rays](https://rayne.studio/rise/help/discs/audio-cds/)
- [Keyboard shortcuts](https://rayne.studio/rise/help/playing/shortcuts/)
- [Troubleshooting](https://rayne.studio/rise/help/getting-started/troubleshooting/)
- [Privacy policy](/docs/PRIVACY.md)

## Contributing

If you'd like to contribute, feel free to submit a pull request. We have a [contributing document](/docs/CONTRIBUTING.md) and [building instructions](/docs/BUILD.md) that might help you out. If you'd like to work on extensions (the API is still early!), check out our [extensions document](https://github.com/raynedotstudio/rise-player-extensions/blob/main/docs/EXTENSIONS.md).

You can also help [translate Rise Player on Crowdin](https://crowdin.com/project/rise-media-player), or [submit an issue](https://github.com/raynedotstudio/rise-player-windows/issues/new/choose) if you've found a bug or have an idea.

## Credits

Rise Player is designed and developed by [Joseph Beattie (@josephbeattie)](https://github.com/josephbeattie).

It also uses these projects:

- [mpv and libmpv](https://github.com/mpv-player/mpv) are the base of Rise Player, and the reason we can support so many file types. We use [builds by shinchiro](https://github.com/shinchiro/mpv-winbuild-cmake).
- [yt-dlp](https://github.com/yt-dlp/yt-dlp) is used for links and music videos.
- [Unison](https://github.com/better-lyrics/unison), [lrcmux](https://lrcmux.dev) and [LRCLIB](https://github.com/tranxuanthang/lrclib) provide lyrics.
- [MusicBrainz](https://musicbrainz.org) and the [Cover Art Archive](https://coverartarchive.org) provide CD info, artwork and song credits.
- [libimobiledevice](https://libimobiledevice.org) is used for Apple devices.
- [TagLib#](https://github.com/mono/taglib-sharp) and the [Windows Community Toolkit](https://github.com/CommunityToolkit/Windows) are used throughout the app.

Our icon was designed by [itsDevBlaze](https://github.com/itsDevBlaze).

## Licensing

This is free software with no warranty of any kind. Sorry :(

We use the [GPL License V3](/docs/LICENSE). libmpv has [its own license](/apps/Rise.Player.App/Native/MPVLICENSE).

## Notes

*1 - Apple Music needs an active subscription and Spotify needs Premium. You can be signed in to both at once. Rise Player is not affiliated with Apple or Spotify.

*2 - Needs [yt-dlp](https://rayne.studio/rise/help/playing/links-and-streams/) to be installed. Without it, music videos from Apple Music will only play a short preview.

*3 - Descriptions for playlists will only be kept on export when using the .xspf format, as the other formats don't support them.

*4 - Rise Metadata Manager is an extension, so you can install or remove it whenever you like.
