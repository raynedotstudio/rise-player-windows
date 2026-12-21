using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using static Rise.Library.Native.RiseInterop;

namespace Rise.Library.Native;

/// <summary>How an extension's entry is loaded.</summary>
public enum ExtensionRuntime
{
    /// <summary>A .NET assembly with a <c>[RiseExtension]</c> entry type. Windows only; may add views.</summary>
    Dotnet,
    /// <summary>A native library exporting <c>rise_extension_entry</c>. Loads on every platform; has no views.</summary>
    Native,
}

/// <summary>
/// A manifest that passed the shared rules. <see cref="EntryCandidates"/> are where the entry may be
/// in the package for this process, most specific first; <see cref="GlyphText"/> is the icon glyph
/// as text, or null.
/// </summary>
public sealed record CheckedExtensionManifest(
    string Id,
    string Name,
    string Version,
    long ApiVersion,
    string Entry,
    ExtensionRuntime Runtime,
    string? Provider,
    string? Glyph,
    IReadOnlyList<string> EntryCandidates,
    string? GlyphText);

internal sealed record ExtensionManifestDto(
    string Id, string Name, string Version, long ApiVersion, string Entry, string Runtime,
    string? Provider, string? Glyph, string[] EntryCandidates, string? GlyphText);

/// <summary>Extension manifest rules shared by every platform. Signature checks stay with the installer.</summary>
public static class RiseExtensions
{
    /// <summary>The runtime identifier packages use for this process's build, such as <c>win-arm64</c>.</summary>
    public static string ProcessRid => RuntimeInformation.ProcessArchitecture switch
    {
        Architecture.Arm64 => "win-arm64",
        Architecture.X86 => "win-x86",
        _ => "win-x64",
    };

    /// <summary>Parses and checks <c>manifest.json</c> for a host speaking extension API <paramref name="hostApi"/>.</summary>
    /// <exception cref="RiseCoreException">The manifest is malformed (Parse) or breaks a rule (InvalidArgument, with a message fit to show).</exception>
    public static CheckedExtensionManifest ParseManifest(ReadOnlySpan<byte> json, long hostApi) =>
        ParseManifest(Encoding.UTF8.GetString(json), hostApi);

    /// <inheritdoc cref="ParseManifest(ReadOnlySpan{byte}, long)"/>
    public static CheckedExtensionManifest ParseManifest(string json, long hostApi)
    {
        Check(RiseNative.rise_extension_manifest_parse(json, hostApi, ProcessRid, out var buffer));
        var dto = TakeJson(buffer, RiseJsonContext.Default.ExtensionManifestDto)
            ?? throw new RiseCoreException(RiseStatus.Parse, "The manifest is empty.");
        return new CheckedExtensionManifest(
            dto.Id, dto.Name, dto.Version, dto.ApiVersion, dto.Entry,
            dto.Runtime == "native" ? ExtensionRuntime.Native : ExtensionRuntime.Dotnet,
            dto.Provider, dto.Glyph, dto.EntryCandidates, dto.GlyphText);
    }

    /// <summary>An icon glyph written as a hex code point (<c>E8D6</c>, <c>0xE8D6</c> or <c>&amp;#xE8D6;</c>) as text, or null.</summary>
    public static string? Glyph(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        Check(RiseNative.rise_extension_glyph(hex, out var buffer));
        var text = TakeString(buffer);
        return text.Length == 0 ? null : text;
    }
}
