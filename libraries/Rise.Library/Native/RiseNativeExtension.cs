using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using static Rise.Library.Native.RiseInterop;

namespace Rise.Library.Native;

/// <summary>What a native extension asks of the player.</summary>
public enum RiseExtensionAsked
{
    /// <summary>An event for the player, with a name and perhaps JSON.</summary>
    Raise,
    /// <summary>To be told of an event.</summary>
    Subscribe,
    /// <summary>It handles a request.</summary>
    Handle,
    /// <summary>A service of the player's, to be answered with <see cref="RiseNativeExtension.Reply"/> and the same token.</summary>
    Request,
    AddMenuItem,
    /// <summary>The answer to <see cref="RiseNativeExtension.Invoke"/> with the same token.</summary>
    Complete,
}

/// <summary>
/// An extension that is a native library (<c>rise-player-core/rise-system/src/extension.rs</c>). It stays loaded for as long as the
/// app runs. May be used from any thread.
/// </summary>
public sealed unsafe class RiseNativeExtension
{
    /// <summary>Can be called on any thread, also while the extension is being asked something.</summary>
    public delegate void Listener(RiseExtensionAsked asked, string name, string? json, ulong token);

    private readonly nint handle;
    private readonly Listener listener;

    /// <summary>Loads the library, of which nothing runs before <see cref="Start"/>. Throws when it is no extension for this player.</summary>
    public RiseNativeExtension(string path, string dataFolder, Listener listener)
    {
        this.listener = listener;
        // It is never released, as the extension can call at any time.
        var self = GCHandle.Alloc(this);
        try
        {
            Check(RiseNative.rise_native_extension_load(path, dataFolder, &OnAsked, GCHandle.ToIntPtr(self), out handle));
        }
        catch
        {
            self.Free();
            throw;
        }
    }

    /// <summary>Creates the extension, which then says what it handles. Throws when it does not want to start.</summary>
    public void Start() => Check(RiseNative.rise_native_extension_start(handle));

    public void Invoke(string name, string? json, ulong token) => Check(RiseNative.rise_native_extension_invoke(handle, name, json, token));

    public void Deliver(string name, string? json) => Check(RiseNative.rise_native_extension_deliver(handle, name, json));

    public void Reply(ulong token, string? json) => Check(RiseNative.rise_native_extension_reply(handle, token, json));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnAsked(nint context, int asked, byte* name, byte* json, ulong token)
    {
        try
        {
            if (GCHandle.FromIntPtr(context).Target is RiseNativeExtension own)
                own.listener((RiseExtensionAsked)asked, Utf8StringMarshaller.ConvertToManaged(name) ?? "", Utf8StringMarshaller.ConvertToManaged(json), token);
        }
        catch (Exception ex)
        {
            // Nothing may be thrown into native code.
            Debug.WriteLine($"A native extension's call failed: {ex}");
        }
    }
}
