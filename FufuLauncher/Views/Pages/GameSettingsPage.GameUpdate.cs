/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using FufuLauncher.Helpers;
using FufuLauncher.Models.GameServer;
using FufuLauncher.Services.GameServer;
using FufuLauncher.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FufuLauncher.Views;

public sealed partial class GameSettingsPage
{
    #region 下载、预下载与版本信息

    private void PreDownloadGame_Click(object sender, RoutedEventArgs e)
    {
        string? gameDir = GetGameDirectory();
        if (gameDir is null)
        {
            _ = ShowError("Err_GamePathNotFound".GetLocalized());
            return;
        }

        var newWindow = new GameUpdateWindow(gameDir, GameUpdateOperationKind.Predownload);
        newWindow.OperationCompleted += (_, _) => RefreshAfterDownload(gameDir);
        newWindow.Activate();
    }

    private void UpdateGame_Click(object sender, RoutedEventArgs e)
    {
        string? gameDir = GetGameDirectory();
        if (gameDir is null)
        {
            _ = ShowError("Err_GamePathNotFound".GetLocalized());
            return;
        }

        var newWindow = new GameUpdateWindow(gameDir, GameUpdateOperationKind.Update);
        newWindow.OperationCompleted += (_, _) => RefreshAfterDownload(gameDir);
        newWindow.Activate();
    }

    private int _updateStateCheck;

    private void RefreshAfterDownload(string gameDir)
    {
        if (gameDir != GetGameDirectory()) return;
        _updateStateCheck++;
        PredownloadFinishedBadge.Visibility = Visibility.Collapsed;
        _ = LoadGameInfoAsync(gameDir);
        _ = App.GetService<MainViewModel>().RefreshGameUpdateAsync(forceVersionCheck: true);
    }

    private async Task RefreshUpdateStateAsync()
    {
        int check = ++_updateStateCheck;
        PredownloadFinishedBadge.Visibility = Visibility.Collapsed;
        string? gameDir = GetGameDirectory();
        if (gameDir is null) return;

        try
        {
            var configuration = App.GetService<GameServerConfigurationService>();
            var scheme = configuration.TryDetectCurrentScheme(gameDir)
                ?? throw new InvalidOperationException("AdvancedServerSwitch_UnknownCurrent".GetLocalized());
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var (release, predownload) = await App.GetService<SophonBuildClient>()
                .GetBranchVersionsAsync(scheme, timeout.Token);
            if (check != _updateStateCheck || gameDir != GetGameDirectory()) return;

            LatestVersionText.Text = release.ToString(3);
            PreDownloadText.Text = predownload is null
                ? "NotAvailableGeneric".GetLocalized()
                : string.Format("Msg_HasVersion_Format".GetLocalized(), predownload.ToString(3));
            if (predownload is null || predownload <= release) return;

            var service = App.GetService<GameUpdateService>();
            bool finished = await Task.Run(() => service.IsPredownloadFinishedAsync(gameDir, scheme, predownload));
            if (check == _updateStateCheck && gameDir == GetGameDirectory() && finished)
                PredownloadFinishedBadge.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            DebugLog.Info(nameof(GameSettingsPage), $"Cannot refresh game versions ({ex.GetType().Name}).");
            if (check != _updateStateCheck || gameDir != GetGameDirectory()) return;
            LatestVersionText.Text = PreDownloadText.Text = "FetchFailedShort".GetLocalized();
        }
    }

    private async void ClearPredownload_Click(object sender, RoutedEventArgs e)
    {
        string? gameDir = GetGameDirectory();
        if (gameDir is null || App.GetService<GameServerConfigurationService>().TryDetectCurrentScheme(gameDir) is null)
        {
            await ShowError("Err_GamePathNotFound".GetLocalized());
            return;
        }

        ClearPredownloadButton.IsEnabled = false;
        try
        {
            using var lease = await GameServerOperation.EnterAsync(gameDir, CancellationToken.None,
                requireClosed: false, access: GameDirectoryAccess.ChunkCache);
            var caches = await Task.Run(() => GameChunkCache.InspectGame(gameDir));
            if (XamlRoot is null || gameDir != GetGameDirectory()) return;
            if (caches.Count == 0)
            {
                RefreshAfterDownload(gameDir);
                await ShowClearResultAsync("GameUpdate_CacheEmpty".GetLocalized());
                return;
            }

            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "GameUpdate_ClearPredownload".GetLocalized(),
                Content = string.Format("GameUpdate_ClearConfirm".GetLocalized(), caches.Values.Sum(files => files.Count),
                    GameUpdateService.ToSizeString(caches.Values.SelectMany(files => files).Sum(file => file.Size)))
                    + Environment.NewLine + string.Join(Environment.NewLine, caches.Keys),
                PrimaryButtonText = "Clear".GetLocalized(),
                CloseButtonText = "CancelBtn".GetLocalized(),
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || gameDir != GetGameDirectory()) return;

            int skipped = await Task.Run(() => caches.Sum(cache => GameChunkCache.Clear(cache.Key, cache.Value)));
            RefreshAfterDownload(gameDir);
            await ShowClearResultAsync(skipped == 0 ? "GameUpdate_CacheCleared".GetLocalized()
                : string.Format("GameUpdate_ClearSkipped".GetLocalized(), skipped));
        }
        catch (Exception ex)
        {
            if (XamlRoot != null) await ShowError(ex.Message);
        }
        finally
        {
            ClearPredownloadButton.IsEnabled = true;
        }
    }

    private async Task ShowClearResultAsync(string message)
    {
        if (XamlRoot is null) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "GameUpdate_ClearPredownload".GetLocalized(),
            Content = message,
            CloseButtonText = "OkBtn".GetLocalized()
        };
        await dialog.ShowAsync();
    }

    private void DownloadGame_Click(object sender, RoutedEventArgs e)
    {
        string? targetPath = _currentConfig?.GamePath;

        if (string.IsNullOrWhiteSpace(targetPath))
        {
            targetPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Genshin Game");
        }

        if (!Directory.Exists(targetPath))
        {
            try
            {
                Directory.CreateDirectory(targetPath);
            }
            catch (Exception ex)
            {
                var dialog = new ContentDialog
                {
                    Title = "Title_PathError".GetLocalized(),
                    Content = string.Format("Err_CannotCreateGameDir_Format".GetLocalized(), targetPath, ex.Message),
                    CloseButtonText = "OkBtn".GetLocalized(),
                    XamlRoot = XamlRoot
                };
                _ = dialog.ShowAsync();
                return;
            }
        }

        var downloadWindow = new DownloadWindow(targetPath);
        downloadWindow.Activate();
    }

    #endregion
}
