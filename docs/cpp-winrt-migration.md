# C++/WinRT + Rust Migration Guide

This document tracks the incremental migration of Rise Player from C#/.NET WinUI 3 to **C++/WinRT + Rust (`rise_core`)** and [`lgztx96/CommunityToolkit.WinUI`](https://github.com/lgztx96/CommunityToolkit.WinUI/tree/master).

## Current Native Architecture
- **Rust Backend (`native/rise-core`)**:
  - Tag reading/writing (`tags.rs`)
  - SQLite library indexing & parallel scanning (`library.rs`)
  - Search normalization & fuzzy scoring (`search.rs`)
  - YouTube candidate matching (`matching.rs`)
  - Video pixel copy & caption luminance sampling (`video.rs`)
  - Spherical 360° MP4/Matroska container detection (`spherical.rs`)
  - C ABI header: `native/rise-core/include/rise_core.h`
- **C++20 RAII Bridge (`native/rise-winui`)**:
  - `RiseCoreClient.hpp` wraps `rise_core.h` with RAII (`std::unique_ptr`, scope guards).
  - `CMakeLists.txt` exposes `rise_winui_core`.

## CommunityToolkit.WinUI -> lgztx96/CommunityToolkit.WinUI Mapping

| Current NuGet Package (`Directory.Packages.props`) | `lgztx96/CommunityToolkit.WinUI` Status | Notes |
|---|---|---|
| `CommunityToolkit.WinUI.Controls.SettingsControls` | Supported (`SettingsCard`, `SettingsExpander`) | Drop-in XAML/C++ port |
| `CommunityToolkit.WinUI.Controls.Segmented` | Supported (`Segmented`) | Drop-in XAML/C++ port |
| `CommunityToolkit.WinUI.Controls.ColorPicker` | Supported (`ColorPicker`, `ColorPickerButton`) | Drop-in XAML/C++ port |
| `CommunityToolkit.WinUI.Controls.Sizers` | Supported (`ContentSizer`, `GridSplitter`, `PropertySizer`) | Drop-in XAML/C++ port |
| `CommunityToolkit.WinUI.Controls.Primitives` | Partial (`SwitchPresenter`, `UniformGrid`, `StaggeredLayout`) | Verify exact controls used per page |
| `CommunityToolkit.WinUI.Animations` | Custom / Composition API | Replace with `Windows.UI.Composition` / WinUI Storyboards in C++ |
| `CommunityToolkit.WinUI.Extensions` | Custom helpers | Replace with C++/WinRT attached property helpers |
| `CommunityToolkit.Labs.WinUI.Controls.TitleBar` | Native WinUI 3 `TitleBar` | Use `Microsoft.UI.Xaml.Controls.TitleBar` in Windows App SDK |
| `CommunityToolkit.Labs.WinUI.ColorAnalyzer` | Custom (move to Rust `rise_core`) | Quantize artwork pixels in Rust for higher speed |
| `CommunityToolkit.Labs.WinUI.Controls.TokenView` | Custom C++/WinRT `ItemsControl` | Wrap `ItemsRepeater` / `ListView` with selection |
| `CommunityToolkit.Mvvm` | C++/WinRT `INotifyPropertyChanged` + `RelayCommand` | Use standard C++/WinRT `implements` + `event` macros |

## Prerequisites to Compile C++/WinRT Targets
1. Visual Studio C++ build tools (`Microsoft.VisualStudio.Component.VC.Tools.x86.x64`)
2. Windows 10/11 SDK (`10.0.26100.0` or matching `Directory.Build.props`)
3. `Microsoft.Windows.CppWinRT` NuGet / `cppwinrt.exe`
4. Clone `https://github.com/lgztx96/CommunityToolkit.WinUI` into `native/external/CommunityToolkit.WinUI`
