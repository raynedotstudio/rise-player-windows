# Third-party work

How Apple's component is loaded, where its functions are, how its sound is laid out, and which parts
of macOS it needs were found by [Ferrosphere](https://github.com/p4block/ferrosphere), which does the
same on Linux. `image.rs`, `engine.rs`, `mac.rs` and `sound.rs` are adapted from it.

> Copyright © 2026 Ferrosphere contributors. Available under the WTFPL, version 2, without warranty to
> the extent permitted by applicable law.

`VisualizerService` is Apple's. It is not part of this repository, of the app or of the visualiser
extension that comes with it, and must not be added to any of them: `get.ps1` and `get.sh` take it out of
the iTunes installer that Apple still offers, and what they make with it must stay on the same computer.
Magnetosphere was made by Robert Hodgin and The Barbarian Group.
