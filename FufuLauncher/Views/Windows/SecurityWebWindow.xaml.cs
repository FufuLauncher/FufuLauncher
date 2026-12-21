/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using Windows.Graphics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace FufuLauncher.Views;

public sealed partial class SecurityWebWindow : Window
{
    private readonly string _cookieString;
    private readonly string _targetUrl;
    private readonly bool _isOversea;

    public SecurityWebWindow(string cookieString, string targetUrl, bool isOversea = false)
    {
        _cookieString = cookieString;
        _targetUrl = targetUrl;
        _isOversea = isOversea;
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        SystemBackdrop = new MicaBackdrop();
        AppWindow.Resize(new SizeInt32(1280, 720));

        InitializeWebViewAsync();
    }

    private async void InitializeWebViewAsync()
    {
        await SecurityWebView.EnsureCoreWebView2Async();

        var cookieManager = SecurityWebView.CoreWebView2.CookieManager;
        var domains = _isOversea
            ? ApiEndpoints.OverseaCookieDomains
            : [ApiEndpoints.MihoyoCookieDomain];
        var cookies = _cookieString.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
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

        SecurityWebView.Source = new Uri(_targetUrl);
    }
}