/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Channels;
using CommunityToolkit.Mvvm.Messaging;
using FufuLauncher.Contracts.Services;
using FufuLauncher.Helpers;
using FufuLauncher.Messages;
using FufuLauncher.Models;

namespace FufuLauncher.Services;

public sealed class QuickFpsHotkeyService : IDisposable
{
    public const string SettingsKey = "QuickFpsSettings";

    private const string TargetFpsSection = "TargetFps";
    private const string TargetFpsValueKey = "Value";
    private const string MainPluginConfigName = "config.ini";
    private static readonly TimeSpan GameWatchInterval = TimeSpan.FromSeconds(3);
    private const uint KeyPollIntervalMs = 20;

    private static readonly IntPtr HwndMessage = new(-3);
    private static readonly IntPtr PollTimerId = new(1);

    private const uint WmClose = 0x0010;
    private const uint WmDestroy = 0x0002;
    private const uint WmInput = 0x00FF;
    private const uint WmTimer = 0x0113;
    private const uint WmKeyDown = 0x0100;
    private const uint WmKeyUp = 0x0101;
    private const uint WmSysKeyDown = 0x0104;
    private const uint WmSysKeyUp = 0x0105;

    private const uint RidInput = 0x10000003;
    private const uint RimTypeKeyboard = 1;
    private const uint RidevInputSink = 0x00000100;
    private const uint RidevRemove = 0x00000001;
    private const ushort RiKeyBreak = 0x0001;
    private const ushort HidUsagePageGeneric = 0x01;
    private const ushort HidUsageGenericKeyboard = 0x06;
    private const uint MapVkVscToVkEx = 3;

    private readonly ILocalSettingsService _settingsService;
    private readonly LightweightPluginService _lightweightPlugin;
    private readonly object _stateLock = new();
    private readonly object _listenerLifecycleLock = new();
    private readonly object _watcherLock = new();
    private readonly QuickFpsKeyPressTracker _keyTracker = new();
    private readonly WndProcDelegate _wndProc;
    private readonly SemaphoreSlim _updateGate = new(1, 1);
    private readonly Channel<KeyTrigger> _keyChannel;
    private readonly CancellationTokenSource _disposeCts = new();

    private QuickFpsSettings _settings = new();
    private QuickFpsSettings _activeSettings = new();
    private InputListenerSession? _listenerSession;
    private CancellationTokenSource? _gameWatchCts;
    private volatile bool _gameRunning;
    private volatile bool _disposed;

    public QuickFpsHotkeyService(ILocalSettingsService settingsService, LightweightPluginService lightweightPlugin)
    {
        _settingsService = settingsService;
        _lightweightPlugin = lightweightPlugin;
        _wndProc = ListenerWndProc;
        _keyChannel = Channel.CreateBounded<KeyTrigger>(new BoundedChannelOptions(32)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });
        _ = Task.Run(() => ProcessKeyEventsAsync(_disposeCts.Token));
    }

    public QuickFpsSettings Settings
    {
        get
        {
            lock (_stateLock)
            {
                return _settings.Clone();
            }
        }
    }

    public bool IsMainPluginInstalled =>
        File.Exists(LightweightPluginService.MainPluginDllPath) ||
        LightweightPluginService.FindMainPluginDisabledPath() != null;

    public bool IsMainPluginConfigAvailable => File.Exists(GetMainPluginConfigPath());

    private bool IsListenerAlive
    {
        get
        {
            lock (_listenerLifecycleLock)
            {
                return _listenerSession is { Thread.IsAlive: true };
            }
        }
    }

    public async Task InitializeAsync()
    {
        await _updateGate.WaitAsync().ConfigureAwait(false);
        try
        {
            DebugLog.Info("QuickFpsHotkeyService", "Initialize start");
            await LoadSettingsAsync().ConfigureAwait(false);
            ApplyListeningState();

            var settings = Settings;
            DebugLog.Info("QuickFpsHotkeyService", $"Initialize done: {Describe(settings)}");
            DebugLog.Info("QuickFpsHotkeyService",
                $"Main plugin config: {GetMainPluginConfigPath()} (exists={File.Exists(GetMainPluginConfigPath())})");
            DebugLog.Info("QuickFpsHotkeyService",
                $"Lightweight mode: {_lightweightPlugin.IsLightweightMode}, isAdmin={SystemEnvironmentHelper.IsRunningAsAdministrator()}");
        }
        catch (Exception ex)
        {
            DebugLog.Info("QuickFpsHotkeyService", $"Initialize failed: {ex}");
        }
        finally
        {
            _updateGate.Release();
        }
    }

    public async Task UpdateSettingsAsync(QuickFpsSettings settings)
    {
        var applied = false;
        await _updateGate.WaitAsync().ConfigureAwait(false);
        try
        {
            settings.Normalize();
            var snapshot = settings.Clone();
            lock (_stateLock)
            {
                _settings = snapshot;
            }

            Volatile.Write(ref _activeSettings, snapshot);

            DebugLog.Info("QuickFpsHotkeyService", $"Settings update: {Describe(settings)}");
            await _settingsService.SaveSettingAsync(SettingsKey, settings).ConfigureAwait(false);
            DebugLog.Info("QuickFpsHotkeyService", "Settings saved");
            ApplyListeningState();
            applied = true;
        }
        catch (Exception ex)
        {
            DebugLog.Info("QuickFpsHotkeyService", $"Settings update failed: {ex}");
        }
        finally
        {
            _updateGate.Release();
        }

        if (!applied)
        {
            return;
        }

        try
        {
            WeakReferenceMessenger.Default.Send(new QuickFpsSettingsChangedMessage(Settings));
        }
        catch (Exception ex)
        {
            DebugLog.Info("QuickFpsHotkeyService", $"Settings broadcast failed: {ex.Message}");
        }
    }

    public void NotifyGameStarted()
    {
        if (_disposed)
        {
            return;
        }

        var settings = Settings;
        if (!settings.Enabled)
        {
            return;
        }

        _gameRunning = true;
        _keyTracker.Clear();
        DebugLog.Info("QuickFpsHotkeyService", "Game launch confirmed; ensuring input listener is active");
        StartListener();
    }

    private void ApplyListeningState()
    {
        var settings = Settings;
        DebugLog.Info("QuickFpsHotkeyService", $"ApplyListeningState: {Describe(settings)}");

        if (!settings.Enabled)
        {
            StopGameWatcher();
            StopListener();
            _gameRunning = false;
            DebugLog.Info("QuickFpsHotkeyService", "Listening disabled");
            return;
        }

        StartGameWatcher();

        if (settings.ListenOnlyWhileGameRunning)
        {
            if (_gameRunning)
            {
                StartListener();
            }
            else
            {
                StopListener();
            }
        }
        else
        {
            _gameRunning = true;
            StartListener();
        }
    }

    private void StartGameWatcher()
    {
        lock (_watcherLock)
        {
            if (_gameWatchCts != null || _disposed)
            {
                return;
            }

            var cancellation = new CancellationTokenSource();
            _gameWatchCts = cancellation;
            DebugLog.Info("QuickFpsHotkeyService", "Game watcher started");
            _ = Task.Run(() => WatchGameAsync(cancellation));
        }
    }

    private void StopGameWatcher()
    {
        CancellationTokenSource? cancellation;
        lock (_watcherLock)
        {
            cancellation = _gameWatchCts;
            _gameWatchCts = null;
        }

        if (cancellation == null)
        {
            return;
        }

        DebugLog.Info("QuickFpsHotkeyService", "Game watcher stopped");
        try
        {
            cancellation.Cancel();
            cancellation.Dispose();
        }
        catch
        {
        }
    }

    private async Task WatchGameAsync(CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        bool? previousDetectedRunning = null;

        while (!token.IsCancellationRequested && !_disposed)
        {
            var isRunning = false;
            try
            {
                isRunning = await GameProcessHelper.IsGameRunningAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                DebugLog.Info("QuickFpsHotkeyService", $"Game process check failed: {ex.Message}");
            }

            if (token.IsCancellationRequested || _disposed)
            {
                break;
            }

            var settings = Settings;
            if (!settings.Enabled)
            {
                break;
            }

            if (isRunning)
            {
                if (previousDetectedRunning != true)
                {
                    _gameRunning = true;
                    _keyTracker.Clear();
                    DebugLog.Info("QuickFpsHotkeyService", "Game running detected; starting input listener");
                    StartListener();
                }
                else if (!IsListenerAlive)
                {
                    DebugLog.Info("QuickFpsHotkeyService",
                        "Input listener thread inactive while game running; restarting listener");
                    RestartListener();
                }
            }
            else
            {
                if (previousDetectedRunning == true)
                {
                    _keyTracker.Clear();
                    DebugLog.Info("QuickFpsHotkeyService", "Game not running detected");
                }

                if (settings.ListenOnlyWhileGameRunning)
                {
                    _gameRunning = false;
                    StopListener();
                }
                else
                {
                    _gameRunning = true;
                    StartListener();
                }
            }

            previousDetectedRunning = isRunning;

            try
            {
                await Task.Delay(GameWatchInterval, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task ProcessKeyEventsAsync(CancellationToken token)
    {
        try
        {
            await foreach (var trigger in _keyChannel.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                try
                {
                    HandleKeyPress(trigger.VkCode, trigger.Source);
                }
                catch (Exception ex)
                {
                    DebugLog.Info("QuickFpsHotkeyService", $"Key event processing failed: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task LoadSettingsAsync()
    {
        QuickFpsSettings? loaded = null;
        try
        {
            var stored = await _settingsService.ReadSettingAsync(SettingsKey).ConfigureAwait(false);
            var json = stored switch
            {
                JsonElement element when element.ValueKind == JsonValueKind.Object => element.GetRawText(),
                JsonElement element when element.ValueKind == JsonValueKind.String => element.GetString(),
                string text => text,
                _ => null
            };

            DebugLog.Info("QuickFpsHotkeyService", $"Stored settings raw: {json ?? "<null>"}");

            if (!string.IsNullOrWhiteSpace(json))
            {
                loaded = JsonSerializer.Deserialize<QuickFpsSettings>(json);
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("QuickFpsHotkeyService", $"Failed to read settings: {ex.Message}");
        }

        loaded ??= new QuickFpsSettings();
        loaded.Normalize();
        var snapshot = loaded.Clone();
        lock (_stateLock)
        {
            _settings = snapshot;
        }

        Volatile.Write(ref _activeSettings, snapshot);
    }

    private void RestartListener()
    {
        lock (_listenerLifecycleLock)
        {
            if (_disposed)
            {
                return;
            }

            StopListenerLocked();
            StartListenerLocked();
        }
    }

    private void StartListener()
    {
        lock (_listenerLifecycleLock)
        {
            StartListenerLocked();
        }
    }

    private void StartListenerLocked()
    {
        if (_disposed || _listenerSession is { Thread.IsAlive: true })
        {
            return;
        }

        var session = new InputListenerSession();
        var thread = new Thread(() => ListenerThreadProc(session))
        {
            IsBackground = true,
            Name = "QuickFpsInputThread"
        };
        session.Thread = thread;
        _listenerSession = session;
        thread.Start();
        DebugLog.Info("QuickFpsHotkeyService", "Input listener thread starting");
    }

    private void StopListener()
    {
        lock (_listenerLifecycleLock)
        {
            StopListenerLocked();
        }
    }

    private void StopListenerLocked()
    {
        var session = _listenerSession;
        _listenerSession = null;
        _keyTracker.Clear();

        if (session == null)
        {
            return;
        }

        DebugLog.Info("QuickFpsHotkeyService", "Stopping input listener");
        Interlocked.Exchange(ref session.StopRequested, 1);

        var thread = session.Thread;
        if (thread is not { IsAlive: true })
        {
            return;
        }

        session.Ready.Wait(500);

        var hwnd = Volatile.Read(ref session.WindowHandle);
        if (hwnd != IntPtr.Zero)
        {
            PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
        }

        if (Thread.CurrentThread != thread)
        {
            thread.Join(500);
        }
    }

    private void ListenerThreadProc(InputListenerSession session)
    {
        var hInstance = GetModuleHandle(null);
        var className = $"FufuQuickFpsInput_{Guid.NewGuid():N}";
        ushort classAtom = 0;

        try
        {
            var wc = new WndClassEx
            {
                cbSize = (uint)Marshal.SizeOf<WndClassEx>(),
                lpfnWndProc = _wndProc,
                hInstance = hInstance,
                lpszClassName = className
            };

            classAtom = RegisterClassEx(ref wc);
            if (classAtom == 0)
            {
                var err = Marshal.GetLastWin32Error();
                DebugLog.Info("QuickFpsHotkeyService",
                    $"RegisterClassEx failed (win32={err}); falling back to async key polling");
                session.Ready.Set();
                RunFallbackPollingLoop(session);
                return;
            }

            var hwnd = CreateWindowEx(
                0,
                className,
                string.Empty,
                0,
                0,
                0,
                0,
                0,
                HwndMessage,
                IntPtr.Zero,
                hInstance,
                IntPtr.Zero);

            if (hwnd == IntPtr.Zero)
            {
                var err = Marshal.GetLastWin32Error();
                DebugLog.Info("QuickFpsHotkeyService",
                    $"CreateWindowEx failed (win32={err}); falling back to async key polling");
                session.Ready.Set();
                RunFallbackPollingLoop(session);
                return;
            }

            Volatile.Write(ref session.WindowHandle, hwnd);

            var rid = new RawInputDevice
            {
                UsagePage = HidUsagePageGeneric,
                Usage = HidUsageGenericKeyboard,
                Flags = RidevInputSink,
                TargetWindow = hwnd
            };

            var rawRegistered = RegisterRawInputDevices([rid], 1, (uint)Marshal.SizeOf<RawInputDevice>());
            var rawError = rawRegistered ? 0 : Marshal.GetLastWin32Error();

            // Seed currently held keys so keys already pressed at start do not trigger spuriously.
            SeedCurrentlyPressedConfiguredKeys();

            var timerHandle = SetTimer(hwnd, PollTimerId, KeyPollIntervalMs, IntPtr.Zero);
            session.Ready.Set();

            if (Volatile.Read(ref session.StopRequested) != 0)
            {
                DestroyWindow(hwnd);
                return;
            }

            DebugLog.Info("QuickFpsHotkeyService",
                $"Input listener active: rawInput={rawRegistered} (err={rawError}), pollTimer={timerHandle != IntPtr.Zero} ({KeyPollIntervalMs}ms)");

            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }

            DebugLog.Info("QuickFpsHotkeyService", "Input listener message loop exited");
        }
        catch (Exception ex)
        {
            session.Ready.Set();
            DebugLog.Info("QuickFpsHotkeyService", $"Input listener thread failed: {ex}");
        }
        finally
        {
            Volatile.Write(ref session.WindowHandle, IntPtr.Zero);
            if (classAtom != 0)
            {
                UnregisterClass(className, hInstance);
            }

            session.Ready.Set();
        }
    }

    private void RunFallbackPollingLoop(InputListenerSession session)
    {
        SeedCurrentlyPressedConfiguredKeys();
        while (Volatile.Read(ref session.StopRequested) == 0 && !_disposed)
        {
            PollConfiguredKeys();
            Thread.Sleep((int)KeyPollIntervalMs);
        }
    }

    private IntPtr ListenerWndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WmInput:
                ProcessRawInputMessage(lParam);
                return IntPtr.Zero;

            case WmTimer:
                if (wParam == PollTimerId)
                {
                    PollConfiguredKeys();
                }

                return IntPtr.Zero;

            case WmClose:
                DestroyWindow(hwnd);
                return IntPtr.Zero;

            case WmDestroy:
                try
                {
                    KillTimer(hwnd, PollTimerId);
                    var removeRid = new RawInputDevice
                    {
                        UsagePage = HidUsagePageGeneric,
                        Usage = HidUsageGenericKeyboard,
                        Flags = RidevRemove,
                        TargetWindow = IntPtr.Zero
                    };
                    RegisterRawInputDevices([removeRid], 1, (uint)Marshal.SizeOf<RawInputDevice>());
                }
                catch
                {
                }

                PostQuitMessage(0);
                return IntPtr.Zero;
        }

        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void ProcessRawInputMessage(IntPtr rawInputHandle)
    {
        try
        {
            var settings = Volatile.Read(ref _activeSettings);
            if (!settings.Enabled)
            {
                return;
            }

            var headerSize = (uint)Marshal.SizeOf<RawInputHeader>();
            uint dataSize = 0;
            if (GetRawInputData(rawInputHandle, RidInput, IntPtr.Zero, ref dataSize, headerSize) != 0 ||
                dataSize < Marshal.SizeOf<RawKeyboardInput>() ||
                dataSize > 1024)
            {
                return;
            }

            var buffer = Marshal.AllocHGlobal((int)dataSize);
            try
            {
                if (GetRawInputData(rawInputHandle, RidInput, buffer, ref dataSize, headerSize) != dataSize)
                {
                    return;
                }

                var header = Marshal.PtrToStructure<RawInputHeader>(buffer);
                if (header.Type != RimTypeKeyboard)
                {
                    return;
                }

                var keyboard = Marshal.PtrToStructure<RawKeyboard>(IntPtr.Add(buffer, (int)headerSize));
                var isKeyUp = (keyboard.Flags & RiKeyBreak) != 0 ||
                              keyboard.Message is WmKeyUp or WmSysKeyUp;
                var isKeyDown = !isKeyUp &&
                                (keyboard.Message is WmKeyDown or WmSysKeyDown or 0);

                if (!isKeyDown && !isKeyUp)
                {
                    return;
                }

                var normalizedVk = QuickFpsKeyPressTracker.NormalizeRawInputVirtualKey(
                    keyboard.VKey,
                    keyboard.MakeCode,
                    keyboard.Flags,
                    code => MapVirtualKey(code, MapVkVscToVkEx));

                if (normalizedVk == 0)
                {
                    return;
                }

                var matchedVk = ResolveConfiguredKey(settings, normalizedVk, keyboard.VKey);
                if (matchedVk == 0)
                {
                    return;
                }

                if (isKeyDown)
                {
                    if (_keyTracker.TryAcceptKeyDown(matchedVk, Environment.TickCount64))
                    {
                        _keyChannel.Writer.TryWrite(new KeyTrigger(matchedVk, "RawInput"));
                    }
                }
                else
                {
                    _keyTracker.ReleaseKey(matchedVk);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch
        {
        }
    }

    private void SeedCurrentlyPressedConfiguredKeys()
    {
        var settings = Volatile.Read(ref _activeSettings);
        if (!settings.Enabled)
        {
            return;
        }

        var now = Environment.TickCount64;
        foreach (var vk in EnumerateConfiguredKeys(settings))
        {
            if ((GetAsyncKeyState(vk) & 0x8000) != 0)
            {
                _keyTracker.TryAcceptKeyDown(vk, now);
            }
        }
    }

    private void PollConfiguredKeys()
    {
        var settings = Volatile.Read(ref _activeSettings);
        if (!settings.Enabled)
        {
            return;
        }

        if (settings.ListenOnlyWhileGameRunning && !_gameRunning)
        {
            return;
        }

        var now = Environment.TickCount64;
        foreach (var vk in EnumerateConfiguredKeys(settings))
        {
            var isDown = (GetAsyncKeyState(vk) & 0x8000) != 0;
            if (isDown)
            {
                if (_keyTracker.TryAcceptKeyDown(vk, now))
                {
                    _keyChannel.Writer.TryWrite(new KeyTrigger(vk, "AsyncKeyState"));
                }
            }
            else
            {
                _keyTracker.ReleaseKey(vk);
            }
        }
    }

    private static int[] EnumerateConfiguredKeys(QuickFpsSettings settings)
    {
        Span<int> seen = stackalloc int[QuickFpsSettings.SlotCount + 2];
        var count = 0;

        static void AddUnique(Span<int> buffer, ref int length, int vk)
        {
            if (vk <= 0 || vk >= 256)
            {
                return;
            }

            for (var i = 0; i < length; i++)
            {
                if (buffer[i] == vk)
                {
                    return;
                }
            }

            buffer[length++] = vk;
        }

        if (settings.SwitchPresetsEnabled)
        {
            for (var i = 0; i < QuickFpsSettings.SlotCount; i++)
            {
                AddUnique(seen, ref count, settings.SlotKeys[i]);
            }
        }

        if (settings.AdjustEnabled)
        {
            AddUnique(seen, ref count, settings.IncreaseKey);
            AddUnique(seen, ref count, settings.DecreaseKey);
        }

        var result = new int[count];
        for (var i = 0; i < count; i++)
        {
            result[i] = seen[i];
        }

        return result;
    }

    private static int ResolveConfiguredKey(QuickFpsSettings settings, int normalizedVk, ushort rawVk)
    {
        if (IsConfiguredKey(settings, normalizedVk))
        {
            return normalizedVk;
        }

        if (rawVk != normalizedVk && IsConfiguredKey(settings, rawVk))
        {
            return rawVk;
        }

        return 0;
    }

    private void HandleKeyPress(int vkCode, string source)
    {
        var settings = Settings;
        if (!IsConfiguredKey(settings, vkCode))
        {
            return;
        }

        DebugLog.Info("QuickFpsHotkeyService", $"Hotkey matched: vk={vkCode}, source={source}, enabled={settings.Enabled}, " +
                                               $"listenOnlyWhileGame={settings.ListenOnlyWhileGameRunning}, gameRunning={_gameRunning}");

        if (!settings.Enabled)
        {
            DebugLog.Info("QuickFpsHotkeyService", "Key ignored: feature disabled");
            return;
        }

        if (settings.ListenOnlyWhileGameRunning && !_gameRunning)
        {
            DebugLog.Info("QuickFpsHotkeyService", "Key ignored: game not running");
            return;
        }

        if (settings.SwitchPresetsEnabled)
        {
            for (var i = 0; i < QuickFpsSettings.SlotCount; i++)
            {
                if (vkCode != settings.SlotKeys[i])
                {
                    continue;
                }

                DebugLog.Info("QuickFpsHotkeyService", $"Slot {i + 1} matched, fps={settings.SlotFps[i]}");
                if (settings.SlotFps[i] >= 1)
                {
                    ApplyTargetFps(settings.SlotFps[i]);
                }

                return;
            }
        }

        if (!settings.AdjustEnabled)
        {
            DebugLog.Info("QuickFpsHotkeyService", "Key ignored: adjust disabled");
            return;
        }

        var increase = settings.IncreaseKey != 0 && vkCode == settings.IncreaseKey;
        var decrease = settings.DecreaseKey != 0 && vkCode == settings.DecreaseKey;
        if (!increase && !decrease)
        {
            DebugLog.Info("QuickFpsHotkeyService", "Key ignored: no action configured for this key");
            return;
        }

        var current = ReadTargetFps(GetMainPluginConfigPath());
        DebugLog.Info("QuickFpsHotkeyService",
            $"Adjust matched: {(increase ? "increase" : "decrease")}, current={current}, step={settings.AdjustStep}");

        if (current < 1)
        {
            DebugLog.Info("QuickFpsHotkeyService", "Adjust ignored: could not read current TargetFps");
            return;
        }

        if (increase)
        {
            ApplyTargetFps(Math.Clamp(current + settings.AdjustStep,
                QuickFpsSettings.MinHotkeyFps, QuickFpsSettings.MaxFps));
        }
        else if (current > QuickFpsSettings.MinHotkeyFps)
        {
            ApplyTargetFps(Math.Max(QuickFpsSettings.MinHotkeyFps, current - settings.AdjustStep));
        }
        else
        {
            DebugLog.Info("QuickFpsHotkeyService", "Adjust ignored: current fps is already at the 60 floor");
        }
    }

    private static bool IsConfiguredKey(QuickFpsSettings settings, int vkCode)
    {
        if (settings.AdjustEnabled)
        {
            if (settings.IncreaseKey != 0 && vkCode == settings.IncreaseKey) return true;
            if (settings.DecreaseKey != 0 && vkCode == settings.DecreaseKey) return true;
        }

        if (!settings.SwitchPresetsEnabled) return false;

        for (var i = 0; i < QuickFpsSettings.SlotCount; i++)
        {
            if (settings.SlotKeys[i] != 0 && vkCode == settings.SlotKeys[i]) return true;
        }

        return false;
    }

    private void ApplyTargetFps(int fps)
    {
        try
        {
            if (_lightweightPlugin.IsLightweightMode)
            {
                DebugLog.Info("QuickFpsHotkeyService", "Write skipped: lightweight mode");
                return;
            }

            var configPath = GetMainPluginConfigPath();
            if (!File.Exists(configPath))
            {
                DebugLog.Info("QuickFpsHotkeyService", $"Write skipped: config not found ({configPath})");
                return;
            }

            fps = Math.Clamp(fps, 1, QuickFpsSettings.MaxFps);
            var current = ReadTargetFps(configPath);
            if (current == fps)
            {
                DebugLog.Info("QuickFpsHotkeyService", $"Write skipped: TargetFps already {fps}");
                return;
            }

            var iniFile = new IniFile(configPath);
            iniFile.WriteValue(TargetFpsSection, TargetFpsValueKey,
                fps.ToString(CultureInfo.InvariantCulture));
            DebugLog.Info("QuickFpsHotkeyService", $"TargetFps written: {current} -> {fps} ({configPath})");

            UpdateActivePresetTargetFps(fps);
            WeakReferenceMessenger.Default.Send(new QuickFpsTargetFpsChangedMessage(fps));
        }
        catch (Exception ex)
        {
            DebugLog.Info("QuickFpsHotkeyService", $"TargetFps write failed: {ex}");
        }
    }

    private static void UpdateActivePresetTargetFps(int fps)
    {
        try
        {
            var presetsDirectory = PluginPresetStorage.GetDirectory(LightweightPluginService.MainPluginFolderName);
            var activeId = PluginPresetStorage.ReadActivePresetId(presetsDirectory, includeLegacyMain: true);
            if (string.IsNullOrWhiteSpace(activeId))
            {
                var fallbackDir =
                    PluginPresetStorage.GetFallbackDirectory(LightweightPluginService.MainPluginFolderName);
                if (!string.Equals(presetsDirectory, fallbackDir, StringComparison.OrdinalIgnoreCase))
                {
                    presetsDirectory = fallbackDir;
                    activeId = PluginPresetStorage.ReadActivePresetId(presetsDirectory, includeLegacyMain: true);
                }
            }

            if (string.IsNullOrWhiteSpace(activeId))
            {
                DebugLog.Info("QuickFpsHotkeyService", "[QuickFps] Active preset update skipped: no active preset");
                return;
            }

            var preset = PluginPresetStorage.ReadPresets(presetsDirectory, includeLegacyMain: true)
                .FirstOrDefault(item => string.Equals(item.Id, activeId, StringComparison.OrdinalIgnoreCase));
            if (preset == null || string.IsNullOrEmpty(preset.FilePath))
            {
                DebugLog.Info("QuickFpsHotkeyService",
                    $"[QuickFps] Active preset update skipped: preset not found ({activeId})");
                return;
            }

            var section = preset.ConfigData
                .FirstOrDefault(item => item.Key.Equals(TargetFpsSection, StringComparison.OrdinalIgnoreCase))
                .Value;
            if (section == null)
            {
                section = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                preset.ConfigData[TargetFpsSection] = section;
            }

            var valueKey = section.Keys
                               .FirstOrDefault(key => key.Equals(TargetFpsValueKey, StringComparison.OrdinalIgnoreCase))
                           ?? TargetFpsValueKey;
            section[valueKey] = fps.ToString(CultureInfo.InvariantCulture);
            var options = new JsonSerializerOptions { WriteIndented = true };
            File.WriteAllText(preset.FilePath, JsonSerializer.Serialize(preset, options));
            DebugLog.Info("QuickFpsHotkeyService",
                $"[QuickFps] Active preset '{preset.Name}' TargetFps -> {fps}");
        }
        catch (Exception ex)
        {
            DebugLog.Info("QuickFpsHotkeyService", $"[QuickFps] Active preset update failed: {ex.Message}");
        }
    }

    private static int ReadTargetFps(string configPath)
    {
        try
        {
            if (!File.Exists(configPath))
            {
                return 0;
            }

            var sections = new IniFile(configPath).ReadAll();
            if (sections.TryGetValue(TargetFpsSection, out var section) &&
                section.TryGetValue(TargetFpsValueKey, out var raw) &&
                int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) &&
                value >= 1)
            {
                return Math.Min(value, QuickFpsSettings.MaxFps);
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("QuickFpsHotkeyService", $"TargetFps read failed: {ex.Message}");
        }

        return 0;
    }

    private static string GetMainPluginConfigPath() =>
        Path.Combine(LightweightPluginService.MainPluginDir, MainPluginConfigName);

    private static string Describe(QuickFpsSettings settings)
    {
        var slots = string.Join(", ", Enumerable.Range(0, QuickFpsSettings.SlotCount)
            .Select(i => $"{i + 1}:{settings.SlotFps[i]}/key={settings.SlotKeys[i]}"));

        return $"enabled={settings.Enabled}, gameOnly={settings.ListenOnlyWhileGameRunning}, " +
               $"switch={settings.SwitchPresetsEnabled}, adjust={settings.AdjustEnabled}, " +
               $"step={settings.AdjustStep}, inc={settings.IncreaseKey}, dec={settings.DecreaseKey}, " +
               $"slots=[{slots}]";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DebugLog.Info("QuickFpsHotkeyService", "Dispose");
        StopGameWatcher();
        StopListener();
        _keyChannel.Writer.TryComplete();
        try
        {
            _disposeCts.Cancel();
            _disposeCts.Dispose();
        }
        catch
        {
        }
    }

    private readonly record struct KeyTrigger(int VkCode, string Source);

    private sealed class InputListenerSession
    {
        public readonly ManualResetEventSlim Ready = new(false);
        public Thread? Thread;
        public int StopRequested;
        public IntPtr WindowHandle;
    }

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public Point pt;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint cbSize;
        public uint style;
        public WndProcDelegate lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort UsagePage;
        public ushort Usage;
        public uint Flags;
        public IntPtr TargetWindow;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        public uint Type;
        public uint Size;
        public IntPtr Device;
        public IntPtr WParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawKeyboard
    {
        public ushort MakeCode;
        public ushort Flags;
        public ushort Reserved;
        public ushort VKey;
        public uint Message;
        public uint ExtraInformation;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawKeyboardInput
    {
        public RawInputHeader Header;
        public RawKeyboard Keyboard;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassEx(ref WndClassEx lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool UnregisterClass(string lpClassName, IntPtr hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out Msg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref Msg lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref Msg lpMsg);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetTimer(IntPtr hWnd, IntPtr nIDEvent, uint uElapse, IntPtr lpTimerFunc);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool KillTimer(IntPtr hWnd, IntPtr uIDEvent);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(
        [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] RawInputDevice[] pRawInputDevices,
        uint uiNumDevices,
        uint cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(
        IntPtr hRawInput,
        uint uiCommand,
        IntPtr pData,
        ref uint pcbSize,
        uint cbSizeHeader);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);
}
