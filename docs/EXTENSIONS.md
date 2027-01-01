# Building Rise Media Player extensions

**Note: The extensions have moved to [rise-player-extensions](https://github.com/raynedotstudio/rise-player-extensions), along with the [latest version of this guide](https://github.com/raynedotstudio/rise-player-extensions/blob/main/docs/EXTENSIONS.md). The folders mentioned here are in that repo.**

Extensions add features to Rise Media Player. The lyrics extension in `extensions\lyrics` is a good reference project. This guide covers the project layout, the manifest, building, signing, and packaging.

## 1. Project layout

Each extension lives in its own folder under `extensions\`:

```
extensions\
  tools\                  shared packaging (Rmpx.targets, Sign-Rmpx.ps1)
  shared\                 shared source files linked into extensions
  lyrics\                 example extension
	manifest.json
	risems_ex_lyrics.csproj
	Assets\icon.png
	Strings\en-US\Resources.resw
	dist\                 output (.rmpx)
```

Create a new folder for your extension and copy the lyrics layout as a starting point.

## 2. The manifest (`manifest.json`)

```json
{
  "id": "risems-ex-lyrics",
  "name": "Lyrics",
  "version": "27.1.300",
  "apiVersion": 2,
  "entry": "risems_ex_lyrics.dll",
  "glyph": "F12E"
}
```

| Field        | Meaning |
|--------------|---------|
| `id`         | Unique identifier. Use lowercase with hyphens. Keep it stable between versions. |
| `name`       | Display name shown in the app. |
| `version`    | The year, month and build number, such as `27.1.300`. Increase it for every release. [Versions](BUILD.md#versions) explains the numbers. |
| `apiVersion` | Version of the extensibility API the extension targets. `3` adds the `core.call`, `core.ask`, `core.visualiser.draw` and `core.visualiser.change` services; extensions for `2` still load. |
| `entry`      | The DLL that contains the extension's entry point. |
| `glyph`      | Segoe MDL2 glyph code (hex) used for the extension's icon. The lyrics extension uses `F12E`. |

When packaging, the build adds a `files` map to the manifest that lists the SHA-256 hash of every shipped file. Do not edit that map by hand.

## 3. The project file

Reference the extensibility library and import the packaging targets. The extension project sets three properties before the import:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <Import Project="..\..\Directory.Build.props" />
  <PropertyGroup>
	<RootNamespace>Rise.Lyrics</RootNamespace>
	<AssemblyName>risems_ex_lyrics</AssemblyName>
  </PropertyGroup>

  <ItemGroup>
	<ProjectReference Include="..\..\extensibility\Rise.Player.Extensions\Rise.Player.Extensions.csproj" />
  </ItemGroup>

  <ItemGroup>
	<PackageReference Include="Microsoft.WindowsAppSDK" />
	<PackageReference Include="CommunityToolkit.WinUI.Controls.Segmented" />
  </ItemGroup>

  <PropertyGroup>
	<RmpxPackageName>risems-ex-lyrics</RmpxPackageName>
	<RmpxAssemblies>risems_ex_lyrics</RmpxAssemblies>
	<RmpxExtras>CommunityToolkit.WinUI.Controls.Segmented.dll</RmpxExtras>
  </PropertyGroup>
  <Import Project="..\tools\Rmpx.targets" />
</Project>
```

| Property            | Meaning |
|---------------------|---------|
| `RmpxPackageName`   | Output file name without extension. The package is written to `dist\<name>.rmpx`. |
| `RmpxAssemblies`    | Your extension's assembly name (without `.dll`). It is shipped for each architecture. |
| `RmpxExtras`        | Optional. Third-party DLLs that go at the package root. Only needed when they are not already in `Rise.Player.Extensions`. Separate multiple files with `;`. |

Localized strings can be embedded as `EmbeddedResource` items. The lyrics project embeds `Strings\en-US\Resources.resw` and links `extensions\shared\EmbeddedResw.cs` to read them.

## 4. Building

Build the **Release, x64** configuration. The packaging targets only run for that combination. They build x86 and ARM64 themselves, so you don't need to build those platforms by hand.

From the command line:

```powershell
cd extensions\lyrics
dotnet build risems_ex_lyrics.csproj -c Release -p:Platform=x64
```

Or in Visual Studio, select **Release** and **x64**, then build the project.

The build:

1. Builds the extension for x86, x64, and ARM64.
2. Copies each architecture's DLLs into `obj\rmpx-staging\arch\win-<arch>\`.
3. Copies `RmpxExtras`, the icon, and `manifest.json` to the staging root.
4. Runs `extensions\tools\Sign-Rmpx.ps1`. This adds the `files` hashes to the manifest and signs it.
5. Zips the staging folder into `dist\<RmpxPackageName>.rmpx`.

## 5. Signing

Packages must be signed. `Sign-Rmpx.ps1` reads the private key from:

```
%USERPROFILE%\.risems\signing\risems-release.key.b64
```

This key is never stored in the repository. Do not commit it, paste it into code, or add it to any file in the repo. If you are building locally without the release key, ask a maintainer for the signing setup. Do not use another key to make a package that claims to be from the official release.

## 6. Verifying the package

A correct `.rmpx` is a ZIP file that contains:

- `manifest.json` with a `files` section
- `signature.sig`
- `icon.png` (if present)
- `arch\win-x86\`, `arch\win-x64\`, and `arch\win-arm64\` folders, each with your DLL and `Rise.Player.Extensions.dll`
- Any `RmpxExtras` files at the root

You can check it by renaming a copy to `.zip` and listing its contents.

## 7. Versioning and releases

- Increase `version` in `manifest.json` for every build you distribute.
- Rebuild in Release x64 so the package is signed and the hashes are current.
- Commit the source changes and the updated `dist\*.rmpx` only when that release is intended to ship.

## 8. Troubleshooting

| Problem | Likely cause |
|---------|--------------|
| No `.rmpx` is produced | The build was not Release x64. |
| Signing fails | The key file is missing or in the wrong location. |
| Extension fails to load on one architecture | The matching `arch\win-*` folder is missing the DLL. Check the `RmpxAssemblies` value matches the assembly name. |
| Extension does not appear in the app | Check that `id` and `apiVersion` match what the app expects, and that the `.rmpx` is in the location the app loads from. |
