# Building Rise Player

Rise Player for Windows is three repositories. This one has the app and the C# that talks to the core. [rise-player-core](https://github.com/raynedotstudio/rise-player-core) has the core, which is written in Rust and shared with other platforms. [rise-player-extensions](https://github.com/raynedotstudio/rise-player-extensions) has the extensions, and the library the app loads them with.

## What you need

- Windows 10 1903 or later
- Visual Studio with the **WinUI application development** workload, and the .NET 10 SDK
- [Rust](https://rustup.rs), with the **Desktop development with C++** workload of Visual Studio

## Getting the code

Clone all three repositories into the same folder:

```
git clone https://github.com/raynedotstudio/rise-player-windows.git
git clone https://github.com/raynedotstudio/rise-player-core.git
git clone https://github.com/raynedotstudio/rise-player-extensions.git
```

```
Any folder
├── rise-player-core
├── rise-player-extensions
└── rise-player-windows
```

If the core is somewhere else, set the environment variable `RiseCoreFolder` to its folder.

## Building

Open `rise-media-suite.sln`, choose your platform and build. The core is built along with the app, and only again when it has changed. The first build takes several minutes.

`libmpv-2.dll` is not in the repository. Without it the app builds, but plays nothing. [NOTICE.txt](/apps/Rise.Player.App/Native/NOTICE.txt) says which one belongs in `apps/Rise.Player.App/Native/<platform>`.

## If you change the core

The app is always built with one commit of the core, which is saved in `rise-player-core.commit`. This is the one GitHub uses. On your PC, it builds whatever is in your `rise-player-core` folder.

**When you change both:**
* Commit and push the core
* Build the app. This puts your commit in `rise-player-core.commit`
* Commit that file along with your changes to the app

If you haven't pushed the core yet, or you're on an older commit, you'll get a warning when you build. To build an older version of the app, check out the commit in its `rise-player-core.commit` file first.

## Versions

Every part of Rise Player has its own version, made of the year, the month and a build number. It only changes when that part does.

* `27.1.101` is **27.1 Experimental 1**, `27.1.102` is **27.1 Experimental 2**, and so on up to 199
* `27.1.201` is **27.1 Preview 1**, `27.1.202` is **27.1 Preview 2**, and so on up to 299
* `27.1.300` is **27.1**, the release
* `27.1.301` is **27.1.1**, the first fix

The month is the one it comes out in, so if 27.1 isn't ready until February, it becomes 27.2. Please don't go back to a lower number, as nobody would get the update.

You'll find them in:
* `apps/Rise.Player.App/Package.appxmanifest` for the app. This one needs a `0` at the end, like `27.1.201.0`
* `manifest.json` for each extension, in rise-player-extensions
* `Cargo.toml` for the core

When the app is an experimental or preview version, it's called **Rise Player Experimental** or **Rise Player Preview** and uses the icons in `Assets/Experimental` or `Assets/Preview`. You only need to change the version, as the build does the rest.

If you build in Debug, the About page says **Dev** and the commit instead.

## Core updates

You can update the core from **Settings > Components** without installing a new version of the app. Updates come from the [rise-player-core releases](https://github.com/raynedotstudio/rise-player-core/releases) and are saved in `%LOCALAPPDATA%\Rise Media Player\Core`. The app checks that they're signed by us and that they work with your version. If Rise Player doesn't start after an update, it goes back to the core it came with.
