/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using FufuLauncher.Data.Repositories;
using FufuLauncher.Helpers;
using FufuLauncher.Messages;
using FufuLauncher.Models.Genshin;
using FufuLauncher.Models.MiHoYo;
using FufuLauncher.Services;
using FufuLauncher.Services.MiHoYo;
using FufuLauncher.Services.MiHoYo.Transport;
using Microsoft.UI.Dispatching;

namespace FufuLauncher.ViewModels;

public sealed partial class GenshinViewModel : ObservableObject, IDisposable
{
    private readonly IGenshinService _genshinService;
    private readonly GameRoleService _roles;
    private readonly AccountManager _accounts;
    private readonly TravelersDiaryRepository _repository;
    private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();
    private readonly Dictionary<DateOnly, TravelersDiarySummary> _summaries = [];
    private CancellationTokenSource? _request;
    private bool _updatingMonths;
    private bool _storageFailed;
    private bool _disposed;

    public GameRoleScope RoleSelection { get; } = new();

    [ObservableProperty] private string _accountText = "";
    [ObservableProperty] private TravelersDiarySummary? _currentSummary;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private DiaryReportViewModel? _report;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMonths))]
    private IReadOnlyList<DiaryMonthOption> _months = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GetDetailsCommand))]
    private DiaryMonthOption? _selectedMonth;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoadDataCommand))]
    [NotifyCanExecuteChangedFor(nameof(GetDetailsCommand))]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _statusMessage = "GenshinData_WaitingForData".GetLocalized();

    public bool HasStatus => Report != null && !string.IsNullOrEmpty(StatusMessage);
    public bool HasMonths => Months.Count > 0;
    private bool CanRefresh => !IsLoading;
    private bool CanGetDetails => !IsLoading && SelectedMonth is { IsAvailable: true };

    public GenshinViewModel(IGenshinService genshinService, GameRoleService roles, AccountManager accounts,
        TravelersDiaryRepository repository)
    {
        _genshinService = genshinService;
        _roles = roles;
        _accounts = accounts;
        _repository = repository;

        WeakReferenceMessenger.Default.Register<GameRoleChangedMessage>(this, (_, _) =>
        {
            if (!RoleSelection.HasOverride) ReloadRole();
        });
        WeakReferenceMessenger.Default.Register<FeatureGameRoleChangedMessage>(this, (_, message) =>
        {
            if (ReferenceEquals(message.Scope, RoleSelection)) ReloadRole();
        });
        WeakReferenceMessenger.Default.Register<GameRolesUpdatedMessage>(this, (_, message) =>
            _dispatcher.TryEnqueue(() =>
            {
                var account = _accounts.GetActiveAccountEntry();
                if (account?.Id == message.AccountId &&
                    (RoleSelection.Current(account) == null || (!IsLoading && CurrentSummary == null)))
                    ReloadRole();
            }));
        WeakReferenceMessenger.Default.Register<AccountChangedMessage>(this, (_, _) => ReloadRole(reset: true));
    }

    private void ClearRole()
    {
        AccountText = "";
        CurrentSummary = null;
        Report = null;
        _summaries.Clear();
        UpdateMonths(null);
    }

    private void ReloadRole(bool reset = false)
    {
        _dispatcher.TryEnqueue(async () =>
        {
            if (_disposed) return;
            if (reset) RoleSelection.Reset();
            ClearRole();
            await LoadDataAsync();
        });
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task LoadDataAsync() => LoadAsync(refresh: true);

    [RelayCommand(CanExecute = nameof(CanGetDetails))]
    private Task GetDetailsAsync() => LoadAsync(details: true);

    partial void OnSelectedMonthChanged(DiaryMonthOption? value)
    {
        if (!_updatingMonths && value != null)
        {
            Report = null;
            _ = LoadAsync();
        }
    }

    private void UpdateMonths(DateOnly? preferred)
    {
        _updatingMonths = true;
        try
        {
            Months = DiaryMonthOption.Create(_summaries.Values, CurrentSummary);
            SelectedMonth = Months.FirstOrDefault(item => item.Period == preferred) ?? Months.FirstOrDefault();
            if (Report?.Summary.Period != SelectedMonth?.Period) Report = null;
        }
        finally
        {
            _updatingMonths = false;
        }
    }

    private async Task LoadAsync(bool refresh = false, bool details = false)
    {
        if (_disposed) return;
        _request?.Cancel();
        using var request = new CancellationTokenSource();
        _request = request;
        var token = request.Token;
        IsLoading = true;
        _storageFailed = false;
        StatusMessage = "GenshinData_ConnectingMiyoushe".GetLocalized();
        var period = SelectedMonth?.Period;

        try
        {
            var selected = await _roles.GetCurrentAsync(RoleSelection);
            token.ThrowIfCancellationRequested();
            if (selected == null)
            {
                ClearRole();
                StatusMessage = "GenshinData_LoginRequired".GetLocalized();
                return;
            }

            var role = selected.Role;
            AccountText = $"{role.nickname} · {role.game_uid}";
            if (refresh)
            {
                var saved = await TryStorageAsync(() => _repository
                    .GetSummaries(selected.AccountId, role.region, role.game_uid)
                    .ToDictionary(item => item.Period), token);
                if (!IsCurrent(selected, token)) return;
                _summaries.Clear();
                foreach (var item in saved ?? []) _summaries.Add(item.Key, item.Value);
                CurrentSummary = null;
                UpdateMonths(period);
            }

            if (!details && SelectedMonth is { HasSummary: true } choice)
            {
                var cached = await ReadReportAsync(selected, choice.Period, token);
                if (!IsCurrent(selected, token)) return;
                Report = cached;
            }

            if (refresh)
            {
                var current = await FetchAsync(selected, null, false, token);
                if (!IsCurrent(selected, token)) return;
                CurrentSummary = current.Summary;
                UpdateMonths(period ?? current.Summary.Period);
                if (SelectedMonth?.Period == current.Summary.Period) Report = current;
            }

            if (SelectedMonth is { IsAvailable: true } target &&
                (details || Report == null || (refresh && target.Period != CurrentSummary?.Period)))
            {
                var report = await FetchAsync(selected, target.Period, details, token);
                if (!IsCurrent(selected, token)) return;
                if (report.Summary.DataMonth == report.Summary.Month) CurrentSummary = report.Summary;
                UpdateMonths(target.Period);
                Report = report;
            }

            StatusMessage = _storageFailed ? "GenshinData_StorageFailed".GetLocalized()
                : Report == null ? "GenshinData_NoEntries".GetLocalized() : "";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                var message = ex is System.Text.Json.JsonException ? "Status_RequestFailed".GetLocalized() : ex.Message;
                StatusMessage = string.Format("GenshinData_LoadFailed_Format".GetLocalized(), message);
            }
        }
        finally
        {
            if (_request == request)
            {
                _request = null;
                IsLoading = false;
            }
        }
    }

    private bool IsCurrent(SelectedGameRole selected, CancellationToken token) =>
        !token.IsCancellationRequested && _roles.IsCurrent(selected, RoleSelection);

    private async Task<DiaryReportViewModel> FetchAsync(SelectedGameRole selected, DateOnly? requested,
        bool details, CancellationToken token)
    {
        var role = selected.Role;
        var cookie = BbsRequestBuilder.BuildCookieString(selected.Cookies, ServerRegion.IsOversea(role.region)
            ? BbsRequestBuilder.CookieMode.Cookie : BbsRequestBuilder.CookieMode.CnWeb);
        StatusMessage = "GenshinData_AnalyzingDiary".GetLocalized();
        var summary = await _genshinService.GetTravelersDiarySummaryAsync(role.game_uid, cookie, role.region,
            requested?.Month ?? 0, token);
        if (requested != null && summary.Period != requested)
            throw new InvalidOperationException("GenshinData_DiaryMonthMismatch".GetLocalized());
        if (AccountCookieIdentity.GetUid(selected.Cookies) is { } aid &&
            summary.AccountId.ToString(CultureInfo.InvariantCulture) != aid)
            throw new InvalidOperationException("GenshinData_DiaryRoleMismatch".GetLocalized());

        var month = new TravelersDiaryMonth(summary);
        if (details && IsCurrent(selected, token))
        {
            var progress = new Progress<(DiaryCurrency Currency, int Page)>(value =>
            {
                if (_request?.Token != token || token.IsCancellationRequested) return;
                var name = value.Currency == DiaryCurrency.Primogems ? "GenshinData_Primogems" : "GenshinData_Mora";
                StatusMessage = string.Format("GenshinData_LoadingDetails_Format".GetLocalized(),
                    name.GetLocalized(), value.Page);
            });
            month = await _genshinService.GetTravelersDiaryMonthAsync(summary, cookie, progress, token);
        }

        if (IsCurrent(selected, token))
        {
            _summaries[summary.Period] = summary;
            var saved = await TryStorageAsync(() =>
            {
                _repository.Save(selected.AccountId, month);
                return details ? month : _repository.GetMonth(selected.AccountId, role.region, role.game_uid, summary.Period);
            }, token);
            month = saved ?? month;
        }

        return new DiaryReportViewModel(month);
    }

    private Task<DiaryReportViewModel?> ReadReportAsync(SelectedGameRole selected, DateOnly period,
        CancellationToken token) =>
        TryStorageAsync(() =>
        {
            var month = _repository.GetMonth(selected.AccountId, selected.Role.region, selected.Role.game_uid, period);
            return month == null ? null : new DiaryReportViewModel(month);
        }, token);

    private async Task<T?> TryStorageAsync<T>(Func<T?> operation, CancellationToken token) where T : class
    {
        try
        {
            return await Task.Run(operation, token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            DebugLog.Warn(nameof(GenshinViewModel), ex.Message);
            if (!token.IsCancellationRequested) _storageFailed = true;
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _request?.Cancel();
        WeakReferenceMessenger.Default.UnregisterAll(this);
        ClearRole();
    }
}
