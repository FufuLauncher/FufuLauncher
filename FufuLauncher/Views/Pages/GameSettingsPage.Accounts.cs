/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using FufuLauncher.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using File = System.IO.File;

namespace FufuLauncher.Views;

public sealed partial class GameSettingsPage
{
    #region 账号管理（多账号切换）

    private string OsAccountsFilePath =>
        Path.Combine(Path.GetDirectoryName(_accountsFilePath) ?? AppPaths.DataDir, "game_accounts_os.json");

    private async Task LoadAccountsAsync()
    {
        try
        {
            var accounts = await LoadAccountsFromFileAsync();
            DispatcherQueue.TryEnqueue(() => AccountsListView.ItemsSource = accounts);
        }
        catch (Exception ex)
        {
            DebugLog.Info("GameSettingsPage.Accounts", $"[LoadAccountsAsync] Failed: {ex.Message}");
            DispatcherQueue.TryEnqueue(() => AccountsListView.ItemsSource = new List<GameAccountData>());
        }
    }

    private const string CnRegistrySubKey = @"Software\miHoYo\原神";
    private const string CnRegistryValue = "MIHOYOSDK_ADL_PROD_CN_h3123967166";
    private const string OsRegistrySubKey = @"Software\miHoYo\Genshin Impact";
    private const string OsRegistryValue = "MIHOYOSDK_ADL_PROD_OVERSEA_h1158948810";

    private static (string SubKey, string ValueName, string ServerType) GetRegistryTarget(string? serverType) =>
        string.Equals(serverType, "os", StringComparison.OrdinalIgnoreCase)
            ? (OsRegistrySubKey, OsRegistryValue, "os")
            : (CnRegistrySubKey, CnRegistryValue, "cn");

    private async Task<(byte[]? SdkData, string ServerType)> ReadCurrentGameSdkDataAsync()
    {
        string? configuredServer = null;
        try
        {
            var savedServer = await _localSettingsService.ReadSettingAsync("ServerType");
            var raw = savedServer?.ToString()?.Trim();
            if (!string.IsNullOrEmpty(raw))
                configuredServer = raw;
        }
        catch
        {
        }

        bool preferOs = string.Equals(configuredServer, "OS", StringComparison.OrdinalIgnoreCase);
        bool hasExplicitServer = !string.IsNullOrEmpty(configuredServer);

        var targets = hasExplicitServer
            ? (preferOs
                ? new[] { (OsRegistrySubKey, OsRegistryValue, "os") }
                : new[] { (CnRegistrySubKey, CnRegistryValue, "cn") })
            : new[] { (CnRegistrySubKey, CnRegistryValue, "cn"), (OsRegistrySubKey, OsRegistryValue, "os") };

        bool anyKeyOpened = false;
        foreach (var (subKey, valueName, serverType) in targets)
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(subKey);
            if (key == null) continue;
            anyKeyOpened = true;
            if (key.GetValue(valueName) is byte[] sdkData)
                return (sdkData, serverType);
        }

        return (null, anyKeyOpened ? (preferOs ? "os" : "cn") : string.Empty);
    }

    private async void AddAccount_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var (sdkData, detectedServerType) = await ReadCurrentGameSdkDataAsync();
            if (string.IsNullOrEmpty(detectedServerType))
            {
                await ShowError("Err_CannotAccessRegistry".GetLocalized());
                return;
            }

            if (sdkData == null)
            {
                await ShowError("Err_NoLoggedInAccount".GetLocalized());
                return;
            }

            int nullIndex = Array.IndexOf(sdkData, (byte)0);
            int length = nullIndex >= 0 ? nullIndex : sdkData.Length;
            var sdkString = Encoding.UTF8.GetString(sdkData, 0, length);

            var accounts = await LoadAccountsFromFileAsync();
            if (accounts.Any(a => a.SdkData == sdkString &&
                                  string.Equals(a.ServerType, detectedServerType, StringComparison.OrdinalIgnoreCase)))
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

            accounts.Add(new GameAccountData
            {
                Id = Guid.NewGuid(),
                Name = accountName,
                SdkData = sdkString,
                ServerType = detectedServerType,
                LastUsed = DateTime.Now
            });

            await SaveAccountsToFileAsync(accounts);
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

            var (subKey, valueName, serverType) = GetRegistryTarget(account.ServerType);
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(subKey);
            if (key == null)
            {
                await ShowError("Err_CannotAccessRegistry".GetLocalized());
                return;
            }

            var sdkBytes = Encoding.UTF8.GetBytes(account.SdkData);
            var target = new byte[sdkBytes.Length + 1];
            Array.Copy(sdkBytes, target, sdkBytes.Length);
            target[sdkBytes.Length] = 0;

            key.SetValue(valueName, target, Microsoft.Win32.RegistryValueKind.Binary);

            await UpdateAccountLastUsedAsync(account.Id);
            await LoadAccountsAsync();

            var successDialog = new ContentDialog
            {
                Title = "Title_SwitchSuccess".GetLocalized(),
                Content = string.Format("Msg_SwitchedToAccount_Format".GetLocalized(), account.Name),
                PrimaryButtonText = "Btn_GotIt".GetLocalized(),
                XamlRoot = this.XamlRoot
            };
            await successDialog.ShowAsync();

            DebugLog.Info("GameSettingsPage.Accounts", $"[SwitchAccount_Click] Account switched ({serverType}): {account.Name}");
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

            var accounts = await LoadAccountsFromFileAsync();
            accounts.RemoveAll(a => a.Id == account.Id);
            await SaveAccountsToFileAsync(accounts);
            await LoadAccountsAsync();
        }
        catch (Exception ex)
        {
            await ShowError(string.Format("Err_DeleteFailed_Format".GetLocalized(), ex.Message));
        }
    }

    private async Task UpdateAccountLastUsedAsync(Guid id)
    {
        try
        {
            var accounts = await LoadAccountsFromFileAsync();
            var account = accounts.FirstOrDefault(a => a.Id == id);
            if (account != null)
            {
                account.LastUsed = DateTime.Now;
                await SaveAccountsToFileAsync(accounts);
            }
        }
        catch
        {
        }
    }

    private async Task<List<GameAccountData>> LoadAccountsFromFileAsync()
    {
        var merged = new List<GameAccountData>();
        var seenIds = new HashSet<Guid>();

        foreach (var (filePath, defaultServerType) in new[]
                 {
                     (_accountsFilePath, "cn"),
                     (OsAccountsFilePath, "os")
                 })
        {
            try
            {
                if (!File.Exists(filePath)) continue;
                var json = await File.ReadAllTextAsync(filePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json)) continue;

                var list = JsonSerializer.Deserialize<List<GameAccountData>>(json);
                if (list == null) continue;

                foreach (var account in list)
                {
                    if (string.IsNullOrWhiteSpace(account.ServerType))
                        account.ServerType = defaultServerType;
                    if (seenIds.Add(account.Id))
                        merged.Add(account);
                }
            }
            catch (Exception ex)
            {
                DebugLog.Info("GameSettingsPage.Accounts",
                    $"[LoadAccountsFromFileAsync] Failed reading {Path.GetFileName(filePath)}: {ex.Message}");
            }
        }

        return merged;
    }

    private async Task SaveAccountsToFileAsync(List<GameAccountData> accounts)
    {
        try
        {
            var dir = Path.GetDirectoryName(_accountsFilePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            var options = new JsonSerializerOptions { WriteIndented = true };

            var osAccounts = accounts
                .Where(a => string.Equals(a.ServerType, "os", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var cnAccounts = accounts
                .Where(a => !string.Equals(a.ServerType, "os", StringComparison.OrdinalIgnoreCase))
                .ToList();

            await File.WriteAllTextAsync(_accountsFilePath, JsonSerializer.Serialize(cnAccounts, options), Encoding.UTF8);

            if (osAccounts.Count > 0)
            {
                await File.WriteAllTextAsync(OsAccountsFilePath, JsonSerializer.Serialize(osAccounts, options), Encoding.UTF8);
            }
            else if (File.Exists(OsAccountsFilePath))
            {
                File.Delete(OsAccountsFilePath);
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("GameSettingsPage.Accounts", $"[SaveAccountsToFileAsync] Failed: {ex.Message}");
        }
    }

    #endregion
}