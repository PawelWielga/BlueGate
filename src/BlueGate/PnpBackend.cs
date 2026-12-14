using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading.Tasks;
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

    // Explicit one-shot switching, not a background policy. Restrict changes to supported MEDIA containers.
    internal static void UseOnly(Guid selected)
    {
        var before = Enumerate().GroupBy(p => p.ContainerId).ToArray();
        var target = before.SingleOrDefault(g => g.Key == selected)
            ?? throw new InvalidOperationException("Selected device is no longer detected.");
        if (!HasRecovery(selected) && !target.Any(p => p.ProblemCode == 0))
            throw new InvalidOperationException("Selected device has no enabled profiles or BlueGate recovery record.");

        var others = before.Where(g => g.Key != selected).ToArray();
        // Existing recovery records must be complete before switching; never overwrite them.
        foreach (var group in others)
        {
            if (HasRecovery(group.Key) && group.Any(p => p.ProblemCode == 0))
                throw new InvalidOperationException("An existing block is incomplete. Restore it and retry: " + group.First().Name);
        }
        var newlyBlocked = new List<Guid>();
        try
        {
            foreach (var group in others)
            {
                if (!group.Any(p => p.ProblemCode == 0)) continue;
                Block(group.Key);
                newlyBlocked.Add(group.Key);
            }
            // Restore the selected device only after other available profiles have been blocked.
            if (HasRecovery(selected)) Restore(selected);
            var after = Enumerate();
            if (!after.Any(p => p.ContainerId == selected && p.ProblemCode == 0))
                throw new InvalidOperationException("No enabled profile found for the selected device.");
            if (after.Any(p => p.ContainerId != selected && p.ProblemCode == 0))
                throw new InvalidOperationException("Another Bluetooth audio profile is still enabled. Refresh and retry.");
        }
        catch (Exception ex)
        {
            var errors = new List<Exception> { ex };
            foreach (var id in newlyBlocked.AsEnumerable().Reverse())
            {
                try { Restore(id); }
                catch (Exception rollback) { errors.Add(rollback); }
            }
            throw new AggregateException("Switch incomplete. Newly created blocks were rolled back where possible; check device states and retained recovery records.", errors);
        }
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
        var expected = enable ? 0u : DisabledCode;
        Exception? nativeError = null;
        try
        {
            ChangeWithSetupApi(node, enable);
            if (WaitForState(container, id, expected)) return;
            nativeError = new InvalidOperationException("SetupAPI state not confirmed.");
        }
        catch (Exception ex) { nativeError = ex; }

        // Revalidate immediately before using the same PnP cmdlet as the successful POC.
        var current = Enumerate().FirstOrDefault(p => p.ContainerId == container && string.Equals(p.InstanceId, id, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Profile disappeared during state change.", nativeError);
        if (current.ProblemCode == expected) return;
        try
        {
            ChangeWithPowerShell(current, enable);
            if (WaitForState(container, id, expected)) return;
            throw new InvalidOperationException("PnP state not confirmed after fallback.");
        }
        catch (Exception fallbackError)
        {
            throw new InvalidOperationException($"{node.Name}: SetupAPI: {nativeError?.Message}; PowerShell: {fallbackError.Message}", fallbackError);
        }
    }

    private static bool WaitForState(Guid container, string id, uint expected)
    {
        for (int attempt = 0; attempt < 20; attempt++)
        {
            var current = Enumerate().FirstOrDefault(p => p.ContainerId == container && string.Equals(p.InstanceId, id, StringComparison.OrdinalIgnoreCase));
            if (current?.ProblemCode == expected) return true;
            Thread.Sleep(150);
        }
        return false;
    }

    private static void ChangeWithSetupApi(Profile profile, bool enable)
    {
        const uint propertyChange = 0x12; // DIF_PROPERTYCHANGE
        var media = MediaClass;
        var list = SetupDiGetClassDevsW(ref media, null, IntPtr.Zero, 0);
        if (list == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var data = new DeviceData { Size = (uint)Marshal.SizeOf<DeviceData>() };
            if (!SetupDiOpenDeviceInfoW(list, profile.InstanceId, IntPtr.Zero, 0, ref data))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            var bytes = GetProperty(list, ref data, ContainerKey, out uint type);
            if (data.ClassGuid != MediaClass || !IsSupported(profile.InstanceId) || type != 13 ||
                bytes?.Length != 16 || new Guid(bytes) != profile.ContainerId)
                throw new InvalidOperationException("Device no longer matches selected Bluetooth audio profile.");
            var parameters = new PropertyChangeParams
            {
                HeaderSize = 8, InstallFunction = propertyChange,
                StateChange = enable ? 1u : 2u, Scope = 1, HwProfile = 0
            };
            if (!SetupDiSetClassInstallParamsW(list, ref data, ref parameters, (uint)Marshal.SizeOf<PropertyChangeParams>()))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!SetupDiCallClassInstaller(propertyChange, list, ref data))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally { SetupDiDestroyDeviceInfoList(list); }
    }

    private static void ChangeWithPowerShell(Profile profile, bool enable)
    {
        // Use the built-in Windows PowerShell, not a PATH-resolved executable.
        var exe = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        var cmdlet = enable ? "Enable-PnpDevice" : "Disable-PnpDevice";
        var id = profile.InstanceId.Replace("'", "''");
        var command = "$ErrorActionPreference='Stop'; try { Import-Module PnpDevice -ErrorAction Stop; " +
            $"{cmdlet} -InstanceId '{id}' -Confirm:$false -ErrorAction Stop | Out-Null; exit 0" +
            " } catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }";
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add("-NoLogo");
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(command)));
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start Windows PowerShell.");
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Exit {process.ExitCode}: {error.GetAwaiter().GetResult()} {output.GetAwaiter().GetResult()}");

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
    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyChangeParams
    {
        public uint HeaderSize, InstallFunction, StateChange, Scope, HwProfile;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiOpenDeviceInfoW(IntPtr list, string id, IntPtr parent, uint flags, ref DeviceData data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiSetClassInstallParamsW(IntPtr list, ref DeviceData data, ref PropertyChangeParams parameters, uint size);
    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiCallClassInstaller(uint function, IntPtr list, ref DeviceData data);
}
