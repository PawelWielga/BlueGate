using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace BlueGate;

internal static class StartupTask
{
    private static string Sid => WindowsIdentity.GetCurrent().User?.Value ?? throw new InvalidOperationException("No user SID.");
    private static string Name => "BlueGate-" + Sid;
    private static dynamic Service()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
        service.Connect();
        return service;
    }
    internal static bool Exists()
    {
        dynamic service = Service();
        dynamic folder = service.GetFolder(@"\");
        try { var task = folder.GetTask(Name); return task != null; }
        catch (COMException ex) when (ex.HResult == unchecked((int)0x80070002) || ex.HResult == unchecked((int)0x8004130F)) { return false; }
    }
    internal static void Set(bool enabled)
    {
        dynamic service = Service();
        dynamic folder = service.GetFolder(@"\");
        if (!enabled) { folder.DeleteTask(Name, 0); return; }
        string exe = Path.GetFullPath(Environment.ProcessPath ?? throw new InvalidOperationException("Executable path unavailable."));
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!exe.StartsWith(programFiles, StringComparison.OrdinalIgnoreCase) || !string.Equals(Path.GetFileName(exe), "BlueGate.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("For security, copy BlueGate.exe into an administrator-protected folder under Program Files before enabling elevated startup.");
        // Refuse reparse points to avoid registering a writable redirected path.
        for (string? p = exe; p != null && p.StartsWith(programFiles, StringComparison.OrdinalIgnoreCase); p = Path.GetDirectoryName(p))
            if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("Reparse points are not supported for elevated startup.");
        dynamic task = service.NewTask(0);
        task.RegistrationInfo.Description = "BlueGate Bluetooth audio manager";
        task.Principal.UserId = Sid;
        task.Principal.LogonType = 3; // Interactive token.
        task.Principal.RunLevel = 1; // Highest available privileges.
        task.Settings.Enabled = true;
        task.Settings.DisallowStartIfOnBatteries = false;
        task.Settings.StopIfGoingOnBatteries = false;
        task.Settings.ExecutionTimeLimit = "PT0S";
        task.Settings.MultipleInstances = 2;
        dynamic trigger = task.Triggers.Create(9); // Logon.
        trigger.UserId = Sid;
        dynamic action = task.Actions.Create(0);
        action.Path = exe;
        action.Arguments = "--tray";
        action.WorkingDirectory = Path.GetDirectoryName(exe);
        folder.RegisterTaskDefinition(Name, task, 6, Sid, null, 3, null);
    }
}
