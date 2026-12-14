using System.ComponentModel;
using FufuLauncher.Helpers;
using FufuLauncher.Services;
using Xunit;

namespace FufuLauncher.Tests;

public sealed class QuickFpsAndProcessTests
{
    [Fact]
    public void IsProcessAlive_TreatsAccessDeniedWin32ExceptionAsRunning()
    {
        Assert.True(GameProcessHelper.IsProcessAlive(() => throw new Win32Exception(5)));
    }

    [Fact]
    public void IsProcessAlive_HandlesNormalExitAndOtherErrors()
    {
        Assert.True(GameProcessHelper.IsProcessAlive(() => false));
        Assert.False(GameProcessHelper.IsProcessAlive(() => true));
        Assert.False(GameProcessHelper.IsProcessAlive(() => throw new InvalidOperationException()));
        Assert.False(GameProcessHelper.IsProcessAlive(() => throw new Win32Exception(87)));
    }

    [Fact]
    public void KeyPressTracker_SuppressesAutoRepeatAndAcceptsAfterRelease()
    {
        var tracker = new QuickFpsKeyPressTracker(staleKeyTimeoutMs: 1500);

        Assert.True(tracker.TryAcceptKeyDown(0x70, 1000));
        Assert.False(tracker.TryAcceptKeyDown(0x70, 1500));
        Assert.False(tracker.TryAcceptKeyDown(0x70, 1550));

        tracker.ReleaseKey(0x70);

        Assert.True(tracker.TryAcceptKeyDown(0x70, 1600));
    }

    [Fact]
    public void KeyPressTracker_RecoversAutomaticallyWhenKeyUpIsMissed()
    {
        var tracker = new QuickFpsKeyPressTracker(staleKeyTimeoutMs: 1500);

        Assert.True(tracker.TryAcceptKeyDown(0x71, 1000));
        // Continuous hold refreshes timestamp and stays suppressed.
        Assert.False(tracker.TryAcceptKeyDown(0x71, 1800));
        Assert.False(tracker.TryAcceptKeyDown(0x71, 2500));

        // Missed WM_KEYUP across UAC / focus switch; pressing again after stale timeout must work.
        Assert.True(tracker.TryAcceptKeyDown(0x71, 4100));
    }

    [Fact]
    public void KeyPressTracker_ClearUnlocksAllTrackedKeys()
    {
        var tracker = new QuickFpsKeyPressTracker(staleKeyTimeoutMs: 1500);

        Assert.True(tracker.TryAcceptKeyDown(0x72, 1000));
        Assert.False(tracker.TryAcceptKeyDown(0x72, 1100));

        tracker.Clear();

        Assert.True(tracker.TryAcceptKeyDown(0x72, 1200));
    }

    [Fact]
    public void MemoryOptimizationService_HookLeasesAreReferenceCountedAndIdempotent()
    {
        var baseline = MemoryOptimizationService.HasActiveLowLevelHook;
        Assert.False(baseline);

        var lease1 = MemoryOptimizationService.RegisterActiveLowLevelHook();
        Assert.True(MemoryOptimizationService.HasActiveLowLevelHook);

        var lease2 = MemoryOptimizationService.RegisterActiveLowLevelHook();
        Assert.True(MemoryOptimizationService.HasActiveLowLevelHook);

        lease1.Dispose();
        lease1.Dispose(); // Double-dispose must not decrement twice.
        Assert.True(MemoryOptimizationService.HasActiveLowLevelHook);

        lease2.Dispose();
        Assert.False(MemoryOptimizationService.HasActiveLowLevelHook);
    }

    [Fact]
    public void NormalizeRawInputVirtualKey_MapsRegularAndExtendedModifierKeys()
    {
        // Regular keys pass through unchanged.
        Assert.Equal(89, QuickFpsKeyPressTracker.NormalizeRawInputVirtualKey(89, 0x15, 0)); // Y
        Assert.Equal(73, QuickFpsKeyPressTracker.NormalizeRawInputVirtualKey(73, 0x17, 0)); // I
        Assert.Equal(38, QuickFpsKeyPressTracker.NormalizeRawInputVirtualKey(38, 0x48, 0x0002)); // Up (E0)
        Assert.Equal(40, QuickFpsKeyPressTracker.NormalizeRawInputVirtualKey(40, 0x50, 0x0002)); // Down (E0)

        // Fake 0xFF raw input prefix packets are ignored.
        Assert.Equal(0, QuickFpsKeyPressTracker.NormalizeRawInputVirtualKey(0xFF, 0x2A, 0));

        // Left/Right Control & Alt split via E0 flag; Shift via makeCode/MapVirtualKey.
        Assert.Equal(0xA2, QuickFpsKeyPressTracker.NormalizeRawInputVirtualKey(0x11, 0x1D, 0)); // LCtrl
        Assert.Equal(0xA3, QuickFpsKeyPressTracker.NormalizeRawInputVirtualKey(0x11, 0x1D, 0x0002)); // RCtrl
        Assert.Equal(0xA4, QuickFpsKeyPressTracker.NormalizeRawInputVirtualKey(0x12, 0x38, 0)); // LAlt
        Assert.Equal(0xA5, QuickFpsKeyPressTracker.NormalizeRawInputVirtualKey(0x12, 0x38, 0x0002)); // RAlt
        Assert.Equal(0xA0, QuickFpsKeyPressTracker.NormalizeRawInputVirtualKey(0x10, 0x2A, 0)); // LShift
        Assert.Equal(0xA1, QuickFpsKeyPressTracker.NormalizeRawInputVirtualKey(0x10, 0x36, 0)); // RShift
    }
}
