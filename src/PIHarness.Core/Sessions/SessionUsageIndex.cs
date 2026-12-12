using System.Globalization;
using System.Text.Json;

namespace PIHarness.Core.Sessions;

public sealed record DailyUsage(DateOnly Date, long Tokens, int Replies);

public sealed record UsageBucket(string Label, string FullLabel, long Tokens, int Replies);

public sealed record UsageHistorySeries(
    IReadOnlyList<UsageBucket> Hourly,
    IReadOnlyList<UsageBucket> Daily,
    IReadOnlyList<UsageBucket> Monthly,
    IReadOnlyList<UsageBucket> Yearly);

public sealed record UsageOverview(
    IReadOnlyList<DailyUsage> Days,
    int UnreadableFiles,
    int InvalidRecords,
    UsageHistorySeries? History = null);

/// <summary>Aggregate usage from every locally discovered session, including archived and terminal sessions.</summary>
public sealed class SessionUsageIndex
{
    private readonly record struct BucketCount(long Tokens, int Replies)
    {
        public BucketCount Add(long tokens) => new(checked(Tokens + tokens), Replies + 1);
    }

    private sealed record Cached(
        long Length,
        DateTime LastWrite,
        Dictionary<DateTime, BucketCount> Hourly,
        Dictionary<DateOnly, BucketCount> Daily,
        Dictionary<(int Year, int Month), BucketCount> Monthly,
        Dictionary<int, BucketCount> Yearly,
        int Invalid);

    private readonly Dictionary<string, Cached> _cache = new(StringComparer.OrdinalIgnoreCase);

    public Task<UsageOverview> ReadAsync(IEnumerable<string> paths, DateOnly today, CancellationToken token) =>
        ReadAsync(paths, today, DateTimeOffset.Now, token);

    public async Task<UsageOverview> ReadAsync(
        IEnumerable<string> paths,
        DateOnly today,
        DateTimeOffset referenceNow,
        CancellationToken token)
    {
        var heatmapStart = today.AddDays(-27);
        var heatmapTotals = Enumerable.Range(0, 28)
            .ToDictionary(i => heatmapStart.AddDays(i), i => new DailyUsage(heatmapStart.AddDays(i), 0, 0));

        var localNow = referenceNow.LocalDateTime;
        var currentHour = new DateTime(localNow.Year, localNow.Month, localNow.Day, localNow.Hour, 0, 0);
        var hourlyStart = currentHour.AddHours(-23);
        var hourlyTotals = new Dictionary<DateTime, BucketCount>(24);
        for (var i = 0; i < 24; i++)
        {
            hourlyTotals[hourlyStart.AddHours(i)] = default;
        }

        var daily30Start = today.AddDays(-29);
        var daily30Totals = new Dictionary<DateOnly, BucketCount>(30);
        for (var i = 0; i < 30; i++)
        {
            daily30Totals[daily30Start.AddDays(i)] = default;
        }

        var monthlyTotals = new Dictionary<(int Year, int Month), BucketCount>(12);
        var currentMonthStart = new DateOnly(today.Year, today.Month, 1);
        for (var i = 11; i >= 0; i--)
        {
            var m = currentMonthStart.AddMonths(-i);
            monthlyTotals[(m.Year, m.Month)] = default;
        }

        var yearlyTotals = new Dictionary<int, BucketCount>();
        var minYear = today.Year - 4;
        for (var y = minYear; y <= today.Year; y++)
        {
            yearlyTotals[y] = default;
        }

        var unreadable = 0;
        var invalid = 0;
        var currentPaths = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var path in currentPaths)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var info = new FileInfo(path);
                if (!_cache.TryGetValue(path, out var cached) ||
                    cached.Length != info.Length ||
                    cached.LastWrite != info.LastWriteTimeUtc)
                {
                    cached = await ParseFileAsync(path, info.Length, info.LastWriteTimeUtc, token).ConfigureAwait(false);
                    _cache[path] = cached;
                }

                invalid += cached.Invalid;

                foreach (var (hour, count) in cached.Hourly)
                {
                    if (hourlyTotals.TryGetValue(hour, out var prev))
                    {
                        hourlyTotals[hour] = new BucketCount(prev.Tokens + count.Tokens, prev.Replies + count.Replies);
                    }
                }

                foreach (var (day, count) in cached.Daily)
                {
                    if (heatmapTotals.TryGetValue(day, out var prevHeat))
                    {
                        heatmapTotals[day] = prevHeat with
                        {
                            Tokens = prevHeat.Tokens + count.Tokens,
                            Replies = prevHeat.Replies + count.Replies,
                        };
                    }

                    if (daily30Totals.TryGetValue(day, out var prev30))
                    {
                        daily30Totals[day] = new BucketCount(prev30.Tokens + count.Tokens, prev30.Replies + count.Replies);
                    }
                }

                foreach (var (ym, count) in cached.Monthly)
                {
                    if (monthlyTotals.TryGetValue(ym, out var prevMonth))
                    {
                        monthlyTotals[ym] = new BucketCount(prevMonth.Tokens + count.Tokens, prevMonth.Replies + count.Replies);
                    }
                }

                foreach (var (year, count) in cached.Yearly)
                {
                    if (year > today.Year)
                    {
                        continue;
                    }

                    if (year < minYear)
                    {
                        for (var fill = year; fill < minYear; fill++)
                        {
                            yearlyTotals.TryAdd(fill, default);
                        }

                        minYear = year;
                    }

                    var prevYear = yearlyTotals.GetValueOrDefault(year);
                    yearlyTotals[year] = new BucketCount(prevYear.Tokens + count.Tokens, prevYear.Replies + count.Replies);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                unreadable++;
            }
        }

        var active = currentPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var removed in _cache.Keys.Where(path => !active.Contains(path)).ToArray())
        {
            _cache.Remove(removed);
        }

        var hourlySeries = hourlyTotals
            .OrderBy(kv => kv.Key)
            .Select(kv => new UsageBucket(
                kv.Key.ToString("HH:00", CultureInfo.InvariantCulture),
                kv.Key.ToString("yyyy-MM-dd HH:00", CultureInfo.InvariantCulture),
                kv.Value.Tokens,
                kv.Value.Replies))
            .ToArray();

        var dailySeries = daily30Totals
            .OrderBy(kv => kv.Key)
            .Select(kv => new UsageBucket(
                kv.Key.ToString("MM-dd", CultureInfo.InvariantCulture),
                kv.Key.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                kv.Value.Tokens,
                kv.Value.Replies))
            .ToArray();

        var monthlySeries = monthlyTotals
            .OrderBy(kv => kv.Key.Year).ThenBy(kv => kv.Key.Month)
            .Select(kv => new UsageBucket(
                $"{kv.Key.Year % 100:D2}/{kv.Key.Month:D2}",
                $"{kv.Key.Year:D4}-{kv.Key.Month:D2}",
                kv.Value.Tokens,
                kv.Value.Replies))
            .ToArray();

        var yearlySeries = yearlyTotals
            .OrderBy(kv => kv.Key)
            .Select(kv => new UsageBucket(
                kv.Key.ToString("D4", CultureInfo.InvariantCulture),
                $"{kv.Key:D4} 年",
                kv.Value.Tokens,
                kv.Value.Replies))
            .ToArray();

        var history = new UsageHistorySeries(hourlySeries, dailySeries, monthlySeries, yearlySeries);
        return new UsageOverview(heatmapTotals.Values.OrderBy(day => day.Date).ToArray(), unreadable, invalid, history);
    }

    private static async Task<Cached> ParseFileAsync(string path, long length, DateTime stamp, CancellationToken token)
    {
        var hourly = new Dictionary<DateTime, BucketCount>();
        var daily = new Dictionary<DateOnly, BucketCount>();
        var monthly = new Dictionary<(int Year, int Month), BucketCount>();
        var yearly = new Dictionary<int, BucketCount>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var malformed = 0;

        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var reader = new StreamReader(stream);

        while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                using var document = JsonDocument.Parse(line);
                var entry = document.RootElement;
                if (entry.ValueKind != JsonValueKind.Object ||
                    !entry.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object ||
                    !message.TryGetProperty("role", out var role) || role.GetString() != "assistant" ||
                    !message.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (entry.TryGetProperty("id", out var id) &&
                    id.ValueKind == JsonValueKind.String &&
                    !ids.Add(id.GetString()!))
                {
                    continue;
                }

                DateTimeOffset time;
                if (entry.TryGetProperty("timestamp", out var timestamp) &&
                    timestamp.ValueKind == JsonValueKind.String &&
                    DateTimeOffset.TryParse(timestamp.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out time))
                {
                }
                else if (message.TryGetProperty("timestamp", out timestamp) && timestamp.TryGetInt64(out var millis))
                {
                    time = DateTimeOffset.FromUnixTimeMilliseconds(millis);
                }
                else
                {
                    malformed++;
                    continue;
                }

                var tokens = Number(usage, "totalTokens");
                if (tokens == 0)
                {
                    tokens = Number(usage, "input") + Number(usage, "output") + Number(usage, "cacheRead") + Number(usage, "cacheWrite");
                }

                var local = time.LocalDateTime;
                var hourKey = new DateTime(local.Year, local.Month, local.Day, local.Hour, 0, 0);
                hourly[hourKey] = hourly.GetValueOrDefault(hourKey).Add(tokens);

                var dayKey = DateOnly.FromDateTime(local);
                daily[dayKey] = daily.GetValueOrDefault(dayKey).Add(tokens);

                var monthKey = (local.Year, local.Month);
                monthly[monthKey] = monthly.GetValueOrDefault(monthKey).Add(tokens);

                yearly[local.Year] = yearly.GetValueOrDefault(local.Year).Add(tokens);
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentOutOfRangeException or OverflowException)
            {
                malformed++;
            }
        }

        return new Cached(length, stamp, hourly, daily, monthly, yearly, malformed);
    }

    private static long Number(JsonElement value, string name) =>
        value.TryGetProperty(name, out var number) &&
        number.ValueKind == JsonValueKind.Number &&
        number.TryGetInt64(out var result)
            ? Math.Max(0, result)
            : 0;
}
