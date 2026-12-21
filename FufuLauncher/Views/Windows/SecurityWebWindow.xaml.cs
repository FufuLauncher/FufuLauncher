/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using Windows.Graphics;
using FufuLauncher.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace FufuLauncher.Views;

public sealed partial class SecurityWebWindow : Window
{
    private readonly AccountWebViewSession _session = new();
    private bool _closed;

    public SecurityWebWindow(string cookieString, string targetUrl, bool isOversea = false)
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        SystemBackdrop = new MicaBackdrop();
        AppWindow.Resize(new SizeInt32(1280, 720));

        Closed += (_, _) =>
        {
            _closed = true;
            _session.DeleteProfile(SecurityWebView.CoreWebView2);
            SecurityWebView.Close();
        };
        InitializeWebViewAsync(cookieString, targetUrl, isOversea);
    }

    private async void InitializeWebViewAsync(string cookieString, string targetUrl, bool isOversea)
    {
        try
        {
            var (environment, options) = await _session.CreateAsync();
            if (_closed) return;
            await SecurityWebView.EnsureCoreWebView2Async(environment, options);
            if (_closed) return;

            SetCookies(cookieString, isOversea);
            SecurityWebView.Source = new Uri(targetUrl);
        }
        catch (Exception ex)
        {
            if (_closed) return;
            DebugLog.Info("SecurityWebWindow", $"WebView initialization failed: {ex.GetType().Name}");
            Close();
        }
    }

    private void SetCookies(string cookieString, bool isOversea)
    {
        var cookieManager = SecurityWebView.CoreWebView2.CookieManager;
        var domains = isOversea
            ? ApiEndpoints.OverseaCookieDomains
            : [ApiEndpoints.MihoyoCookieDomain];
        var cookies = cookieString.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var domain in domains)
        {
            foreach (var cookieKV in cookies)
            {
                var parts = cookieKV.Split('=', 2);
                if (parts.Length == 2)
                {
                    var cookie = cookieManager.CreateCookie(parts[0], parts[1], domain, "/");
                    cookieManager.AddOrUpdateCookie(cookie);
                }
            }
        }
    }
}