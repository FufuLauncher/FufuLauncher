/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace FufuLauncher.Models;

public class AccountEntry
{
    public string Id
    {
        get;
        set;
    }

    public string Stuid
    {
        get;
        set;
    }

    private string? _serverType;

    public string ServerType
    {
        get => string.IsNullOrWhiteSpace(_serverType)
            ? (Id?.StartsWith("os_", StringComparison.OrdinalIgnoreCase) == true ? "os" : "cn")
            : _serverType;
        set => _serverType = value?.Trim().ToLowerInvariant();
    }

    public string CookieFilePath
    {
        get;
        set;
    }

    public string Nickname
    {
        get;
        set;
    }

    public string AvatarUrl
    {
        get;
        set;
    }

    public string? AvatarPendantUrl
    {
        get;
        set;
    }

    public string GameUid
    {
        get;
        set;
    }


    public string GameRegion
    {
        get;
        set;
    } = "";

    public List<FufuLauncher.Contracts.Services.GameRoleInfo>? GameRoles
    {
        get;
        set;
    }

    public DateTime LastLoginTime
    {
        get;
        set;
    }


    public int CookieVersion
    {
        get;
        set;
    } = 0;


    public DateTime UpdatedAt
    {
        get;
        set;
    }
}