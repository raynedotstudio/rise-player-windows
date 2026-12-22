using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Rise.DeviceSupport;

internal sealed record WpdDeviceMetadata(
    string FriendlyName,
    string Manufacturer,
    string Model,
    string FirmwareVersion,
    string SerialNumber);

/// <summary>
/// Reads WPD device-object properties (friendly name, model, firmware version, serial number) via built-in PortableDeviceApi COM.
/// </summary>
internal static class WpdPropertyReader
{
    private static readonly Guid WpdDeviceGuid = new("26D4979A-E643-4626-9E2B-736DC0C92FDC");
    private static readonly Guid WpdClientGuid = new("204D9F0C-2292-4080-9F42-4066E7E0F84C");

    private static readonly PROPERTYKEY WpdDeviceFirmwareVersion = new(WpdDeviceGuid, 4);
    private static readonly PROPERTYKEY WpdDeviceManufacturer = new(WpdDeviceGuid, 7);
    private static readonly PROPERTYKEY WpdDeviceModel = new(WpdDeviceGuid, 8);
    private static readonly PROPERTYKEY WpdDeviceSerialNumber = new(WpdDeviceGuid, 9);
    private static readonly PROPERTYKEY WpdDeviceFriendlyName = new(WpdDeviceGuid, 12);

    private static readonly PROPERTYKEY WpdClientName = new(WpdClientGuid, 2);
    private static readonly PROPERTYKEY WpdClientMajorVersion = new(WpdClientGuid, 3);
    private static readonly PROPERTYKEY WpdClientMinorVersion = new(WpdClientGuid, 4);
    private static readonly PROPERTYKEY WpdClientRevision = new(WpdClientGuid, 5);

    private static readonly Guid ClsidPortableDeviceFTM = new("F7C0039A-4762-488A-B4B3-760EF9A1BA9B");
    private static readonly Guid ClsidPortableDeviceValues = new("0C15D503-D017-47CE-9016-7B3F978721CC");
    private static readonly Guid ClsidPortableDeviceKeyCollection = new("DE2D022D-2480-43BE-97F0-D1FA2CF98F4F");

    public static WpdDeviceMetadata? TryRead(string deviceId)
    {
        IPortableDevice? device = null;
        IPortableDeviceValues? clientInfo = null;
        IPortableDeviceContent? content = null;
        IPortableDeviceProperties? properties = null;
        IPortableDeviceKeyCollection? keys = null;
        IPortableDeviceValues? values = null;

        try
        {
            device = (IPortableDevice)Activator.CreateInstance(Type.GetTypeFromCLSID(ClsidPortableDeviceFTM)!)!;
            clientInfo = (IPortableDeviceValues)Activator.CreateInstance(Type.GetTypeFromCLSID(ClsidPortableDeviceValues)!)!;
            var appName = WpdClientName;
            clientInfo.SetStringValue(ref appName, "Rise Media Player");
            var major = WpdClientMajorVersion;
            clientInfo.SetUnsignedIntegerValue(ref major, 1);
            var minor = WpdClientMinorVersion;
            clientInfo.SetUnsignedIntegerValue(ref minor, 0);
            var rev = WpdClientRevision;
            clientInfo.SetUnsignedIntegerValue(ref rev, 0);

            device.Open(deviceId, clientInfo);
            device.Content(out content);
            content.Properties(out properties);

            keys = (IPortableDeviceKeyCollection)Activator.CreateInstance(Type.GetTypeFromCLSID(ClsidPortableDeviceKeyCollection)!)!;
            AddKey(keys, WpdDeviceFirmwareVersion);
            AddKey(keys, WpdDeviceManufacturer);
            AddKey(keys, WpdDeviceModel);
            AddKey(keys, WpdDeviceSerialNumber);
            AddKey(keys, WpdDeviceFriendlyName);

            properties.GetValues("DEVICE", keys, out values);

            return new WpdDeviceMetadata(
                FriendlyName: ReadString(values, WpdDeviceFriendlyName),
                Manufacturer: ReadString(values, WpdDeviceManufacturer),
                Model: ReadString(values, WpdDeviceModel),
                FirmwareVersion: ReadString(values, WpdDeviceFirmwareVersion),
                SerialNumber: ReadString(values, WpdDeviceSerialNumber));
        }
        catch (Exception ex)
        {
            // Kept broad: drivers fail with any HRESULT. The caller has other sources for these properties.
            Debug.WriteLine($"Portable device properties could not be read: {ex.Message}");
            return null;
        }
        finally
        {
            ReleaseCom(values);
            ReleaseCom(keys);
            ReleaseCom(properties);
            ReleaseCom(content);
            ReleaseCom(clientInfo);
            if (device is not null)
            {
                try { device.Close(); }
                catch (Exception ex)
                {
                    // Kept broad: drivers fail with any HRESULT once unplugged, and the object must still be released.
                    Debug.WriteLine($"Portable device could not be closed: {ex.Message}");
                }
                ReleaseCom(device);
            }
        }
    }

    private static void AddKey(IPortableDeviceKeyCollection keys, PROPERTYKEY key) => keys.Add(ref key);

    private static string ReadString(IPortableDeviceValues values, PROPERTYKEY key)
    {
        try
        {
            values.GetStringValue(ref key, out var s);
            return s?.Trim() ?? string.Empty;
        }
        catch (Exception)
        {
            // The driver does not supply this property.
            return string.Empty;
        }
    }

    private static void ReleaseCom(object? obj)
    {
        if (obj is not null && Marshal.IsComObject(obj))
            Marshal.ReleaseComObject(obj);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;

        public PROPERTYKEY(Guid fmtid, uint pid)
        {
            this.fmtid = fmtid;
            this.pid = pid;
        }
    }

    [ComImport, Guid("625E2DF8-6392-4CF0-9AD1-3CFA5F17775C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPortableDevice
    {
        void Open([MarshalAs(UnmanagedType.LPWStr)] string pszPnPDeviceID, IPortableDeviceValues pClientInfo);
        void SendCommand(uint dwFlags, IPortableDeviceValues pParameters, out IPortableDeviceValues ppResults);
        void Content(out IPortableDeviceContent ppContent);
        void Capabilities(out IntPtr ppCapabilities);
        void Cancel();
        void Close();
        void Advise(uint dwFlags, IntPtr pCallback, IPortableDeviceValues pParameters, [MarshalAs(UnmanagedType.LPWStr)] out string ppszCookie);
        void Unadvise([MarshalAs(UnmanagedType.LPWStr)] string pszCookie);
        void GetPnPDeviceID([MarshalAs(UnmanagedType.LPWStr)] out string ppszPnPDeviceID);
    }

    [ComImport, Guid("6A96ED84-7C73-4480-9938-BF5AF477D426"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPortableDeviceContent
    {
        void EnumObjects(uint dwFlags, [MarshalAs(UnmanagedType.LPWStr)] string pszParentObjectID, IPortableDeviceValues? pFilter, out IntPtr ppEnum);
        void Properties(out IPortableDeviceProperties ppProperties);
    }

    [ComImport, Guid("7F6D695C-03DF-4439-A809-59266BEEE3A6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPortableDeviceProperties
    {
        void GetSupportedProperties([MarshalAs(UnmanagedType.LPWStr)] string pszObjectID, out IPortableDeviceKeyCollection ppKeys);
        void GetPropertyAttributes([MarshalAs(UnmanagedType.LPWStr)] string pszObjectID, ref PROPERTYKEY Key, out IPortableDeviceValues ppAttributes);
        void GetValues([MarshalAs(UnmanagedType.LPWStr)] string pszObjectID, IPortableDeviceKeyCollection pKeys, out IPortableDeviceValues ppValues);
    }

    [ComImport, Guid("DADA2357-E0AD-492E-98DB-DD61C53BA353"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPortableDeviceKeyCollection
    {
        void GetCount(out uint pcElems);
        void GetAt(uint dwIndex, out PROPERTYKEY pKey);
        void Add(ref PROPERTYKEY Key);
        void Clear();
        void RemoveAt(uint dwIndex);
    }

    [ComImport, Guid("6848F6F2-3155-4F86-B6F5-263EEEAB3143"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPortableDeviceValues
    {
        void GetCount(out uint pcelt);
        void GetAt(uint dwIndex, out PROPERTYKEY pKey, IntPtr pValue);
        void SetValue(ref PROPERTYKEY key, IntPtr pValue);
        void GetValue(ref PROPERTYKEY key, IntPtr pValue);
        void SetStringValue(ref PROPERTYKEY key, [MarshalAs(UnmanagedType.LPWStr)] string Value);
        void GetStringValue(ref PROPERTYKEY key, [MarshalAs(UnmanagedType.LPWStr)] out string pValue);
        void SetUnsignedIntegerValue(ref PROPERTYKEY key, uint Value);
    }
}
