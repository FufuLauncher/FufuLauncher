/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace FufuLauncher.Helpers;

public sealed class QuickFpsKeyPressTracker
{
    public const long DefaultStaleKeyTimeoutMs = 1500;

    private readonly long _staleKeyTimeoutMs;
    private readonly object _lock = new();
    private readonly Dictionary<int, long> _downKeyTicks = new();

    public QuickFpsKeyPressTracker(long staleKeyTimeoutMs = DefaultStaleKeyTimeoutMs)
    {
        _staleKeyTimeoutMs = staleKeyTimeoutMs > 0 ? staleKeyTimeoutMs : DefaultStaleKeyTimeoutMs;
    }

    public bool TryAcceptKeyDown(int vkCode, long timestampMs)
    {
        lock (_lock)
        {
            if (_downKeyTicks.TryGetValue(vkCode, out var lastTick) &&
                timestampMs - lastTick >= 0 &&
                timestampMs - lastTick <= _staleKeyTimeoutMs)
            {
                _downKeyTicks[vkCode] = timestampMs;
                return false;
            }

            _downKeyTicks[vkCode] = timestampMs;
            return true;
        }
    }

    public void ReleaseKey(int vkCode)
    {
        lock (_lock)
        {
            _downKeyTicks.Remove(vkCode);
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _downKeyTicks.Clear();
        }
    }

    public static int NormalizeRawInputVirtualKey(ushort vKey, ushort makeCode, ushort flags,
        Func<uint, uint>? mapScanCodeToVkEx = null)
    {
        if (vKey == 0 || vKey == 0xFF)
        {
            return 0;
        }

        const ushort riKeyE0 = 0x0002;
        var isE0 = (flags & riKeyE0) != 0;

        return vKey switch
        {
            0x10 => mapScanCodeToVkEx != null
                ? ResolveMappedOrFallback(mapScanCodeToVkEx(makeCode), 0x10)
                : (makeCode == 0x36 ? 0xA1 : 0xA0),
            0x11 => isE0 ? 0xA3 : 0xA2,
            0x12 => isE0 ? 0xA5 : 0xA4,
            _ => vKey
        };
    }

    private static int ResolveMappedOrFallback(uint mapped, int fallback) =>
        mapped is > 0 and < 256 ? (int)mapped : fallback;
}
