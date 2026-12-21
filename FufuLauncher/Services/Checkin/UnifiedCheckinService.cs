/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Diagnostics;
using System.Text.Json;
using FufuLauncher.Contracts.Services;
using FufuLauncher.Helpers;
using FufuLauncher.Models;
using MihoyoBBS;
using AccountServerType = FufuLauncher.Models.MiHoYo.Identity.ServerType;

namespace FufuLauncher.Services;

public class UnifiedCheckinService : IUnifiedCheckinService
{
    private readonly ILocalSettingsService _localSettingsService;
    private readonly IHoyoverseCheckinService _gameCheckinService;
    private readonly ICommunityCheckinService _communityCheckinService;
    private readonly ICloudGameCheckinService _cloudGameCheckinService;
    private readonly AccountManager _accountManager;
    private readonly IHoyolabRoleResolverService _hoyolabRoleResolverService;
    private readonly MiyousheGameCheckinService _miyousheGameCheckinService;
    private readonly SemaphoreSlim _executionGate = new(1);

    public UnifiedCheckinService(
        ILocalSettingsService localSettingsService,
        IHoyoverseCheckinService gameCheckinService,
        ICommunityCheckinService communityCheckinService,
        ICloudGameCheckinService cloudGameCheckinService,
        AccountManager accountManager,
        IHoyolabRoleResolverService hoyolabRoleResolverService,
        MiyousheGameCheckinService miyousheGameCheckinService)
    {
        _localSettingsService = localSettingsService;
        _gameCheckinService = gameCheckinService;
        _communityCheckinService = communityCheckinService;
        _cloudGameCheckinService = cloudGameCheckinService;
        _accountManager = accountManager;
        _hoyolabRoleResolverService = hoyolabRoleResolverService;
        _miyousheGameCheckinService = miyousheGameCheckinService;
    }

    public async Task<UnifiedCheckinResult> ExecuteAllCheckinsAsync(IProgress<string>? progress = null)
    {
        await _executionGate.WaitAsync();
        try
        {
            return await ExecuteAllCoreAsync(progress);
        }
        finally
        {
            _executionGate.Release();
        }
    }

    private async Task<UnifiedCheckinResult> ExecuteAllCoreAsync(IProgress<string>? progress)
    {
        var result = new UnifiedCheckinResult();

        var store = new CheckinSettingsStore(_localSettingsService);
        var defaults = await store.LoadDefaultsAsync();
        var isBatchCheckinEnabled = await store.ReadBoolAsync("IsBatchCheckinEnabled", false);


        var allEntries = _accountManager.GetAllAccounts();
        var credentialsList = new List<AccountCredentials>();
        foreach (var entry in allEntries)
        {
            var cookies = await _accountManager.LoadCookiesAsync(entry.Id);
            if (cookies == null || cookies.Count == 0)
                continue;

            string cookieStr = string.Join("; ", cookies.Select(kv => $"{kv.Key}={kv.Value}"));


            string cloudTokenKey = $"CloudComboToken_{entry.Stuid}";
            var cloudTokenObj = await _localSettingsService.ReadSettingAsync(cloudTokenKey);
            string cloudComboToken = cloudTokenObj?.ToString() ?? "";

            credentialsList.Add(new AccountCredentials
            {
                Uid = entry.Stuid,
                Cookie = cookieStr,
                Stuid = entry.Stuid,
                Nickname = entry.Nickname ?? string.Format("Checkin_DefaultUser".GetLocalized(), entry.Stuid),
                ConfigPath = entry.Id,
                CloudComboToken = cloudComboToken
            });
        }

        if (credentialsList.Count == 0)
        {
            result.SummaryMessage = "Checkin_NoBoundAccount".GetLocalized();
            result.GameResult.Executed = true;
            return result;
        }

        var disabledUids = await LoadDisabledUidsAsync();
        List<AccountCredentials> activeAccounts;
        if (isBatchCheckinEnabled)
        {
            activeAccounts = CheckinSettingsStore.ApplyOrder(
                credentialsList.Where(a => !disabledUids.Contains(a.Uid)),
                await store.LoadOrderAsync(), a => a.ConfigPath);
        }
        else
        {
            var activeId = _accountManager.ActiveAccountId;
            activeAccounts = credentialsList.Where(a => a.ConfigPath == activeId).ToList();
        }

        if (activeAccounts.Count == 0)
        {
            result.SummaryMessage = isBatchCheckinEnabled
                ? "Checkin_AllDisabled".GetLocalized()
                : "Checkin_AccountNotFound".GetLocalized();
            result.GameResult.Message = result.SummaryMessage;
            result.GameResult.Executed = true;
            return result;
        }

        for (int i = 0; i < activeAccounts.Count; i++)
        {
            var account = activeAccounts[i];
            var options = isBatchCheckinEnabled
                ? await store.LoadAccountAsync(account.ConfigPath) ?? defaults
                : defaults;
            var accountResult = await ExecuteAccountCheckinsAsync(account, options, disabledUids, progress);
            MergeResult(result.GameResult, accountResult.GameResult);
            MergeResult(result.CommunityResult, accountResult.CommunityResult);
            MergeResult(result.CloudGameResult, accountResult.CloudGameResult);
            result.AccountResults.AddRange(accountResult.AccountResults);
            if (!string.IsNullOrEmpty(accountResult.GameSignDays))
            {
                result.GameSignDays = accountResult.GameSignDays;
                result.GameRewardItem = accountResult.GameRewardItem;
            }

            if (i < activeAccounts.Count - 1 && (accountResult.GameResult.Executed ||
                                                 accountResult.CommunityResult.Executed ||
                                                 accountResult.CloudGameResult.Executed))
                await Task.Delay(Random.Shared.Next(2000, 5000));
        }

        int successAccounts = result.AccountResults.Count(a => a.Items.Any(i => i.Success == true) &&
                                                               a.Items.All(i => i.Success != false));
        int failAccounts = result.AccountResults.Count(a => a.Items.Any(i => i.Success == false));
        bool anyExecuted = result.GameResult.Executed || result.CommunityResult.Executed ||
                           result.CloudGameResult.Executed;
        result.SummaryMessage = !anyExecuted
            ? "Checkin_NotEnabled".GetLocalized()
            : failAccounts == 0
                ? string.Format("Checkin_AllAccountsSuccess".GetLocalized(), successAccounts)
                : successAccounts > 0
                    ? string.Format("Checkin_PartialSuccess".GetLocalized(), successAccounts, failAccounts)
                    : string.Format("Checkin_AllFailed".GetLocalized(), failAccounts);
        DebugLog.Info("UnifiedCheckinService", $"[UnifiedCheckin] {result.SummaryMessage}");
        return result;
    }

    private static void MergeResult(CheckinTypeResult target, CheckinTypeResult source)
    {
        if (!source.Executed) return;
        target.Success = !target.Executed ? source.Success : target.Success && source.Success;
        target.Executed = true;
        target.SuccessCount += source.SuccessCount;
        target.FailCount += source.FailCount;
        target.SkippedCount += source.SkippedCount;
        target.Details.AddRange(source.Details);
        target.Message =
            string.Format("Checkin_SuccessFailCount".GetLocalized(), target.SuccessCount, target.FailCount);
    }

    private async Task<UnifiedCheckinResult> ExecuteAccountCheckinsAsync(AccountCredentials credentials,
        CheckinOptions options, HashSet<string> disabledUids, IProgress<string>? progress)
    {
        var result = new UnifiedCheckinResult();
        var activeAccounts = new List<AccountCredentials> { credentials };
        var gameEnabled = options.IsGameCheckinEnabled;
        var communityEnabled = options.IsCommunityCheckinEnabled;
        var cloudGameEnabled = options.IsCloudGameCheckinEnabled;
        var enabledGames = options.GetEnabledGames();
        void Report(string msg) => progress?.Report(msg);


        if (gameEnabled)
        {
            var gameSw = Stopwatch.StartNew();
            result.GameResult.Executed = true;
            try
            {
                foreach (var account in activeAccounts)
                {
                    Report($"[{account.Nickname}] {"Checkin_GameCheckinProgress".GetLocalized()}");
                    try
                    {
                        bool isOs = account.ConfigPath.StartsWith("os_");
                        string signResult;
                        bool success;
                        bool newlySigned = false;

                        if (isOs)
                        {
                            var rolesResult = await _hoyolabRoleResolverService.ResolveRolesAsync(account.Cookie);
                            if (!rolesResult.HasRoles && MiyousheCheckinGame.IsLoginExpired(rolesResult.RetCode))
                            {
                                var refreshedCookie = await RefreshCheckinCookieAsync(account);
                                if (!string.IsNullOrEmpty(refreshedCookie))
                                {
                                    rolesResult = await _hoyolabRoleResolverService.ResolveRolesAsync(refreshedCookie);
                                }
                            }

                            if (!rolesResult.HasRoles)
                            {
                                signResult = rolesResult.Message;
                                success = false;
                            }
                            else
                            {
                                var os = new HoyolabCheckinService();
                                await os.InitializeAsync(account.Cookie,
                                    rolesResult.Roles.Select(ToOsAccountItem).ToList());
                                var osSignResult = await os.SignAccountWithResultAsync(account.Cookie, disabledUids);
                                if (osSignResult.LoginExpired)
                                {
                                    int priorNewlySigned = osSignResult.NewlySignedCount;
                                    var priorFailedUids = new HashSet<string>(osSignResult.FailedUids, StringComparer.Ordinal);
                                    var refreshedCookie = await RefreshCheckinCookieAsync(account);
                                    if (!string.IsNullOrEmpty(refreshedCookie))
                                    {
                                        await os.InitializeAsync(refreshedCookie,
                                            rolesResult.Roles.Select(ToOsAccountItem).ToList());
                                        osSignResult = await os.SignAccountWithResultAsync(refreshedCookie, disabledUids);
                                        osSignResult.NewlySignedCount += priorNewlySigned;

                                        var missingFailedUids = priorFailedUids
                                            .Where(uid => !osSignResult.SucceededUids.Contains(uid) &&
                                                          !osSignResult.FailedUids.Contains(uid))
                                            .ToList();
                                        if (missingFailedUids.Count > 0)
                                        {
                                            osSignResult.FailCount += missingFailedUids.Count;
                                            osSignResult.Success = false;
                                            osSignResult.Message +=
                                                $"\nUID {string.Join(", ", missingFailedUids)}: " +
                                                "Checkin_GetInfoFailed".GetLocalized();
                                        }
                                    }
                                }
                                signResult = osSignResult.Message;
                                success = osSignResult.Success;
                                newlySigned = osSignResult.NewlySignedCount > 0;
                                result.GameSignDays = HoyolabCheckinService.LastSignDays.ToString();
                                result.GameRewardItem = HoyolabCheckinService.LastRewardItem;
                            }
                        }
                        else
                        {
                            var roleResults = await _miyousheGameCheckinService.ExecuteAsync(account, disabledUids,
                                () => RefreshCheckinCookieAsync(account), progress, enabledGames);
                            success = roleResults.All(r => r.Success != false);
                            if (!success) result.GameResult.FailCount++;
                            else if (roleResults.Any(r => r.NewlySigned)) result.GameResult.SuccessCount++;
                            else result.GameResult.SkippedCount++;
                            result.AccountResults.Add(new AccountCheckinDetail
                            {
                                Nickname = account.Nickname,
                                Items =
                                {
                                    ("Checkin_GameCheckin".GetLocalized(),
                                        success ? roleResults.Any(r => r.Success == true) ? true : null : false,
                                        MiyousheRoleCheckinResult.GetFailureSummary(roleResults))
                                }
                            });
                            var genshinResult =
                                roleResults.FirstOrDefault(r => r.GameBiz == "hk4e_cn" && r.Success == true);
                            if (genshinResult != null)
                            {
                                result.GameSignDays = genshinResult.SignDays.ToString();
                                result.GameRewardItem = genshinResult.RewardItem;
                            }

                            continue;
                        }

                        if (!success) result.GameResult.FailCount++;
                        else if (newlySigned) result.GameResult.SuccessCount++;
                        else result.GameResult.SkippedCount++;

                        result.AccountResults.Add(new AccountCheckinDetail
                        {
                            Nickname = account.Nickname,
                            Items =
                            {
                                ("Checkin_GameCheckin".GetLocalized(), success,
                                    success ? "Status_Completed".GetLocalized() : signResult)
                            }
                        });
                    }
                    catch (Exception ex)
                    {
                        result.GameResult.FailCount++;
                        result.AccountResults.Add(new AccountCheckinDetail
                        {
                            Nickname = account.Nickname,
                            Items = { ("Checkin_GameCheckin".GetLocalized(), false, ex.Message) }
                        });
                    }
                }

                result.GameResult.Success = result.GameResult.FailCount == 0;
                result.GameResult.Message = string.Format("Checkin_SuccessFailCount".GetLocalized(),
                    result.GameResult.SuccessCount, result.GameResult.FailCount);
            }
            catch (Exception ex)
            {
                result.GameResult.Success = false;
                result.GameResult.Message = string.Format("CheckinGame_Exception".GetLocalized(), ex.Message);
                DebugLog.Info("UnifiedCheckinService", $"[UnifiedCheckin] Game check-in error: {ex.Message}");
            }

            gameSw.Stop();
            DebugLog.Info("UnifiedCheckinService",
                $"[UnifiedCheckin] Game check-in took {gameSw.ElapsedMilliseconds}ms");
        }


        if (communityEnabled)
        {
            var communitySw = Stopwatch.StartNew();
            result.CommunityResult.Executed = true;
            try
            {
                foreach (var account in activeAccounts)
                {
                    if (account.ConfigPath.StartsWith("os_"))
                    {
                        Report($"[{account.Nickname}] {"Checkin_OSAccountSkippedCommunity".GetLocalized()}");
                        var acct = result.AccountResults.FirstOrDefault(a => a.Nickname == account.Nickname);
                        if (acct != null)
                            acct.Items.Add(("Checkin_CommunityCheckin".GetLocalized(), null,
                                "Checkin_OSAccountSkipped".GetLocalized()));
                        else
                            result.AccountResults.Add(new AccountCheckinDetail
                            {
                                Nickname = account.Nickname,
                                Items =
                                {
                                    ("Checkin_CommunityCheckin".GetLocalized(), null,
                                        "Checkin_OSAccountSkipped".GetLocalized())
                                }
                            });
                        continue;
                    }

                    Report($"[{account.Nickname}] {"Checkin_CommunityCheckinProgress".GetLocalized()}");
                    var communityResult = await _communityCheckinService.ExecuteCheckinAsync(account);

                    result.CommunityResult.SuccessCount += communityResult.SuccessCount;
                    result.CommunityResult.FailCount += communityResult.FailCount;
                    result.CommunityResult.SkippedCount += communityResult.SkippedCount;
                    result.CommunityResult.Details.AddRange(communityResult.Details);

                    bool completed = communityResult.Success || communityResult.SkippedCount > 0;
                    if (!completed && communityResult.FailCount == 0) result.CommunityResult.FailCount++;
                    var detail = result.AccountResults.FirstOrDefault(a => a.Nickname == account.Nickname);
                    var item = ("Checkin_CommunityCheckin".GetLocalized(), (bool?)completed, communityResult.Message);
                    if (detail != null)
                        detail.Items.Add(item);
                    else
                        result.AccountResults.Add(new AccountCheckinDetail
                        {
                            Nickname = account.Nickname,
                            Items = { item }
                        });
                }

                result.CommunityResult.Success = result.CommunityResult.FailCount == 0;
                result.CommunityResult.Message = result.CommunityResult.Success
                    ? "Checkin_AllDone".GetLocalized()
                    : string.Format("Checkin_CountFailed".GetLocalized(), result.CommunityResult.FailCount);
            }
            catch (Exception ex)
            {
                result.CommunityResult.Success = false;
                result.CommunityResult.FailCount++;
                result.CommunityResult.Message = string.Format("CheckinCommunity_Exception".GetLocalized(), ex.Message);
                AddAccountFailure(result, credentials, "Checkin_CommunityCheckin", ex.Message);
                DebugLog.Info("UnifiedCheckinService", $"[UnifiedCheckin] Community check-in error: {ex.Message}");
            }

            communitySw.Stop();
            DebugLog.Info("UnifiedCheckinService",
                $"[UnifiedCheckin] Community check-in took {communitySw.ElapsedMilliseconds}ms");
        }


        if (cloudGameEnabled)
        {
            var cloudSw = Stopwatch.StartNew();
            result.CloudGameResult.Executed = true;
            try
            {
                var cnAccounts = activeAccounts.Where(a => !a.ConfigPath.StartsWith("os_")).ToList();
                if (cnAccounts.Count == 0)
                {
                    result.CloudGameResult.SkippedCount += activeAccounts.Count;
                    result.CloudGameResult.Success = true;
                    result.CloudGameResult.Message = "Checkin_OSAccountSkipped".GetLocalized();
                }
                else
                {
                    bool hasAnyCredential = cnAccounts.Any(a => !string.IsNullOrEmpty(a.CloudComboToken));
                    if (!hasAnyCredential)
                    {
                        result.CloudGameResult.Success = false;
                        result.CloudGameResult.FailCount++;
                        result.CloudGameResult.Message = "Checkin_NoCloudCredential".GetLocalized();
                        AddAccountFailure(result, credentials, "Checkin_CloudGameCheckin",
                            "Checkin_NotConfiguredCredential".GetLocalized());
                    }
                    else
                    {
                        foreach (var account in activeAccounts)
                        {
                            if (account.ConfigPath.StartsWith("os_"))
                            {
                                result.CloudGameResult.SkippedCount++;
                                continue;
                            }

                            if (string.IsNullOrEmpty(account.CloudComboToken))
                            {
                                result.CloudGameResult.SkippedCount++;
                                var cd = result.AccountResults.FirstOrDefault(a => a.Nickname == account.Nickname);
                                if (cd != null)
                                    cd.Items.Add(("Checkin_CloudGameCheckin".GetLocalized(), null,
                                        "Checkin_NotConfiguredCredential".GetLocalized()));
                                continue;
                            }

                            Report($"[{account.Nickname}] {"Checkin_CloudGameCheckinProgress".GetLocalized()}");
                            var cloudResult =
                                await _cloudGameCheckinService.ExecuteCheckinAsync(account.Uid, account.CloudComboToken);
                            result.CloudGameResult.SuccessCount += cloudResult.SuccessCount;
                            result.CloudGameResult.FailCount += cloudResult.FailCount;
                            result.CloudGameResult.SkippedCount += cloudResult.SkippedCount;
                            result.CloudGameResult.Details.AddRange(cloudResult.Details);

                            bool success = cloudResult.Success;
                            if (!success && cloudResult.FailCount == 0) result.CloudGameResult.FailCount++;
                            string itemMessage = success ? "Status_Completed".GetLocalized() : cloudResult.Message;
                            var cdd = result.AccountResults.FirstOrDefault(a => a.Nickname == account.Nickname);
                            if (cdd != null)
                                cdd.Items.Add(("Checkin_CloudGameCheckin".GetLocalized(), success, itemMessage));
                            else
                                result.AccountResults.Add(new AccountCheckinDetail
                                {
                                    Nickname = account.Nickname,
                                    Items =
                                    {
                                        ("Checkin_CloudGameCheckin".GetLocalized(), success, itemMessage)
                                    }
                                });
                        }

                        result.CloudGameResult.Success = result.CloudGameResult.FailCount == 0;
                        result.CloudGameResult.Message = result.CloudGameResult.Success
                            ? "Checkin_AllDone".GetLocalized()
                            : string.Format("Checkin_CountFailed".GetLocalized(), result.CloudGameResult.FailCount);
                    }
                }
            }
            catch (Exception ex)
            {
                result.CloudGameResult.Success = false;
                result.CloudGameResult.FailCount++;
                result.CloudGameResult.Message = string.Format("CheckinCloud_Exception".GetLocalized(), ex.Message);
                AddAccountFailure(result, credentials, "Checkin_CloudGameCheckin", ex.Message);
                DebugLog.Info("UnifiedCheckinService", $"[UnifiedCheckin] Cloud game check-in error: {ex.Message}");
            }

            cloudSw.Stop();
            DebugLog.Info("UnifiedCheckinService",
                $"[UnifiedCheckin] Cloud game check-in took {cloudSw.ElapsedMilliseconds}ms");
        }

        return result;
    }

    private static void AddAccountFailure(UnifiedCheckinResult result, AccountCredentials account,
        string typeKey, string message)
    {
        var detail = result.AccountResults.FirstOrDefault();
        if (detail == null)
        {
            detail = new AccountCheckinDetail { Nickname = account.Nickname };
            result.AccountResults.Add(detail);
        }

        detail.Items.Add((typeKey.GetLocalized(), false, message));
    }

    private async Task<string?> RefreshCheckinCookieAsync(AccountCredentials account)
    {
        using var refreshService = new TokenRefreshService();

        var serverType = account.ConfigPath.StartsWith("os_", StringComparison.OrdinalIgnoreCase)
            ? AccountServerType.Os
            : AccountServerType.Cn;
        var refreshed = await refreshService.RefreshAccountCookiesAsync(
            account.ConfigPath,
            () => _accountManager.LoadCookiesAsync(account.ConfigPath),
            (expected, updated) => _accountManager.UpdateCookiesAsync(account.ConfigPath, expected, updated),
            serverType,
            forceRefresh: true);
        if (refreshed == null || refreshed.Count == 0) return null;
        account.Cookie = string.Join("; ", refreshed.Select(kv => $"{kv.Key}={kv.Value}"));
        return account.Cookie;
    }

    private async Task<HashSet<string>> LoadDisabledUidsAsync()
    {
        var disabledUidsJson = await _localSettingsService.ReadSettingAsync("CheckinDisabledUids");
        if (disabledUidsJson != null)
        {
            try
            {
                var list = JsonSerializer.Deserialize<List<string>>(disabledUidsJson.ToString() ?? "[]");
                if (list != null) return new HashSet<string>(list);
            }
            catch
            {
            }
        }

        return new HashSet<string>();
    }

    private static OsAccountItem ToOsAccountItem(GameRoleInfo role)
    {
        return new OsAccountItem
        {
            GameUid = role.game_uid,
            Region = role.region,
            Nickname = role.nickname
        };
    }
}
