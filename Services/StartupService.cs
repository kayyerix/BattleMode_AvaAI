using System;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace BattleMode.Services;

public enum StartupMode { None, TaskScheduler, RunKey }

/// <summary>
/// Automatic startup. Preferred: a Task Scheduler task with a LOGON trigger (no delay), which fires
/// once per sign-in - not on wake from sleep and not on screen lock/unlock.
/// Fallback (if Windows refuses to create the task without admin rights): HKCU\...\Run.
/// </summary>
public static class StartupService
{
    public const string TaskName = "BattleModeApp Startup";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "BattleModeApp";

    public static StartupMode GetMode()
    {
        if (RunSchtasks($"/Query /TN \"{TaskName}\"", out _) == 0) return StartupMode.TaskScheduler;
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
        return key?.GetValue(RunValueName) != null ? StartupMode.RunKey : StartupMode.None;
    }

    public static StartupMode Enable()
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot determine the application path.");
        if (string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Run BattleMode.exe (not 'dotnet BattleMode.dll') to configure startup.");

        var xmlPath = Path.Combine(Path.GetTempPath(), $"battlemode-task-{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(xmlPath, BuildTaskXml(exe), Encoding.Unicode);
            int code = RunSchtasks($"/Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F", out var output);
            if (code == 0)
            {
                RemoveRunKey();
                Logger.Info("Startup enabled via Task Scheduler (logon trigger).");
                return StartupMode.TaskScheduler;
            }
            Logger.Warn($"Task Scheduler registration failed (exit {code}): {output}. Falling back to the HKCU Run key.");
        }
        finally
        {
            try { File.Delete(xmlPath); }
            catch (IOException ex) { Logger.Warn("Could not delete temp task XML: " + ex.Message); }
        }

        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, true)
                        ?? throw new InvalidOperationException("Could not open the HKCU Run key.");
        key.SetValue(RunValueName, $"\"{exe}\" --startup");
        Logger.Info("Startup enabled via HKCU Run key (fallback).");
        return StartupMode.RunKey;
    }

    public static void Disable()
    {
        if (RunSchtasks($"/Query /TN \"{TaskName}\"", out _) == 0)
        {
            int code = RunSchtasks($"/Delete /TN \"{TaskName}\" /F", out var output);
            if (code != 0) throw new InvalidOperationException($"Could not delete the startup task: {output}");
        }
        RemoveRunKey();
        Logger.Info("Startup disabled.");
    }

    private static void RemoveRunKey()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
        if (key?.GetValue(RunValueName) != null) key.DeleteValue(RunValueName, false);
    }

    private static string BuildTaskXml(string exePath)
    {
        string user = SecurityElementEscape(WindowsIdentity.GetCurrent().Name);
        string exe = SecurityElementEscape(exePath);
        string dir = SecurityElementEscape(Path.GetDirectoryName(exePath) ?? "");
        return $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.4"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo>
    <Description>Starts the BATTLE MODE activation sequence when you sign in to Windows.</Description>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{user}</UserId>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <UserId>{user}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>LeastPrivilege</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>false</StartWhenAvailable>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>6</Priority>
  </Settings>
  <Actions Context=""Author"">
    <Exec>
      <Command>{exe}</Command>
      <Arguments>--startup</Arguments>
      <WorkingDirectory>{dir}</WorkingDirectory>
    </Exec>
  </Actions>
</Task>";
    }

    private static string SecurityElementEscape(string s) => System.Security.SecurityElement.Escape(s) ?? "";

    private static int RunSchtasks(string arguments, out string output)
    {
        var psi = new ProcessStartInfo("schtasks.exe", arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start schtasks.exe.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(20000))
        {
            try { process.Kill(); }
            catch (InvalidOperationException) { /* already exited */ }
            output = "schtasks.exe timed out";
            return -1;
        }
        output = (stdout.Result + stderr.Result).Trim();
        return process.ExitCode;
    }
}
