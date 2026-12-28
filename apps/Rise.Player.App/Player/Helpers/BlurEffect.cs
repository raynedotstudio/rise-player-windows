using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Windows.Foundation;
using Windows.Graphics.Effects;
using WinRT;

namespace Rise.App.Player.Helpers;

/// <summary>
/// Direct2D's Gaussian blur, for composition brushes. Windows takes any object that describes a Direct2D effect this
/// way, so the app does not need the whole of Win2D for one of them.
/// </summary>
internal sealed partial class BlurEffect(IGraphicsEffectSource source, float radius) : IGraphicsEffect, IGraphicsEffectSource, ICustomQueryInterface
{
    private static readonly Guid Interop = typeof(IGraphicsEffectD2D1Interop).GUID;

    private readonly BlurDescription description = new(source, radius);

    public string Name { get; set; } = "Blur";

    // The WinRT support only offers WinRT interfaces, and this one is plain COM.
    CustomQueryInterfaceResult ICustomQueryInterface.GetInterface(ref Guid id, out nint found)
    {
        found = 0;
        if (id != Interop) return CustomQueryInterfaceResult.NotHandled;
        unsafe { found = (nint)ComInterfaceMarshaller<IGraphicsEffectD2D1Interop>.ConvertToUnmanaged(description); }
        return CustomQueryInterfaceResult.Handled;
    }
}

[GeneratedComClass]
internal sealed partial class BlurDescription(IGraphicsEffectSource source, float radius) : IGraphicsEffectD2D1Interop
{
    private static readonly Guid GaussianBlur = new("1FEB6D69-2FE6-4AC9-8C58-1D7F93E7A6A5");
    private static readonly Guid PropertyValueId = new("4BD682DD-7554-40E9-9A9B-82654EDE7E62");
    private const uint OptimizeForBalance = 1;
    // Reads past the edge as if the picture ended there, so that nothing dark is mixed in.
    private const uint HardBorder = 1;

    int IGraphicsEffectD2D1Interop.GetEffectId(out Guid id)
    {
        id = GaussianBlur;
        return 0;
    }

    // No property is animated or set by name.
    int IGraphicsEffectD2D1Interop.GetNamedPropertyMapping(nint name, out uint index, out int mapping)
    {
        const int invalidArgument = unchecked((int)0x80070057);
        (index, mapping) = (0, 0);
        return invalidArgument;
    }

    int IGraphicsEffectD2D1Interop.GetPropertyCount(out uint count)
    {
        count = 3;
        return 0;
    }

    int IGraphicsEffectD2D1Interop.GetProperty(uint index, out nint value)
    {
        var property = index switch
        {
            0 => PropertyValue.CreateSingle(radius),
            1 => PropertyValue.CreateUInt32(OptimizeForBalance),
            _ => PropertyValue.CreateUInt32(HardBorder),
        };
        var inspectable = MarshalInspectable<object>.FromManaged(property);
        try
        {
            return Marshal.QueryInterface(inspectable, in PropertyValueId, out value);
        }
        finally
        {
            Marshal.Release(inspectable);
        }
    }

    int IGraphicsEffectD2D1Interop.GetSource(uint index, out nint effectSource)
    {
        effectSource = MarshalInterface<IGraphicsEffectSource>.FromManaged(source);
        return 0;
    }

    int IGraphicsEffectD2D1Interop.GetSourceCount(out uint count)
    {
        count = 1;
        return 0;
    }
}

[GeneratedComInterface]
[Guid("2FC57384-A068-44D7-A331-30982FCF7177")]
internal partial interface IGraphicsEffectD2D1Interop
{
    [PreserveSig] int GetEffectId(out Guid id);
    [PreserveSig] int GetNamedPropertyMapping(nint name, out uint index, out int mapping);
    [PreserveSig] int GetPropertyCount(out uint count);
    [PreserveSig] int GetProperty(uint index, out nint value);
    [PreserveSig] int GetSource(uint index, out nint effectSource);
    [PreserveSig] int GetSourceCount(out uint count);
}
