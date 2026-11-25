/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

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
    private Task _gameUpdateCheck = Task.CompletedTask;
    private DateTimeOffset? _nextGameUpdateCheck;
    private readonly Dictionary<string, GameUpdateWindow> _homeUpdateWindows = new(StringComparer.OrdinalIgnoreCase);

    private InstalledGame? ReadInstalledGame()
    {
        string path = _gameLauncherService.GetGamePath();
        if (!Directory.Exists(path)) return null;

        var configuration = App.GetService<GameServerConfigurationService>();
        var scheme = configuration.TryDetectCurrentScheme(path);
        return scheme is not null && Version.TryParse(configuration.TryGetGameVersion(path), out var version)
            ? new InstalledGame(path, scheme, version)
            : null;
    }

    public Task RefreshGameUpdateAsync()
    {
        InstalledGame? game;
        try
        {
            game = ReadInstalledGame();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DebugLog.Info("MainViewModel.Game", $"Cannot read installed game version: {ex.Message}");
            game = null;
        }

        if (game == _checkedGame && DateTimeOffset.UtcNow < _nextGameUpdateCheck)
        {
            return _gameUpdateCheck;
        }

        if (game != _checkedGame)
        {
            _gameNeedsUpdate = false;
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
            var release = await client.GetBranchPayloadAsync(game.Scheme, isPreDownload: false, timeout.Token);
            if (!ReferenceEquals(_checkedGame, game)) return;

            if (!Version.TryParse(release.Tag, out var latest))
            {
                throw new InvalidDataException($"Invalid game release version: {release.Tag}");
            }

            // Missing version components in config.ini and the release tag both mean zero.
            static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
            _gameNeedsUpdate = Normalize(latest) > Normalize(game.Version);
            if (!IsGameRunning && !IsGameLaunching) UpdateLaunchButtonState();
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_checkedGame, game)) return;
            _nextGameUpdateCheck = DateTimeOffset.UtcNow.AddMinutes(1);
            DebugLog.Info("MainViewModel.Game", $"Game update check failed: {ex.Message}");
        }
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

        string path = _checkedGame.Directory;
        if (!_homeUpdateWindows.TryGetValue(path, out var window))
        {
            window = new GameUpdateWindow(path, GameUpdateOperationKind.Update, autoStart: true);
            _homeUpdateWindows.Add(path, window);
            window.UpdateCompleted += (_, _) => _ = RefreshGameUpdateAsync();
            window.Closed += (_, _) =>
            {
                _homeUpdateWindows.Remove(path);
                _ = RefreshGameUpdateAsync();
            };
        }
        window.Activate();
        return true;
    }
}
