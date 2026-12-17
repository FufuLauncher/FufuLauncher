/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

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
    private HomePredownloadOffer? _predownloadOffer;
    private Task _gameUpdateCheck = Task.CompletedTask;
    private DateTimeOffset? _nextGameUpdateCheck;
    private readonly Dictionary<string, GameUpdateWindow> _homeUpdateWindows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, GameUpdateWindow> _homePredownloadWindows = new(StringComparer.OrdinalIgnoreCase);

    public bool ShowPredownloadButton => _predownloadOffer?.NeedsDownload == true && !IsGameLaunching && !IsGameRunning;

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

    private async Task RefreshPredownloadAfterAsync(Task versionCheck)
    {
        await versionCheck;
        if (!ReferenceEquals(versionCheck, _gameUpdateCheck) || _predownloadOffer is not { } offer) return;

        await offer.RefreshCacheAsync();
        if (_predownloadOffer == offer) OnPropertyChanged(nameof(ShowPredownloadButton));
    }

    public Task RefreshGameUpdateAsync(bool forceVersionCheck = false, bool waitForPredownloadCache = true)
    {
        var game = ReadInstalledGame();
        if (!forceVersionCheck && game == _checkedGame && DateTimeOffset.UtcNow < _nextGameUpdateCheck)
        {
            return waitForPredownloadCache ? RefreshPredownloadAfterAsync(_gameUpdateCheck) : _gameUpdateCheck;
        }

        if (game != _checkedGame)
        {
            _gameNeedsUpdate = false;
            SetPredownloadOffer(null);
            if (!IsGameRunning && !IsGameLaunching) UpdateLaunchButtonState();
        }

        _checkedGame = game;
        _nextGameUpdateCheck = DateTimeOffset.UtcNow.AddMinutes(10);
        _gameUpdateCheck = game is null ? Task.CompletedTask : CheckReleasedVersionAsync(game);
        // A new version check also refreshes the icon, even if the launch command only waits for versions.
        Task refresh = RefreshPredownloadAfterAsync(_gameUpdateCheck);
        return waitForPredownloadCache ? refresh : _gameUpdateCheck;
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
                SetPredownloadOffer(null);
                return;
            }

            if (_predownloadOffer?.Target != predownload)
            {
                var updates = App.GetService<GameUpdateService>();
                SetPredownloadOffer(new HomePredownloadOffer(predownload, () =>
                    updates.IsPredownloadFinishedAsync(game.Directory, game.Scheme, predownload, _gameMonitoringCts.Token)));
            }
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_checkedGame, game)) return;
            SetPredownloadOffer(null);
            _nextGameUpdateCheck = DateTimeOffset.UtcNow.AddMinutes(1);
            DebugLog.Info("MainViewModel.Game", $"Game update check failed: {ex.Message}");
        }
    }

    private void SetPredownloadOffer(HomePredownloadOffer? offer)
    {
        if (_predownloadOffer == offer) return;
        _predownloadOffer = offer;
        OnPropertyChanged(nameof(ShowPredownloadButton));
    }

    [RelayCommand]
    private async Task HomePredownloadAsync()
    {
        var game = _checkedGame;
        var offer = _predownloadOffer;
        if (!ShowPredownloadButton || game is null) return;

        await RefreshGameUpdateAsync();
        if (game != _checkedGame || offer != _predownloadOffer || !ShowPredownloadButton) return;
        if (game != ReadInstalledGame())
        {
            _ = RefreshGameUpdateAsync();
            return;
        }
        OpenHomeGameWindow(game, GameUpdateOperationKind.Predownload);
    }

    private async Task<bool> TryOpenHomeGameUpdateAsync(InstalledGame? updateSelection)
    {
        Task check = RefreshGameUpdateAsync(waitForPredownloadCache: false);
        if (!check.IsCompleted)
        {
            var installation = _checkedGame;
            await check;
            if (!ReferenceEquals(installation, _checkedGame)) return true;
            if (installation != ReadInstalledGame())
            {
                _ = RefreshGameUpdateAsync();
                return true;
            }
        }
        if (IsGameLaunching || IsGameRunning) return true;
        if (updateSelection is not null && updateSelection != _checkedGame) return true;
        if (!_gameNeedsUpdate || _checkedGame is null) return updateSelection is not null;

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
            var offer = _predownloadOffer;
            window.OperationCompleted += (sender, result) =>
            {
                if (kind == GameUpdateOperationKind.Predownload && offer is not null && offer == _predownloadOffer)
                {
                    if (result == GameUpdateResult.NothingToDo)
                        SetPredownloadOffer(null);
                    else
                    {
                        offer.MarkComplete();
                        OnPropertyChanged(nameof(ShowPredownloadButton));
                    }
                }
                // The window fetches its own target, which may have changed since Home's last check.
                // A predownload with nothing to fetch stays dismissed until the next scheduled version check.
                bool refreshVersions = kind == GameUpdateOperationKind.Update || result == GameUpdateResult.Completed;
                _ = RefreshGameUpdateAsync(forceVersionCheck: refreshVersions &&
                    string.Equals(path, _checkedGame?.Directory, StringComparison.OrdinalIgnoreCase));
            };
            window.Closed += (_, _) =>
            {
                windows.Remove(path);
                _ = RefreshGameUpdateAsync();
            };
        }
        window.Activate();
    }
}
