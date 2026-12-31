# Building Rise Player

Rise Player for Windows is two repositories. This one has the app, its extensions and the C# that talks to the core. [rise-player-core](https://github.com/raynedotstudio/rise-player-core) has the core, which is written in Rust and shared with other platforms.

## What you need

- Windows 10 1903 or later
- Visual Studio with the **WinUI application development** workload, and the .NET 10 SDK
- [Rust](https://rustup.rs), with the **Desktop development with C++** workload of Visual Studio

## Getting the code

Clone both repositories into the same folder:

```
git clone https://github.com/raynedotstudio/rise-player-windows.git
git clone https://github.com/raynedotstudio/rise-player-core.git
```

```
Any folder
├── rise-player-core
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

## Core updates

You can update the core from **Settings > Components** without installing a new version of the app. Updates come from the [rise-player-core releases](https://github.com/raynedotstudio/rise-player-core/releases) and are saved in `%LOCALAPPDATA%\Rise Media Player\Core`. The app checks that they're signed by us and that they work with your version. If Rise Player doesn't start after an update, it goes back to the core it came with.
