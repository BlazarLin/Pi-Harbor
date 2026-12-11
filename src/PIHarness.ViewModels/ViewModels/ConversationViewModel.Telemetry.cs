// Created: 2026-12-11
// Purpose: Telemetry, resource breakdown, last-turn duration, thinking phase, and detected
//          output files projection for ConversationViewModel (powers the right collapsible inspector).

using System.Collections.ObjectModel;
using System.IO;
using PIHarness.App.Presentation;
using PIHarness.Core.Models;

namespace PIHarness.App.ViewModels;

public sealed partial class ConversationViewModel
{
    private TimeSpan? _lastTurnDuration;
    private TokenUsage _lastTurnUsage;
    private int _toolCallCount;
    private int _toolErrorCount;
    private string _thinkingPhaseText = "正在思考…";

    public ObservableCollection<DetectedOutputFile> DetectedOutputFiles { get; } = [];
    public bool HasDetectedOutputFiles => DetectedOutputFiles.Count > 0;

    public TimeSpan? LastTurnDuration
    {
        get => _lastTurnDuration;
        private set
        {
            if (SetProperty(ref _lastTurnDuration, value))
            {
                OnPropertyChanged(nameof(LastTurnDurationText));
            }
        }
    }

    public TokenUsage LastTurnUsage
    {
        get => _lastTurnUsage;
        private set
        {
            if (SetProperty(ref _lastTurnUsage, value))
            {
                OnPropertyChanged(nameof(LastTurnTokensText));
            }
        }
    }

    public TimeSpan ActiveTurnElapsed => _turnTimer.IsRunning ? _turnTimer.Elapsed : TimeSpan.Zero;

    public string LastTurnDurationText =>
        _lastTurnDuration.HasValue ? TurnMetrics.FormatDuration(_lastTurnDuration.Value) : "尚无完成轮次";

    public string LastTurnTokensText =>
        _lastTurnUsage.TotalTokens > 0 ? $"{_lastTurnUsage.TotalTokens:N0} tok" : "—";

    public string TotalTokensValueText => $"{_totalUsage.TotalTokens:N0}";
    public string InputTokensText => $"{_totalUsage.Input:N0}";
    public string OutputTokensText => $"{_totalUsage.Output:N0}";
    public string CacheReadTokensText => $"{_totalUsage.CacheRead:N0}";
    public string CacheWriteTokensText => $"{_totalUsage.CacheWrite:N0}";
    public string ReasoningTokensText => $"{_totalUsage.Reasoning:N0}";

    public string CacheHitRatioText
    {
        get
        {
            var denom = _totalUsage.Input + _totalUsage.CacheRead;
            if (denom <= 0)
            {
                return "—";
            }

            var percent = (double)_totalUsage.CacheRead / denom * 100.0;
            return $"{percent:F0}%";
        }
    }

    public double InputBarRatio => ComputeBarShare(_totalUsage.Input);
    public double OutputBarRatio => ComputeBarShare(_totalUsage.Output);
    public double CacheBarRatio => ComputeBarShare(_totalUsage.CacheRead + _totalUsage.CacheWrite);

    public int ToolCallCount
    {
        get => _toolCallCount;
        private set
        {
            if (SetProperty(ref _toolCallCount, value))
            {
                OnPropertyChanged(nameof(ToolSummaryText));
            }
        }
    }

    public int ToolErrorCount
    {
        get => _toolErrorCount;
        private set
        {
            if (SetProperty(ref _toolErrorCount, value))
            {
                OnPropertyChanged(nameof(ToolSummaryText));
            }
        }
    }

    public string ToolSummaryText => _toolCallCount switch
    {
        0 => "暂无工具调用",
        _ when _toolErrorCount > 0 => $"{_toolCallCount} 项工具 · {_toolErrorCount} 项失败",
        _ => $"{_toolCallCount} 项工具 · 全部正常",
    };

    public string CurrentProjectName
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Cwd))
            {
                return "未选择项目";
            }

            var trimmed = Cwd.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var name = Path.GetFileName(trimmed);
            return string.IsNullOrWhiteSpace(name) ? Cwd : name;
        }
    }

    public string ThinkingPhaseText
    {
        get => _thinkingPhaseText;
        private set => SetProperty(ref _thinkingPhaseText, value);
    }

    private double ComputeBarShare(long segment)
    {
        var total = _totalUsage.Input + _totalUsage.Output + _totalUsage.CacheRead + _totalUsage.CacheWrite;
        if (total <= 0 || segment <= 0)
        {
            return 0;
        }

        return Math.Clamp((double)segment / total, 0, 1);
    }

    private void NotifyUsageBreakdownChanged()
    {
        OnPropertyChanged(nameof(TotalTokensText));
        OnPropertyChanged(nameof(TotalTokensValueText));
        OnPropertyChanged(nameof(InputTokensText));
        OnPropertyChanged(nameof(OutputTokensText));
        OnPropertyChanged(nameof(CacheReadTokensText));
        OnPropertyChanged(nameof(CacheWriteTokensText));
        OnPropertyChanged(nameof(ReasoningTokensText));
        OnPropertyChanged(nameof(CacheHitRatioText));
        OnPropertyChanged(nameof(InputBarRatio));
        OnPropertyChanged(nameof(OutputBarRatio));
        OnPropertyChanged(nameof(CacheBarRatio));
    }

    private void UpdateThinkingPhase(string phase)
    {
        ThinkingPhaseText = phase;
    }

    private void RecountTools()
    {
        var total = 0;
        var errors = 0;
        foreach (var item in Messages)
        {
            if (item.Kind == ChatItemKind.Tool)
            {
                total++;
                if (item.IsError)
                {
                    errors++;
                }
            }
        }

        ToolCallCount = total;
        ToolErrorCount = errors;
    }

    public void RefreshDetectedOutputFiles()
    {
        var files = new List<DetectedOutputFile>();
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        for (var i = Messages.Count - 1; i >= 0 && files.Count < 12; i--)
        {
            var item = Messages[i];
            if (item.Kind is not (ChatItemKind.Assistant or ChatItemKind.Tool or ChatItemKind.User))
            {
                continue;
            }

            foreach (var detected in OutputFileDetector.DetectFiles(item.Text, Cwd, includeImages: true, maxCount: 12 - files.Count))
            {
                if (seen.Add(detected.FullPath))
                {
                    files.Add(detected);
                }
            }
        }

        var unchanged = files.Count == DetectedOutputFiles.Count &&
                        files.Select(f => f.FullPath).SequenceEqual(DetectedOutputFiles.Select(f => f.FullPath), StringComparer.Ordinal);
        if (unchanged)
        {
            return;
        }

        DetectedOutputFiles.Clear();
        foreach (var file in files)
        {
            DetectedOutputFiles.Add(file);
        }

        OnPropertyChanged(nameof(HasDetectedOutputFiles));
    }
}
