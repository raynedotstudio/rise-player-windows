using System.Runtime.InteropServices;

namespace Rise.Library.Native;

/// <summary>What the transport shows of a streaming service's own player. The length is 0 while it is not known.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly struct RiseWebState
{
    private readonly byte playing;
    private readonly byte hasMedia;
    private readonly byte isStation;
    public readonly long PositionMs;
    public readonly long DurationMs;

    public bool IsPlaying => playing != 0;
    public bool HasMedia => hasMedia != 0;
    public bool IsStation => isStation != 0;
}
