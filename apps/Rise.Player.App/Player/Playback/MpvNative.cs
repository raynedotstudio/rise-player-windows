using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Rise.App.Player;

/// <summary>The libmpv that comes with the app. Only the shared player calls it.</summary>
internal static class MpvNative
{
    internal static string RuntimePath { get; } = Path.Combine(AppContext.BaseDirectory, "Native", RuntimeInformation.ProcessArchitecture switch
    {
        Architecture.X86 => "x86",
        Architecture.X64 => "x64",
        Architecture.Arm64 => "ARM64",
        _ => throw new PlatformNotSupportedException($"No libmpv runtime is provisioned for {RuntimeInformation.ProcessArchitecture}.")
    }, "libmpv-2.dll");
}
