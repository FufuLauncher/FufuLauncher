/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using FufuLauncher.Helpers;
using FufuLauncher.Services;
using FufuLauncher.Services.GameServer;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FufuLauncher.Views;

public sealed partial class GameSettingsPage
{
    #region 账号管理（多账号切换）

    private async Task LoadAccountsAsync()
    {
        try
        {
            AccountsListView.ItemsSource = await _accountStore.LoadAsync();
        }
        catch (Exception ex)
        {
            DebugLog.Info("GameSettingsPage.Accounts", $"[LoadAccountsAsync] Failed: {ex.Message}");
            AccountsListView.ItemsSource = new List<GameAccountData>();
        }
    }

    private async void AddAccount_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var setting = await _localSettingsService.ReadSettingAsync("ServerType");
            var scheme = GetGameDirectory() is { } directory
                ? App.GetService<GameServerConfigurationService>().TryDetectCurrentScheme(directory)
                : null;
            var (sdkString, detectedServerType) = GameAccountRegistry.Read(setting?.ToString(), scheme?.IsOversea);
            if (string.IsNullOrEmpty(detectedServerType))
            {
                await ShowError("Err_CannotAccessRegistry".GetLocalized());
                return;
            }

            if (sdkString == null)
            {
                await ShowError("Err_NoLoggedInAccount".GetLocalized());
                return;
            }

            if (AccountsListView.ItemsSource is IEnumerable<GameAccountData> accounts &&
                accounts.Any(a => a.ServerType == detectedServerType && a.SdkData == sdkString))
            {
                await ShowError("Err_AccountAlreadySaved".GetLocalized());
                return;
            }

            var inputTextBox = new TextBox
            {
                PlaceholderText = "Placeholder_EnterAccountName".GetLocalized(),
                MaxLength = 20,
                VerticalAlignment = VerticalAlignment.Center
            };

            var dialog = new ContentDialog
            {
                Title = "Title_SaveNewAccount".GetLocalized(),
                Content = inputTextBox,
                PrimaryButtonText = "SaveBtn".GetLocalized(),
                CloseButtonText = "CancelBtn".GetLocalized(),
                XamlRoot = XamlRoot,
                DefaultButton = ContentDialogButton.Primary
            };

            var result = await dialog.ShowAsync();

            if (result != ContentDialogResult.Primary) return;

            string accountName = inputTextBox.Text.Trim();
            if (string.IsNullOrEmpty(accountName))
            {
                accountName = string.Format("Prefix_Account_Format".GetLocalized(),
                    DateTime.Now.ToString("MMdd_HHmmss"));
            }

            await _accountStore.AddAsync(new GameAccountData
            {
                Id = Guid.NewGuid(),
                Name = accountName,
                SdkData = sdkString,
                ServerType = detectedServerType,
                LastUsed = DateTime.Now
            });

            await LoadAccountsAsync();

            DebugLog.Info("GameSettingsPage.Accounts", $"[AddAccount_Click] Account saved ({detectedServerType}): {accountName}");
        }
        catch (Exception ex)
        {
            await ShowError(string.Format("Err_SaveFailed_Format".GetLocalized(), ex.Message));
        }
    }

    private async void RefreshAccounts_Click(object sender, RoutedEventArgs e) => await LoadAccountsAsync();

    private static bool IsGameProcessRunning()
    {
        foreach (var name in new[] { "GenshinImpact", "YuanShen" })
        {
            var procs = System.Diagnostics.Process.GetProcessesByName(name);
            bool running = procs.Length > 0;
            foreach (var p in procs) p.Dispose();
            if (running) return true;
        }

        return false;
    }

    private async void SwitchAccount_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if ((sender as Button)?.Tag is not GameAccountData account) return;

            if (IsGameProcessRunning())
            {
                await ShowError(string.Format("Err_SwitchFailed_Format".GetLocalized(),
                    "AdvancedServerSwitch_Warning".GetLocalized()));
                return;
            }

            GameAccountRegistry.Write(account.ServerType, account.SdkData);

            try
            {
                await _accountStore.UpdateAsync(account, row => row.LastUsed = DateTime.Now);
            }
            catch (Exception ex)
            {
                DebugLog.Warn("GameSettingsPage.Accounts", $"Failed to update last used time: {ex.Message}");
            }
            await LoadAccountsAsync();

            var successDialog = new ContentDialog
            {
                Title = "Title_SwitchSuccess".GetLocalized(),
                Content = string.Format("Msg_SwitchedToAccount_Format".GetLocalized(), account.Name),
                PrimaryButtonText = "Btn_GotIt".GetLocalized(),
                XamlRoot = this.XamlRoot
            };
            await successDialog.ShowAsync();

            DebugLog.Info("GameSettingsPage.Accounts", $"[SwitchAccount_Click] Account switched ({account.ServerType}): {account.Name}");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            await ShowError("Err_CannotAccessRegistry".GetLocalized());
        }
        catch (Exception ex)
        {
            await ShowError(string.Format("Err_SwitchFailed_Format".GetLocalized(), ex.Message));
        }
    }

    private async void DeleteAccount_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if ((sender as Button)?.Tag is not GameAccountData account) return;

            var dialog = new ContentDialog
            {
                Title = "Title_ConfirmDelete".GetLocalized(),
                Content = string.Format("Msg_DeleteAccountConfirm_Format".GetLocalized(), account.Name),
                PrimaryButtonText = "DeleteLabel".GetLocalized(),
                CloseButtonText = "CancelBtn".GetLocalized(),
                XamlRoot = this.XamlRoot
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            await _accountStore.DeleteAsync(account);
            await LoadAccountsAsync();
        }
        catch (Exception ex)
        {
            await ShowError(string.Format("Err_DeleteFailed_Format".GetLocalized(), ex.Message));
        }
    }

    #endregion
}