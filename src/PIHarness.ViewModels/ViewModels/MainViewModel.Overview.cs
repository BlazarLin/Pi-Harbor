using System.Collections.ObjectModel;
using PIHarness.App.Presentation;
using PIHarness.Core.Models;
using PIHarness.Core.Sessions;

namespace PIHarness.App.ViewModels;

public enum UsageTrendGranularity
{
    Hourly = 0,
    Daily = 1,
    Monthly = 2,
    Yearly = 3,
}

public sealed partial class MainViewModel
{
    private readonly SessionUsageIndex _usageIndex = new();
    private readonly CancellationTokenSource _overviewCancellation = new();
    private Task _overviewTask = Task.CompletedTask;
    private bool _overviewPending;
    private bool _isOverviewVisible = true;
    private string _overviewStatus = "正在读取本机会话用量…";
    private UsageHistorySeries? _usageHistory;
    private int _selectedUsageGranularity = (int)UsageTrendGranularity.Daily;

    public bool IsOverviewVisible { get => _isOverviewVisible; set => SetProperty(ref _isOverviewVisible, value); }
    public string OverviewStatus { get => _overviewStatus; private set => SetProperty(ref _overviewStatus, value); }
    public string TodayTokens { get; private set; } = "0 M";
    public string TodayTokensToolTip { get; private set; } = "今日精确：0 Tokens";
    public string MonthTokens { get; private set; } = "0 M";
    public string MonthTokensToolTip { get; private set; } = "最近 28 天精确：0 Tokens";
    public string ActiveDays { get; private set; } = "0";

    public int SelectedUsageGranularity
    {
        get => _selectedUsageGranularity;
        set
        {
            var clamped = Math.Clamp(value, 0, 3);
            if (SetProperty(ref _selectedUsageGranularity, clamped))
            {
                RebuildActiveUsageTrend();
            }
        }
    }

    public string TrendSubtitleText { get; private set; } = "最近 30 天使用率与用量趋势（单位：M）";
    public string TrendTotalText { get; private set; } = "0 M";
    public string TrendPeakText { get; private set; } = "0 M";
    public string TrendAverageText { get; private set; } = "0 M";
    public string TrendActiveRateText { get; private set; } = "0%";
    public IReadOnlyList<UsageTrendPointViewModel> ActiveUsagePoints { get; private set; } = [];

    public ObservableCollection<UsageDayViewModel> UsageDays { get; } = [];
    public ObservableCollection<SessionSummary> RecentSessions { get; } = [];

    public Task RefreshOverviewAsync()
    {
        if (_shuttingDown) return Task.CompletedTask;
        _overviewPending = true;
        if (_overviewTask.IsCompleted) _overviewTask = UpdateOverviewAsync();
        return _overviewTask;
    }

    private async Task UpdateOverviewAsync()
    {
        // Yield so the field is assigned even when the index is empty / already cached.
        await Task.Yield();
        try
        {
            while (_overviewPending && !_shuttingDown)
            {
                _overviewPending = false;
                var sessions = AllSessions.ToArray();
                var today = DateOnly.FromDateTime(DateTime.Now);
                var result = await Task.Run(() => _usageIndex.ReadAsync(sessions.Select(session => session.SessionPath), today, _overviewCancellation.Token));
                if (_shuttingDown) return;
                await RunOnUiAsync(() =>
                {
                    UsageDays.Clear();
                    var peak = Math.Max(1, result.Days.Max(day => day.Tokens));
                    foreach (var day in result.Days) UsageDays.Add(new UsageDayViewModel(day, peak));

                    var todayRaw = result.Days.Last().Tokens;
                    var monthRaw = result.Days.Sum(day => day.Tokens);
                    TodayTokens = TokenUnitFormatter.FormatMillions(todayRaw);
                    TodayTokensToolTip = $"今日精确：{todayRaw:N0} Tokens";
                    MonthTokens = TokenUnitFormatter.FormatMillions(monthRaw);
                    MonthTokensToolTip = $"最近 28 天精确：{monthRaw:N0} Tokens";
                    ActiveDays = result.Days.Count(day => day.Replies > 0).ToString();

                    OnPropertyChanged(nameof(TodayTokens));
                    OnPropertyChanged(nameof(TodayTokensToolTip));
                    OnPropertyChanged(nameof(MonthTokens));
                    OnPropertyChanged(nameof(MonthTokensToolTip));
                    OnPropertyChanged(nameof(ActiveDays));

                    _usageHistory = result.History;
                    RebuildActiveUsageTrend();

                    OverviewStatus = $"最近 28 天 · 本机全部 {sessions.Length} 个会话（含终端与归档） · {result.UnreadableFiles} 个文件 / {result.InvalidRecords} 条记录未计入";
                    RecentSessions.Clear();
                    foreach (var session in sessions.OrderByDescending(session => session.LastActivityAt).Take(8)) RecentSessions.Add(session);
                });
            }
        }
        catch (OperationCanceledException) when (_overviewCancellation.IsCancellationRequested) { }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        { await RunOnUiAsync(() => OverviewStatus = "读取用量失败：" + error.Message); }
    }

    private void RebuildActiveUsageTrend()
    {
        var granularity = (UsageTrendGranularity)_selectedUsageGranularity;
        var buckets = granularity switch
        {
            UsageTrendGranularity.Hourly => _usageHistory?.Hourly ?? [],
            UsageTrendGranularity.Monthly => _usageHistory?.Monthly ?? [],
            UsageTrendGranularity.Yearly => _usageHistory?.Yearly ?? [],
            _ => _usageHistory?.Daily ?? [],
        };

        TrendSubtitleText = granularity switch
        {
            UsageTrendGranularity.Hourly => "最近 24 小时使用率与用量趋势（默认单位：M）",
            UsageTrendGranularity.Monthly => "最近 12 个月使用率与用量趋势（默认单位：M）",
            UsageTrendGranularity.Yearly => "历年使用率与用量趋势（默认单位：M）",
            _ => "最近 30 天使用率与用量趋势（默认单位：M）",
        };

        var total = buckets.Sum(b => b.Tokens);
        var peak = buckets.Count == 0 ? 0L : buckets.Max(b => b.Tokens);
        var average = buckets.Count == 0 ? 0L : total / buckets.Count;
        var activeCount = buckets.Count(b => b.Tokens > 0 || b.Replies > 0);
        var activeRate = buckets.Count == 0 ? 0.0 : (double)activeCount / buckets.Count * 100.0;

        var points = new UsageTrendPointViewModel[buckets.Count];
        for (var i = 0; i < buckets.Count; i++)
        {
            var b = buckets[i];
            var rate = peak > 0 ? Math.Clamp((double)b.Tokens / peak * 100.0, 0, 100) : 0.0;
            points[i] = new UsageTrendPointViewModel(b.Label, b.FullLabel, b.Tokens, b.Replies, rate);
        }

        ActiveUsagePoints = points;
        TrendTotalText = TokenUnitFormatter.FormatMillions(total);
        TrendPeakText = TokenUnitFormatter.FormatMillions(peak);
        TrendAverageText = TokenUnitFormatter.FormatMillions(average);
        TrendActiveRateText = $"{activeRate:F0}%";

        OnPropertyChanged(nameof(TrendSubtitleText));
        OnPropertyChanged(nameof(TrendTotalText));
        OnPropertyChanged(nameof(TrendPeakText));
        OnPropertyChanged(nameof(TrendAverageText));
        OnPropertyChanged(nameof(TrendActiveRateText));
        OnPropertyChanged(nameof(ActiveUsagePoints));
    }
}

public sealed record UsageTrendPointViewModel(
    string Label,
    string FullLabel,
    long Tokens,
    int Replies,
    double UsageRatePercent)
{
    public string TokensMillionsText => TokenUnitFormatter.FormatMillions(Tokens);
    public string DetailText => $"{FullLabel} · {TokensMillionsText} ({Tokens:N0} tok) · 使用率 {UsageRatePercent:F0}% · {Replies} 次回复";
}

public sealed record UsageDayViewModel(DailyUsage Usage, long Peak)
{
    public string DateText => Usage.Date.ToString("MM-dd");
    public string TokensText => TokenUnitFormatter.FormatMillions(Usage.Tokens);
    public string Detail => $"{Usage.Date:yyyy-MM-dd} · {TokenUnitFormatter.FormatMillions(Usage.Tokens)}（{Usage.Tokens:N0} Tokens）· {Usage.Replies} 条助手回复";
    public string Background => Usage.Tokens == 0 ? "#161A23" : Usage.Tokens < Peak / 4d ? "#23284A" : Usage.Tokens < Peak / 2d ? "#353C78" : Usage.Tokens < Peak * .75 ? "#4F59B8" : "#6E7BFF";
}
