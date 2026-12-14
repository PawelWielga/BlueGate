using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace BlueGate;

// Core Audio / DeviceTopology and the documented Bluetooth KS property set.
// A successful request means the driver attempted a connection, not that it succeeded.
internal static class AudioControl
{
    private static readonly Guid EnumeratorClass = new("bcde0395-e52f-467c-8e3d-c4579291692e");
    private static readonly Guid BluetoothProperties = new("7fa06c40-b8f6-4c7e-8556-e8c33a12e54d");
    internal static HashSet<Guid> ActiveContainers()
    {
        var result = new HashSet<Guid>();
        Visit((_, endpoint, container) =>
        {
            if (endpoint.GetState(out uint state) >= 0 && state == 1) result.Add(container);
        });
        return result;
    }

    internal static int Request(Guid target, bool connect)
    {
        int accepted = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Visit((enumerator, endpoint, container) =>
        {
            if (container != target) return;
            object? topologyObject = null;
            try
            {
                var iid = typeof(ITopology).GUID;
                if (endpoint.Activate(ref iid, 23, IntPtr.Zero, out topologyObject) < 0 ||
                    topologyObject is not ITopology topology || topology.GetConnectorCount(out uint count) < 0) return;
                for (uint i = 0; i < count; i++)
                {
                    IConnector? connector = null;
                    IDevice? adapter = null;
                    object? control = null;
                    try
                    {
                        if (topology.GetConnector(i, out connector) < 0 ||
                            connector.GetDeviceIdConnectedTo(out var adapterId) < 0 ||
                            !seen.Add(adapterId) || enumerator.GetDevice(adapterId, out adapter) < 0) continue;
                        iid = typeof(IKsControl).GUID;
                        if (adapter.Activate(ref iid, 23, IntPtr.Zero, out control) < 0 || control is not IKsControl ks) continue;
                        var property = new KsProperty { Set = BluetoothProperties, Id = connect ? 0u : 1u, Flags = 1 };
                        if (ks.KsProperty(ref property, (uint)Marshal.SizeOf<KsProperty>(), IntPtr.Zero, 0, out _) >= 0) accepted++;
                    }
                    catch (COMException) { }
                    finally { Release(control); Release(adapter); Release(connector); }
                }
            }
            finally { Release(topologyObject); }
        });
        return accepted;
    }

    private static void Visit(Action<IEnumerator, IDevice, Guid> visitor)
    {
        object? obj = null;
        ICollection? collection = null;
        try
        {
            obj = Activator.CreateInstance(Type.GetTypeFromCLSID(EnumeratorClass, true)!);
            var enumerator = (IEnumerator)obj!;
            // All render and capture endpoints, including unplugged endpoints.
            if (enumerator.EnumAudioEndpoints(2, 15, out collection) < 0 || collection.GetCount(out uint count) < 0) return;
            for (uint i = 0; i < count; i++)
            {
                IDevice? endpoint = null;
                try
                {
                    if (collection.Item(i, out endpoint) < 0) continue;
                    Guid id = Container(endpoint);
                    if (id != Guid.Empty) visitor(enumerator, endpoint, id);
                }
                catch (COMException) { }
                finally { Release(endpoint); }
            }
        }
        catch (COMException) { }
        finally { Release(collection); Release(obj); }
    }

    private static Guid Container(IDevice endpoint)
    {
        IPropertyStore? store = null;
        try
        {
            if (endpoint.OpenPropertyStore(0, out store) < 0) return Guid.Empty;
            var key = new PropertyKey { Format = new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), Id = 2 };
            if (store.GetValue(ref key, out var value) < 0) return Guid.Empty;
            try
            {
                if (value.Type == 72 && value.Pointer != IntPtr.Zero) return Marshal.PtrToStructure<Guid>(value.Pointer);
                if (value.Type == 31 && Guid.TryParse(Marshal.PtrToStringUni(value.Pointer), out var id)) return id;
                return Guid.Empty;
            }
            finally { PropVariantClear(ref value); }
        }
        finally { Release(store); }
    }

    private static void Release(object? obj)
    {
        if (obj is not null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj);
    }

    [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { public Guid Format; public uint Id; }
    // This application is published for x64. PROPVARIANT occupies 24 bytes on x64.
    [StructLayout(LayoutKind.Explicit, Size = 24)] private struct Variant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public IntPtr Pointer;
    }
    [StructLayout(LayoutKind.Sequential)] private struct KsProperty { public Guid Set; public uint Id; public uint Flags; }
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref Variant value);

    [ComImport, Guid("a95664d2-9614-4f35-a746-de8db63617e6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out ICollection collection);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IDevice device);
    }
    [ComImport, Guid("0bd7a1be-7a1a-44db-8397-cc5392387b5e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IDevice device);
    }
    [ComImport, Guid("d666063f-1587-4e43-81f1-b948e807363f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint clsctx, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object value);
        [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out uint state);
    }
    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out Variant value);
    }
    [ComImport, Guid("2a07407e-6497-4a18-9787-32f79bd0d98f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITopology
    {
        [PreserveSig] int GetConnectorCount(out uint count);
        [PreserveSig] int GetConnector(uint index, out IConnector connector);
    }
    [ComImport, Guid("9c2c4058-23f5-41de-877a-df3af236a09e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IConnector
    {
        [PreserveSig] int GetType(out int type);
        [PreserveSig] int GetDataFlow(out int flow);
        [PreserveSig] int ConnectTo(IConnector other);
        [PreserveSig] int Disconnect();
        [PreserveSig] int IsConnected([MarshalAs(UnmanagedType.Bool)] out bool connected);
        [PreserveSig] int GetConnectedTo(out IConnector other);
        [PreserveSig] int GetConnectorIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetDeviceIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }
    [ComImport, Guid("28f54685-06fd-11d2-b27a-00a0c9223196"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IKsControl
    {
        [PreserveSig] int KsProperty(ref KsProperty property, uint propertySize, IntPtr value, uint valueSize, out uint returned);
    }
}
