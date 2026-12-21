/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Text;
using FufuLauncher.Helpers;
using Microsoft.Win32;

namespace FufuLauncher.Services;

internal static class GameAccountRegistry
{
    private static (string Path, string Value) Target(string server) => server switch
    {
        "cn" => (@"Software\miHoYo\原神", "MIHOYOSDK_ADL_PROD_CN_h3123967166"),
        "os" => (@"Software\miHoYo\Genshin Impact", "MIHOYOSDK_ADL_PROD_OVERSEA_h1158948810"),
        _ => throw new InvalidOperationException("AdvancedServerSwitch_UnknownCurrent".GetLocalized())
    };

    public static (string? Sdk, string Server) Read(string? configured, bool? installedOversea) =>
        Select(configured, installedOversea, server =>
        {
            var (path, value) = Target(server);
            using var key = Registry.CurrentUser.OpenSubKey(path);
            return (key != null, key?.GetValue(value) as byte[]);
        });

    internal static (string? Sdk, string Server) Select(string? configured, bool? installedOversea,
        Func<string, (bool Opened, byte[]? Data)> read)
    {
        var selected = configured?.Trim().ToLowerInvariant();
        if (selected is not ("cn" or "os"))
            selected = installedOversea switch { true => "os", false => "cn", null => null };

        string[] targets = selected != null ? [selected] : ["cn", "os"];
        (string? Sdk, string Server) result = (null, string.Empty);
        foreach (var server in targets)
        {
            var (opened, data) = read(server);
            if (!opened) continue;
            if (result.Sdk == null) result = (null, server);
            if (data is not { Length: > 0 } || data[0] == 0) continue;
            if (result.Sdk != null)
                throw new InvalidOperationException("AdvancedServerSwitch_UnknownCurrent".GetLocalized());

            int end = Array.IndexOf(data, (byte)0);
            result = (Encoding.UTF8.GetString(data, 0, end < 0 ? data.Length : end), server);
        }
        return result;
    }

    public static void Write(string server, string sdk)
    {
        var (path, value) = Target(server);
        using var key = Registry.CurrentUser.CreateSubKey(path)
            ?? throw new InvalidOperationException("Err_CannotAccessRegistry".GetLocalized());
        key.SetValue(value, Encoding.UTF8.GetBytes(sdk + '\0'), RegistryValueKind.Binary);
    }
}
