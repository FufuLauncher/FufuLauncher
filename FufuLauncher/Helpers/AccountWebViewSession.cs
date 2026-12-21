/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using Microsoft.Web.WebView2.Core;

namespace FufuLauncher.Helpers;

internal sealed class AccountWebViewSession
{
    private readonly string _profileName = $"Account_{Guid.NewGuid():N}";

    public async Task<(CoreWebView2Environment Environment, CoreWebView2ControllerOptions Options)> CreateAsync()
    {
        var environment = await CoreWebView2Environment.CreateAsync();
        var options = environment.CreateCoreWebView2ControllerOptions();
        // Even two concurrently open InPrivate windows must have distinct profiles.
        options.ProfileName = _profileName;
        options.IsInPrivateModeEnabled = true;
        return (environment, options);
    }

    public void DeleteProfile(CoreWebView2? webView)
    {
        try
        {
            // InPrivate still creates a profile directory. Only remove this window's own profile.
            var profile = webView?.Profile;
            if (profile?.IsInPrivateModeEnabled == true &&
                string.Equals(profile.ProfileName, _profileName, StringComparison.OrdinalIgnoreCase))
                profile.Delete();
        }
        catch (Exception ex)
        {
            DebugLog.Warn(nameof(AccountWebViewSession), $"Profile cleanup failed: {ex.Message}");
        }
    }
}
