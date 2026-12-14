/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.ComponentModel;
using System.Diagnostics;

namespace FufuLauncher.Helpers;

public static class GameProcessHelper
{
    private const int ErrorAccessDenied = 5;

    public static async Task<bool> IsGameRunningAsync()
    {
        try
        {
            var exeNames = await GameExeManager.GetExeNamesAsync().ConfigureAwait(false);

            foreach (var exeName in exeNames)
            {
                var processName = Path.GetFileNameWithoutExtension(exeName);
                if (HasRunningProcess(processName))
                {
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("GameProcessHelper", $"[GameProcessHelper] Failed to check game process: {ex.Message}");
        }

        return false;
    }

    public static bool HasRunningProcess(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return false;
        }

        var processes = Process.GetProcessesByName(processName);
        var running = false;

        foreach (var process in processes)
        {
            using (process)
            {
                if (running)
                {
                    continue;
                }

                if (IsProcessAlive(() => process.HasExited))
                {
                    running = true;
                }
            }
        }

        return running;
    }

    internal static bool IsProcessAlive(Func<bool> hasExitedProbe)
    {
        try
        {
            return !hasExitedProbe();
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorAccessDenied)
        {
            // Access denied on HasExited indicates a running elevated/protected process (e.g. UAC or HoYoKProtect).
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }
}