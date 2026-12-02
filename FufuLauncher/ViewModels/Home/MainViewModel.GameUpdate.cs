/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FufuLauncher.Helpers;
using FufuLauncher.Models.GameServer;
using FufuLauncher.Services.GameServer;
using FufuLauncher.Views;

namespace FufuLauncher.ViewModels;

public partial class MainViewModel
{
    private sealed record InstalledGame(string Directory, GameServerScheme Scheme, Version Version);

    private InstalledGame? _checkedGame;
    private bool _gameNeedsUpdate;
    private int _predownloadCacheCheck;
    private Task _gameUpdateCheck = Task.CompletedTask;
    private DateTimeOffset? _nextGameUpdateCheck;
    private readonly Dictionary<string, GameUpdateWindow> _homeUpdateWindows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, GameUpdateWindow> _homePredownloadWindows = new(StringComparer.OrdinalIgnoreCase);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPredownloadButton))]
    private Version? _availablePredownload;

    public bool ShowPredownloadButton => AvailablePredownload is not null && !IsGameLaunching && !IsGameRunning;

    private InstalledGame? ReadInstalledGame()
    {
        try
        {
            string path = _gameLauncherService.GetGamePath();
            if (!Directory.Exists(path)) return null;

            var configuration = App.GetService<GameServerConfigurationService>();
            var scheme = configuration.TryDetectCurrentScheme(path);
            return scheme is not null && SophonBuildClient.ParseGameVersion(configuration.TryGetGameVersion(path)) is { } version
                ? new InstalledGame(path, scheme, version)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DebugLog.Info("MainViewModel.Game", $"Cannot read installed game version: {ex.Message}");
            return null;
        }
    }

    public Task RefreshGameUpdateAsync()
    {
        var game = ReadInstalledGame();
        if (game == _checkedGame && DateTimeOffset.UtcNow < _nextGameUpdateCheck)
        {
            return _gameUpdateCheck;
        }

        if (game != _checkedGame)
        {
            _gameNeedsUpdate = false;
            AvailablePredownload = null;
            if (!IsGameRunning && !IsGameLaunching) UpdateLaunchButtonState();
        }

        _checkedGame = game;
        _nextGameUpdateCheck = DateTimeOffset.UtcNow.AddMinutes(10);
        _gameUpdateCheck = game is null ? Task.CompletedTask : CheckReleasedVersionAsync(game);
        return _gameUpdateCheck;
    }

    private async Task CheckReleasedVersionAsync(InstalledGame game)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_gameMonitoringCts.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            var client = App.GetService<SophonBuildClient>();
            var (release, predownload) = await client.GetBranchVersionsAsync(game.Scheme, timeout.Token);
            if (!ReferenceEquals(_checkedGame, game)) return;

            _gameNeedsUpdate = release > game.Version;
            if (!IsGameRunning && !IsGameLaunching) UpdateLaunchButtonState();

            if (release != game.Version || predownload is null || predownload <= release)
            {
                AvailablePredownload = null;
                return;
            }

            if (predownload != AvailablePredownload) AvailablePredownload = null;
            _ = CheckPredownloadCacheAsync(game, predownload);
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_checkedGame, game)) return;
            AvailablePredownload = null;
            _nextGameUpdateCheck = DateTimeOffset.UtcNow.AddMinutes(1);
            DebugLog.Info("MainViewModel.Game", $"Game update check failed: {ex.Message}");
        }
    }

    private async Task CheckPredownloadCacheAsync(InstalledGame game, Version target)
    {
        // Checking cached chunks can take time on a slow drive. Keep it off the launch path.
        int check = ++_predownloadCacheCheck;
        bool finished = await Task.Run(() => GameUpdateService.IsPredownloadFinished(game.Directory, out var status) &&
            SophonBuildClient.ParseGameVersion(status?.Tag) == target);
        if (check == _predownloadCacheCheck && ReferenceEquals(_checkedGame, game))
            AvailablePredownload = finished ? null : target;
    }

    private async Task RefreshHomeActionsAsync()
    {
        await RefreshGameUpdateAsync();
        if (_checkedGame is { } game && AvailablePredownload is { } target)
            await CheckPredownloadCacheAsync(game, target);
    }

    [RelayCommand]
    private async Task HomePredownloadAsync()
    {
        var game = _checkedGame;
        var target = AvailablePredownload;
        if (!ShowPredownloadButton || game is null) return;

        await RefreshHomeActionsAsync();
        if (game != _checkedGame || target != AvailablePredownload || !ShowPredownloadButton) return;
        if (game != ReadInstalledGame())
        {
            _ = RefreshGameUpdateAsync();
            return;
        }
        OpenHomeGameWindow(game, GameUpdateOperationKind.Predownload);
    }

    private async Task<bool> TryOpenHomeGameUpdateAsync()
    {
        bool wasUpdate = _gameNeedsUpdate;
        Task check = RefreshGameUpdateAsync();
        if (!check.IsCompleted)
        {
            var installation = _checkedGame;
            await check;
            // Another launcher may have updated the files while the release request was in flight.
            _ = RefreshGameUpdateAsync();
            if (!ReferenceEquals(installation, _checkedGame)) return true;
        }
        if (IsGameLaunching || IsGameRunning) return true;
        if (!_gameNeedsUpdate || _checkedGame is null) return wasUpdate;

        OpenHomeGameWindow(_checkedGame, GameUpdateOperationKind.Update);
        return true;
    }

    private void OpenHomeGameWindow(InstalledGame game, GameUpdateOperationKind kind)
    {
        string path = game.Directory;
        var windows = kind == GameUpdateOperationKind.Predownload ? _homePredownloadWindows : _homeUpdateWindows;
        if (!windows.TryGetValue(path, out var window))
        {
            window = new GameUpdateWindow(path, kind, autoStart: true);
            windows.Add(path, window);
            var target = AvailablePredownload;
            window.OperationCompleted += (_, _) =>
            {
                if (kind == GameUpdateOperationKind.Predownload && game == _checkedGame && target == AvailablePredownload)
                {
                    _predownloadCacheCheck++;
                    AvailablePredownload = null;
                }
                _ = RefreshHomeActionsAsync();
            };
            window.Closed += (_, _) =>
            {
                windows.Remove(path);
                _ = RefreshHomeActionsAsync();
            };
        }
        window.Activate();
    }
}
