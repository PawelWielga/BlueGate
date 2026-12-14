using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace BlueGate;

internal record Profile(Guid ContainerId, string InstanceId, string Name, uint ProblemCode, uint DevInst);
internal record Recovery(Guid ContainerId, string[] InstanceIds);
internal record AudioDevice(Guid Id, string Name, int Profiles, int Disabled, bool HasRecovery, bool AudioActive);

internal static class PnpBackend
{
    private static readonly Guid MediaClass = new("4d36e96c-e325-11ce-bfc1-08002be10318");
    private static readonly Key ContainerKey = new(new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), 2);
    private static readonly Key FriendlyKey = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
    private static readonly Key DescriptionKey = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 2);
    internal static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BlueGate");
    private static readonly string RecoveryDir = Path.Combine(Root, "Recovery");
    private const uint DisabledCode = 22;
    private static string RecoveryPath(Guid id) => Path.Combine(RecoveryDir, id.ToString() + ".json");

    internal static bool IsSupported(string id) =>
        id.StartsWith(@"BTHENUM\", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith(@"BTHHFENUM\", StringComparison.OrdinalIgnoreCase);

    internal static List<Profile> Enumerate()
    {
        var media = MediaClass;
        var list = SetupDiGetClassDevsW(ref media, null, IntPtr.Zero, 0);
        if (list == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var result = new List<Profile>();
            for (uint i = 0; ; i++)
            {
                var data = new DeviceData { Size = (uint)Marshal.SizeOf<DeviceData>() };
                if (!SetupDiEnumDeviceInfo(list, i, ref data))
                {
                    if (Marshal.GetLastWin32Error() == 259) break;
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                var buffer = new StringBuilder(1024);
                if (!SetupDiGetDeviceInstanceIdW(list, ref data, buffer, (uint)buffer.Capacity, out _)) continue;
                var id = buffer.ToString();
                if (!IsSupported(id) || data.ClassGuid != MediaClass) continue;
                var bytes = GetProperty(list, ref data, ContainerKey, out var type);
                if (type != 13 || bytes?.Length != 16) continue;
                var container = new Guid(bytes);
                if (container == Guid.Empty) continue;
                if (CM_Get_DevNode_Status(out _, out var problem, data.DevInst, 0) != 0) problem = uint.MaxValue;
                string name = ReadName(list, ref data, FriendlyKey) ?? ReadName(list, ref data, DescriptionKey) ?? id;
                result.Add(new Profile(container, id, name, problem, data.DevInst));
            }
            return result;
        }
        finally { SetupDiDestroyDeviceInfoList(list); }
    }

    private static string? ReadName(IntPtr list, ref DeviceData data, Key key)
    {
        var value = GetProperty(list, ref data, key, out var type);
        return type == 18 && value is not null ? Encoding.Unicode.GetString(value).TrimEnd('\0') : null;
    }

    private static byte[]? GetProperty(IntPtr list, ref DeviceData data, Key key, out uint type)
    {
        var buffer = new byte[4096];
        if (!SetupDiGetDevicePropertyW(list, ref data, ref key, out type, buffer, (uint)buffer.Length, out var size, 0)) return null;
        return buffer.AsSpan(0, checked((int)size)).ToArray();
    }

    internal static bool HasRecovery(Guid id) => File.Exists(RecoveryPath(id));
    internal static List<AudioDevice> Devices()
    {
        var profiles = Enumerate();
        var active = AudioControl.ActiveContainers();
        var recoveryIds = Directory.Exists(RecoveryDir)
            ? Directory.EnumerateFiles(RecoveryDir, "*.json").Select(Path.GetFileNameWithoutExtension)
                .Select(s => Guid.TryParse(s, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty)
            : Enumerable.Empty<Guid>();
        return profiles.Select(p => p.ContainerId).Concat(recoveryIds).Distinct().Select(id =>
        {
            var nodes = profiles.Where(p => p.ContainerId == id).ToArray();
            var name = nodes.OrderBy(p => p.Name.Length).FirstOrDefault()?.Name ?? id.ToString();
            return new AudioDevice(id, name, nodes.Length, nodes.Count(p => p.ProblemCode == DisabledCode), HasRecovery(id), active.Contains(id));
        }).OrderBy(d => d.Name).ToList();
    }

    internal static void Block(Guid id)
    {
        if (HasRecovery(id)) throw new InvalidOperationException("Recovery already exists. Restore first.");
        var targets = Enumerate().Where(p => p.ContainerId == id && p.ProblemCode == 0).ToArray();
        if (targets.Length == 0) throw new InvalidOperationException("No enabled supported profiles found. Connect the device first.");
        Directory.CreateDirectory(RecoveryDir);
        var path = RecoveryPath(id);
        var tmp = path + ".tmp";
        // Write the complete recovery record before touching any devices. Compatible with the PowerShell POC.
        File.WriteAllText(tmp, JsonSerializer.Serialize(new Recovery(id, targets.Select(p => p.InstanceId).ToArray())));
        File.Move(tmp, path, false);
        try
        {
            foreach (var target in targets) Change(id, target.InstanceId, false);
        }
        catch (Exception ex)
        {
            try { Restore(id); }
            catch (Exception rollback) { throw new AggregateException("Block failed; recovery retained.", ex, rollback); }
            throw;
        }
    }

    internal static void Restore(Guid id)
    {
        var path = RecoveryPath(id);
        if (!File.Exists(path)) return;
        var record = JsonSerializer.Deserialize<Recovery>(File.ReadAllText(path)) ?? throw new InvalidDataException("Invalid recovery file.");
        if (record.ContainerId != id || record.InstanceIds is null || record.InstanceIds.Length == 0)
            throw new InvalidDataException("Invalid recovery container.");
        var errors = new List<Exception>();
        foreach (var instanceId in record.InstanceIds)
        {
            try { Change(id, instanceId, true); }
            catch (Exception e) { errors.Add(e); }
        }
        if (errors.Count != 0) throw new AggregateException("Some profiles could not be restored. Recovery retained.", errors);
        File.Delete(path);
    }

    private static void Change(Guid container, string id, bool enable)
    {
        // Re-enumerate before each write; never act on stale handles or another device class.
        var node = Enumerate().FirstOrDefault(p => p.ContainerId == container && string.Equals(p.InstanceId, id, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Profile is missing or no longer matches: " + id);
        if (enable && node.ProblemCode == 0 || !enable && node.ProblemCode == DisabledCode) return;
        if (enable && node.ProblemCode != DisabledCode || !enable && node.ProblemCode != 0)
            throw new InvalidOperationException($"Unexpected problem code {node.ProblemCode}: {node.Name}");
        var result = enable ? CM_Enable_DevNode(node.DevInst, 0) : CM_Disable_DevNode(node.DevInst, 2);
        if (result != 0) throw new InvalidOperationException($"PnP operation failed (CONFIGRET 0x{result:X}): {node.Name}");
        for (int attempt = 0; attempt < 20; attempt++)
        {
            var current = Enumerate().FirstOrDefault(p => p.ContainerId == container && string.Equals(p.InstanceId, id, StringComparison.OrdinalIgnoreCase));
            if (current?.ProblemCode == (enable ? 0u : DisabledCode)) return;
            Thread.Sleep(150);
        }
        throw new InvalidOperationException("PnP state not confirmed: " + node.Name);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Key
    {
        public Guid Format;
        public uint Id;
        public Key(Guid format, uint id) { Format = format; Id = id; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceData
    {
        public uint Size;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string? enumerator, IntPtr parent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr list, uint index, ref DeviceData data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr list, ref DeviceData data, StringBuilder id, uint capacity, out uint required);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDevicePropertyW(IntPtr list, ref DeviceData data, ref Key key, out uint type, [Out] byte[] value, uint size, out uint required, uint flags);
    [DllImport("setupapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr list);
    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Disable_DevNode(uint devInst, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Enable_DevNode(uint devInst, uint flags);
}
