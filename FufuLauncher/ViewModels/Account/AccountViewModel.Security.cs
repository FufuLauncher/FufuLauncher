/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using FufuLauncher.Constants;
using FufuLauncher.Helpers;
using FufuLauncher.Messages;
using FufuLauncher.Services;
using FufuLauncher.Views;
using Windows.ApplicationModel.DataTransfer;

namespace FufuLauncher.ViewModels;

public partial class AccountViewModel
{
    [RelayCommand]
    private void NavigateToGacha() => _navigationService.NavigateTo(typeof(GachaViewModel).FullName!);

    private async Task LockAccountAsync() =>
        await OpenSecurityWindowInternalAsync(
            isOversea => isOversea ? ApiEndpoints.AccountSecurityOsUrl : ApiEndpoints.AccountLockUrl,
            "Account_OpeningFreezePage".GetLocalized());

    private async Task CopyCookieAsync()
    {
        try
        {
            var activeId = _accountManager.ActiveAccountId;
            if (activeId == null)
            {
                RunOnUIThread(() =>
                {
                    StatusMessage = "Account_NoLoginInfo".GetLocalized();
                    WeakReferenceMessenger.Default.Send(new NotificationMessage("Common_CopyFailed".GetLocalized(),
                        "Account_NoLoginInfo".GetLocalized(),
                        NotificationType.Error));
                });
                return;
            }

            var cookies = await _accountManager.LoadCookiesAsync(activeId);
            if (cookies == null || cookies.Count == 0)
            {
                RunOnUIThread(() =>
                {
                    StatusMessage = "Account_NoValidCookie".GetLocalized();
                    WeakReferenceMessenger.Default.Send(new NotificationMessage("Common_CopyFailed".GetLocalized(),
                        "Account_NoValidCookie".GetLocalized(),
                        NotificationType.Error));
                });
                return;
            }

            string cookieString = string.Join("; ", cookies.Select(kv => $"{kv.Key}={kv.Value}"));

            RunOnUIThread(() =>
            {
                var dataPackage = new DataPackage();
                dataPackage.SetText(cookieString);
                Clipboard.SetContent(dataPackage);
                StatusMessage = "Account_CookieCopied".GetLocalized();
                WeakReferenceMessenger.Default.Send(new NotificationMessage("Common_CopySuccess".GetLocalized(),
                    "Account_CookieCopySuccessDetail".GetLocalized(),
                    NotificationType.Success));
            });
        }
        catch (Exception ex)
        {
            RunOnUIThread(() =>
            {
                StatusMessage = string.Format("Common_CopyFailed_Format".GetLocalized(), ex.Message);
                WeakReferenceMessenger.Default.Send(new NotificationMessage("Common_CopyFailed".GetLocalized(),
                    ex.Message,
                    NotificationType.Error));
            });
        }
    }

    private async Task RefreshCookieAsync()
    {
        var activeId = _accountManager.ActiveAccountId;
        RunOnUIThread(() => StatusMessage = "Account_RefreshingCookie".GetLocalized());
        var status = await _accountManager.RefreshActiveCookiesAsync();
        RunOnUIThread(() =>
        {
            if (_accountManager.ActiveAccountId == activeId)
                StatusMessage = status;
        });
    }

    private async Task OpenSecurityCenterAsync() =>
        await OpenSecurityWindowInternalAsync(
            isOversea => isOversea ? ApiEndpoints.AccountSecurityOsUrl : ApiEndpoints.AccountSecurityUrl,
            "Account_OpeningSecurityCenter".GetLocalized());

    private async Task OpenSecurityWindowInternalAsync(Func<bool, string> resolveUrl, string loadingMsg)
    {
        try
        {
            RunOnUIThread(() => StatusMessage = loadingMsg);
            var active = _accountManager.GetActiveAccountEntry();
            if (active == null) return;

            string activeId = active.Id;
            bool isOversea = active.ServerType == "os";
            string url = resolveUrl(isOversea);

            var cookies = await _accountManager.LoadCookiesAsync(activeId);
            if (cookies == null || cookies.Count == 0) return;
            if (!string.Equals(_accountManager.ActiveAccountId, activeId, StringComparison.Ordinal)) return;

            string cookieString = string.Join("; ", cookies.Select(kv => $"{kv.Key}={kv.Value}"));

            RunOnUIThread(() =>
            {
                if (_accountManager.ActiveAccountId != activeId) return;
                var window = new SecurityWebWindow(cookieString, url, isOversea);
                window.Activate();
                StatusMessage = "Common_Opened".GetLocalized();
            });
        }
        catch (Exception ex)
        {
            RunOnUIThread(() =>
                StatusMessage = string.Format("Common_OperationFailed_Format".GetLocalized(), ex.Message));
        }
    }
}
