/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using FufuLauncher.Helpers;

namespace FufuLauncher.Services
{
    public static class MemoryOptimizationService
    {
        public const string IsEnabledSettingKey = "IsMemoryReleaseEnabled";

        private static int _activeLowLevelHookCount;

        public static bool HasActiveLowLevelHook => Volatile.Read(ref _activeLowLevelHookCount) > 0;

        public static IDisposable RegisterActiveLowLevelHook()
        {
            Interlocked.Increment(ref _activeLowLevelHookCount);
            return new LowLevelHookLease();
        }

        [DllImport("kernel32.dll")]
        private static extern bool SetProcessWorkingSetSize(IntPtr process, int minimumWorkingSetSize,
            int maximumWorkingSetSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetCurrentProcess();

        public static void FlushMemory()
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
            {
                return;
            }

            try
            {
                if (HasActiveLowLevelHook)
                {
                    // Avoid blocking Gen2 GC and working-set eviction while WH_KEYBOARD_LL/WH_MOUSE_LL hooks are active;
                    // freezing or paging out the hook thread can trigger Windows LowLevelHooksTimeout silent unhooking.
                    GC.Collect(2, GCCollectionMode.Optimized, blocking: false, compacting: false);
                    DebugLog.Info("MemoryOptimizationService",
                        "Low-level input hook active; used non-blocking GC and skipped working-set trim");
                    return;
                }

                GC.Collect(2, GCCollectionMode.Aggressive, true, true);
                GC.WaitForPendingFinalizers();
                GC.Collect(0, GCCollectionMode.Forced, true);
                SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);
            }
            catch (Exception ex)
            {
                DebugLog.Info("MemoryOptimizationService", $"Memory cleanup error: {ex.Message}");
            }
        }

        private sealed class LowLevelHookLease : IDisposable
        {
            private int _disposed;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    Interlocked.Decrement(ref _activeLowLevelHookCount);
                }
            }
        }
    }
}