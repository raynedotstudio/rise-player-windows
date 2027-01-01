# Building Rise Player for Windows

Rise Player for Windows is made from three repositories. This one has the app. [rise-player-core](https://github.com/raynedotstudio/rise-player-core) finds and plays your media, and is shared with the Mac version. [rise-player-extensions](https://github.com/raynedotstudio/rise-player-extensions) has the extensions, and the library the app loads them with.

## What you need

- Windows 10 1903 or later
- Visual Studio with the **WinUI application development** and **Desktop development with C++** workloads
- The .NET 10 SDK
- [Rust](https://rustup.rs)

## Getting the code

Clone all three repositories into the same folder:

```
git clone https://github.com/raynedotstudio/rise-player-windows.git
git clone https://github.com/raynedotstudio/rise-player-core.git
git clone https://github.com/raynedotstudio/rise-player-extensions.git
```

If the core is somewhere else, set the environment variable `RiseCoreFolder` to its folder.

## Building

Open `rise-media-suite.sln`, choose your platform and build. The core is built along with the app, and only again when it has changed. The first build takes several minutes.

If you build in Debug, the About page says **Dev** and the commit instead of the version.

### libmpv

`libmpv-2.dll` isn't in the repository. Without it the app builds, but can't play anything. [NOTICE.txt](/apps/Rise.Player.App/Native/NOTICE.txt) says which one you need, and it goes in `apps/Rise.Player.App/Native/<platform>`.

### Extensions

The library that loads extensions is in rise-player-extensions, so the app won't build without it. To make your own, see the [extensions document](https://github.com/raynedotstudio/rise-player-extensions/blob/main/docs/EXTENSIONS.md).

## If you change the core

The app builds whatever is in your `rise-player-core` folder. GitHub builds it with one commit of the core instead, which is saved in `rise-player-core.commit`. When you change both:

1. Commit and push the core.
2. Build the app. This puts your commit in `rise-player-core.commit`.
3. Commit that file along with your changes to the app.

If you haven't pushed the core yet, or you're on an older commit, you'll get a warning when you build. To build an older version of the app, check out the commit in its `rise-player-core.commit` file first.

There's more on this in the [core's building instructions](https://github.com/raynedotstudio/rise-player-core/blob/main/docs/BUILD.md#if-you-change-the-core).

## Versions

Every part of Rise Player has its own version, made of the year, the month and a build number. It only changes when that part does.

| Version | Shown as |
| --- | --- |
| `27.1.101` to `27.1.199` | 27.1 Experimental 1, 2 and so on |
| `27.1.201` to `27.1.299` | 27.1 Preview 1, 2 and so on |
| `27.1.300` | 27.1, the release |
| `27.1.301` | 27.1.1, the first fix |

The month is the one it comes out in, so if 27.1 isn't ready until February, it becomes 27.2. Please don't go back to a lower number, as nobody would get the update.

You'll find them in:

- **Windows app:** `apps/Rise.Player.App/Package.appxmanifest` in [rise-player-windows](https://github.com/raynedotstudio/rise-player-windows). This one needs a `0` at the end, like `27.1.201.0`
- **Mac app:** **Marketing Version** in the target's build settings, in [rise-player-swift](https://github.com/raynedotstudio/rise-player-swift). The build number follows it
- **Core:** `Cargo.toml` in [rise-player-core](https://github.com/raynedotstudio/rise-player-core)
- **Extensions:** `manifest.json` for each extension, in [rise-player-extensions](https://github.com/raynedotstudio/rise-player-extensions)

Experimental and preview versions are called **Rise Player Experimental** and **Rise Player Preview**, and use the icons in `Assets/Experimental` and `Assets/Preview`. You only need to change the version, as the build does the rest.

## Core updates

You can update the core from **Settings > Components** without installing a new version of the app. Updates come from the [rise-player-core releases](https://github.com/raynedotstudio/rise-player-core/releases) and are saved in `%LOCALAPPDATA%\Rise Media Player\Core`. The app checks that they're signed by us and that they work with your version. If Rise Player doesn't start after an update, it goes back to the core it came with.

## Finding your way

These are in `apps/Rise.Player.App/Player`, unless they start with `libraries`:

| Folder | What's in it |
| --- | --- |
| `Pages` | The library, Now Playing, Settings and other pages |
| `Windows` | The Settings window, and other windows of their own |
| `Controls` | Controls that pages share |
| `ViewModels` | What's behind each page |
| `Playback` | Playback with libmpv |
| `Streaming` | Apple Music, Spotify and Explore |
| `Extensions` | Loading extensions, and what they can ask the app for |
| `Services` and `Helpers` | Artwork, sharing, logs and other things the app shares |
| `libraries/Rise.Library` | The C# side of the core's C interface |
| `libraries/Rise.Player.Core` | Rules and models that don't need a user interface |
