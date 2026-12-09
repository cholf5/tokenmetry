namespace Tokenmetry.Cli.Commands;

using System.Globalization;
using System.Text.Json;
using Tokenmetry.Cli.Output;
using Tokenmetry.Cli.Query;
using Tokenmetry.Core.Models;

/// <summary>
/// 只读查询命令（设计 §7.2）：全部走 <see cref="Tokenmetry.Core.Services.UsageQueryService"/>，
/// 不在 CLI 里重写聚合口径。默认英文表头 + Invariant 数字；<c>--json</c> 走 <see cref="CliJsonContext"/>。
/// </summary>
public static class QueryCommands
{
    private static readonly string[] FilterOptions =
        ["today", "days", "from", "to", "all", "agent", "model", "project", "host", "device"];

    public static async Task<int> RunSummaryAsync(
        CliArguments args, CliEnvironment env, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        args.EnsureOnly(FilterOptions);
        var session = await OpenAsync(args, env, stdout, ct);
        if (session is null)
        {
            return 0;
        }

        var deviceId = await DeviceResolver.ResolveAsync(args.Get("device"), session.Settings, session.Store, ct);
        var filter = RangeOptions.BuildFilter(args, Today(env), deviceId);
        var kpi = await session.Query.GetKpiAsync(filter, ct);
        var summary = ToSummaryDto(kpi);

        if (args.GetFlag("json"))
        {
            stdout.WriteLine(JsonSerializer.Serialize(summary, CliJsonContext.Default.SummaryDto));
            return 0;
        }

        WriteSummary(stdout, summary);
        return 0;
    }

    public static async Task<int> RunDailyAsync(
        CliArguments args, CliEnvironment env, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        args.EnsureOnly(FilterOptions);
        var session = await OpenAsync(args, env, stdout, ct);
        if (session is null)
        {
            return 0;
        }

        var deviceId = await DeviceResolver.ResolveAsync(args.Get("device"), session.Settings, session.Store, ct);
        var filter = RangeOptions.BuildFilter(args, Today(env), deviceId);
        var series = await session.Query.GetDailySeriesAsync(filter, ct);
        var models = await session.Query.GetModelBreakdownAsync(filter, ct);
        var unpriced = models.Count(row => row.Cost.HasUnknownCost);

        var rows = series.Select(ToDailyRow).ToList();
        var total = Aggregate(rows);
        var report = new DailyReportDto(rows, total, unpriced);

        if (args.GetFlag("json"))
        {
            stdout.WriteLine(JsonSerializer.Serialize(report, CliJsonContext.Default.DailyReportDto));
            return 0;
        }

        var table = new TableWriter(stdout);
        table.Add("DATE", "INPUT", "OUTPUT", "CACHE_WRITE", "CACHE_READ", "TOTAL", "COST");
        foreach (var row in rows)
        {
            table.Add(
                row.Date,
                OutputFormat.Tokens(row.InputTokens),
                OutputFormat.Tokens(row.OutputTokens),
                OutputFormat.Tokens(row.CacheCreationTokens),
                OutputFormat.Tokens(row.CacheReadTokens),
                OutputFormat.Tokens(row.TotalTokens),
                OutputFormat.Cost(row.CostUsd, row.CostUnknown));
        }

        table.Add(
            "TOTAL",
            OutputFormat.Tokens(total.InputTokens),
            OutputFormat.Tokens(total.OutputTokens),
            OutputFormat.Tokens(total.CacheCreationTokens),
            OutputFormat.Tokens(total.CacheReadTokens),
            OutputFormat.Tokens(total.TotalTokens),
            OutputFormat.Cost(total.CostUsd, total.CostUnknown));
        table.Flush();

        if (unpriced > 0)
        {
            stdout.WriteLine();
            stdout.WriteLine($"{unpriced} model(s) have no known price; their costs show n/a.");
        }

        return 0;
    }

    public static async Task<int> RunTodayAsync(
        CliArguments args, CliEnvironment env, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        // today 固定当天，不接受 --today/--days/--from/--to/--all（避免"看起来生效"的静默忽略）。
        args.EnsureOnly("agent", "model", "project", "host", "device");
        var session = await OpenAsync(args, env, stdout, ct);
        if (session is null)
        {
            return 0;
        }

        var deviceId = await DeviceResolver.ResolveAsync(args.Get("device"), session.Settings, session.Store, ct);
        var filter = RangeOptions.BuildTodayFilter(args, Today(env), deviceId);
        var kpi = await session.Query.GetKpiAsync(filter, ct);
        var agents = await session.Query.GetAgentBreakdownAsync(filter, ct);
        var summary = ToSummaryDto(kpi);
        var agentReport = new DimensionReportDto(agents.Select(ToDimensionDto).ToList());

        if (args.GetFlag("json"))
        {
            stdout.WriteLine(JsonSerializer.Serialize(
                new TodayDto(summary, agentReport), CliJsonContext.Default.TodayDto));
            return 0;
        }

        WriteSummary(stdout, summary);
        stdout.WriteLine();
        WriteDimensionTable(stdout, agentReport.Rows);
        return 0;
    }

    public static Task<int> RunAgentsAsync(
        CliArguments args, CliEnvironment env, TextWriter stdout, TextWriter stderr, CancellationToken ct) =>
        RunDimensionAsync(DimensionKind.Agents, args, env, stdout, stderr, ct);

    public static Task<int> RunModelsAsync(
        CliArguments args, CliEnvironment env, TextWriter stdout, TextWriter stderr, CancellationToken ct) =>
        RunDimensionAsync(DimensionKind.Models, args, env, stdout, stderr, ct);

    public static Task<int> RunProjectsAsync(
        CliArguments args, CliEnvironment env, TextWriter stdout, TextWriter stderr, CancellationToken ct) =>
        RunDimensionAsync(DimensionKind.Projects, args, env, stdout, stderr, ct);

    public static Task<int> RunDevicesAsync(
        CliArguments args, CliEnvironment env, TextWriter stdout, TextWriter stderr, CancellationToken ct) =>
        RunDimensionAsync(DimensionKind.Devices, args, env, stdout, stderr, ct);

    private enum DimensionKind
    {
        Agents,
        Models,
        Projects,
        Devices,
    }

    private static async Task<int> RunDimensionAsync(
        DimensionKind kind,
        CliArguments args,
        CliEnvironment env,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        args.EnsureOnly(FilterOptions);
        var session = await OpenAsync(args, env, stdout, ct);
        if (session is null)
        {
            return 0;
        }

        var deviceId = await DeviceResolver.ResolveAsync(args.Get("device"), session.Settings, session.Store, ct);
        var filter = RangeOptions.BuildFilter(args, Today(env), deviceId);
        var rows = kind switch
        {
            DimensionKind.Agents => await session.Query.GetAgentBreakdownAsync(filter, ct),
            DimensionKind.Models => await session.Query.GetModelBreakdownAsync(filter, ct),
            DimensionKind.Projects => await session.Query.GetProjectBreakdownAsync(filter, ct),
            DimensionKind.Devices => await session.Query.GetDeviceBreakdownAsync(filter, ct),
            _ => throw new InvalidOperationException($"Unknown dimension {kind}."),
        };

        var dtos = rows.Select(ToDimensionDto).ToList();
        if (kind == DimensionKind.Devices)
        {
            var names = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [await session.Store.GetLocalDeviceIdAsync(ct)] = await session.Store.GetLocalDeviceNameAsync(ct),
            };
            foreach (var remote in await session.Store.GetRemoteDevicesAsync(ct))
            {
                names[remote.DeviceId] = remote.Name;
            }

            dtos = dtos
                .Select(row => row with
                {
                    Display = names.TryGetValue(row.Key, out var name) && !string.IsNullOrWhiteSpace(name)
                        ? name
                        : row.Key,
                })
                .ToList();
        }

        var report = new DimensionReportDto(dtos);
        if (args.GetFlag("json"))
        {
            stdout.WriteLine(JsonSerializer.Serialize(report, CliJsonContext.Default.DimensionReportDto));
            return 0;
        }

        WriteDimensionTable(stdout, dtos);
        return 0;
    }

    public static async Task<int> RunSessionsAsync(
        CliArguments args, CliEnvironment env, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        args.EnsureOnly([.. FilterOptions, "search", "limit"]);
        var session = await OpenAsync(args, env, stdout, ct);
        if (session is null)
        {
            return 0;
        }

        var limit = args.GetInt("limit", 20);
        if (limit <= 0)
        {
            throw new CliUsageException("--limit must be an integer >= 1.");
        }

        var deviceId = await DeviceResolver.ResolveAsync(args.Get("device"), session.Settings, session.Store, ct);
        var filter = RangeOptions.BuildFilter(args, Today(env), deviceId);
        var result = await session.Query.GetSessionsAsync(
            new SessionListQuery
            {
                Filter = filter,
                SearchTerm = string.IsNullOrWhiteSpace(args.Get("search")) ? null : args.Get("search"),
                PageSize = limit,
            },
            ct);

        var rows = result.Rows
            .Select(row => new SessionRowDto(
                row.SessionId,
                row.Agent,
                row.Host,
                row.DominantModel,
                string.IsNullOrWhiteSpace(row.ProjectDisplayName) ? row.Project : row.ProjectDisplayName,
                row.FirstSeenAt,
                row.LastSeenAt,
                row.TotalTokens,
                row.CostUsd,
                row.CostUsd is null))
            .ToList();
        var report = new SessionReportDto(rows, result.TotalCount);

        if (args.GetFlag("json"))
        {
            stdout.WriteLine(JsonSerializer.Serialize(report, CliJsonContext.Default.SessionReportDto));
            return 0;
        }

        if (rows.Count == 0)
        {
            stdout.WriteLine("No sessions.");
            return 0;
        }

        var table = new TableWriter(stdout);
        table.Add("STARTED", "AGENT", "MODEL", "PROJECT", "TOKENS", "COST", "SESSION");
        foreach (var row in rows)
        {
            table.Add(
                row.FirstSeenAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                row.Agent,
                row.Model,
                row.Project,
                OutputFormat.Tokens(row.TotalTokens),
                OutputFormat.Cost(row.CostUsd, row.CostUnknown),
                row.SessionId.Length > 8 ? row.SessionId[..8] : row.SessionId);
        }

        table.Flush();
        if (result.TotalCount > rows.Count)
        {
            stdout.WriteLine($"{rows.Count} of {result.TotalCount} sessions (use --limit to show more).");
        }

        return 0;
    }

    public static async Task<int> RunHourlyAsync(
        CliArguments args, CliEnvironment env, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        args.EnsureOnly(FilterOptions);
        var session = await OpenAsync(args, env, stdout, ct);
        if (session is null)
        {
            return 0;
        }

        var deviceId = await DeviceResolver.ResolveAsync(args.Get("device"), session.Settings, session.Store, ct);
        var filter = RangeOptions.BuildFilter(args, Today(env), deviceId);
        var result = await session.Query.GetHourlyUsageDistributionAsync(filter, ct);

        var hours = result.Hours
            .Select(hour => new HourBucketDto(
                hour.Hour, hour.TotalTokens, hour.Cost.KnownCostUsd, hour.Cost.HasUnknownCost))
            .ToList();
        var report = new HourlyReportDto(
            hours, result.UnknownTotalTokens, result.Attribution.ToString(), result.TimeZoneId);

        if (args.GetFlag("json"))
        {
            stdout.WriteLine(JsonSerializer.Serialize(report, CliJsonContext.Default.HourlyReportDto));
            return 0;
        }

        var table = new TableWriter(stdout);
        table.Add("HOUR", "TOKENS", "COST");
        foreach (var hour in hours)
        {
            table.Add(
                hour.Hour.ToString("00", CultureInfo.InvariantCulture),
                OutputFormat.Tokens(hour.TotalTokens),
                OutputFormat.Cost(hour.CostUsd, hour.CostUnknown));
        }

        table.Add("unknown", OutputFormat.Tokens(report.UnknownTotalTokens), "-");
        table.Flush();
        stdout.WriteLine($"attribution: {report.Attribution} (timezone {report.TimeZoneId})");
        return 0;
    }

    internal static async Task<QuerySession?> OpenAsync(
        CliArguments args, CliEnvironment env, TextWriter stdout, CancellationToken ct)
    {
        var paths = env.ResolvePaths(args.Get("data-dir"));
        var settings = await SettingsFile.LoadAsync(paths, ct);
        var session = await QuerySessionFactory.OpenAsync(paths, settings, ct);
        if (session is null)
        {
            stdout.WriteLine("No data yet. Run 'tkm scan' first.");
        }

        return session;
    }

    internal static DateOnly Today(CliEnvironment env) => DateOnly.FromDateTime(DateTime.Now);

    internal static SummaryDto ToSummaryDto(UsageKpiResult kpi)
    {
        var previous = kpi.PreviousPeriod;
        return new SummaryDto(
            kpi.TotalTokens,
            kpi.Cost.KnownCostUsd,
            kpi.Cost.HasUnknownCost,
            kpi.SessionCount,
            kpi.CacheReadTokens,
            kpi.CacheReadShare,
            previous is null
                ? null
                : new PeriodComparisonDto(
                    previous.FromDay,
                    previous.ToDay,
                    previous.TotalTokens,
                    previous.Cost.KnownCostUsd,
                    previous.SessionCount,
                    previous.CacheReadShare));
    }

    internal static DimensionRowDto ToDimensionDto(DimensionUsageRow row) =>
        new(
            row.Key,
            string.IsNullOrWhiteSpace(row.DisplayName) ? row.Key : row.DisplayName,
            row.SessionCount,
            row.TotalTokens,
            row.Cost.KnownCostUsd,
            row.Cost.HasUnknownCost,
            row.TokenShare);

    internal static void WriteSummary(TextWriter stdout, SummaryDto summary)
    {
        var table = new TableWriter(stdout);
        table.Add("TOKENS", OutputFormat.Tokens(summary.TotalTokens));
        table.Add("COST", OutputFormat.Cost(summary.CostUsd, summary.CostUnknown));
        table.Add("SESSIONS", summary.SessionCount.ToString(CultureInfo.InvariantCulture));
        table.Add("CACHE READ", OutputFormat.Tokens(summary.CacheReadTokens));
        table.Add("CACHE READ SHARE", OutputFormat.Percent(summary.CacheReadShare));
        if (summary.PreviousPeriod is { } previous)
        {
            table.Add("PREVIOUS TOKENS", OutputFormat.Tokens(previous.TotalTokens));
            table.Add("PREVIOUS COST", OutputFormat.Cost(previous.CostUsd, false));
        }

        table.Flush();
        if (summary.CostUnknown)
        {
            stdout.WriteLine("Cost is partial: some models have no known price.");
        }
    }

    internal static void WriteDimensionTable(TextWriter stdout, IReadOnlyList<DimensionRowDto> rows)
    {
        if (rows.Count == 0)
        {
            stdout.WriteLine("No data.");
            return;
        }

        var table = new TableWriter(stdout);
        table.Add("NAME", "SESSIONS", "TOKENS", "COST", "SHARE");
        foreach (var row in rows)
        {
            table.Add(
                row.Display,
                row.SessionCount.ToString(CultureInfo.InvariantCulture),
                OutputFormat.Tokens(row.TotalTokens),
                OutputFormat.Cost(row.CostUsd, row.CostUnknown),
                OutputFormat.Percent(row.TokenShare));
        }

        table.Flush();
    }

    private static DailyRowDto ToDailyRow(DailyUsagePoint point) =>
        new(
            point.Day,
            point.InputTokens,
            point.OutputTokens,
            point.CacheCreationTokens,
            point.CacheReadTokens,
            point.TotalTokens,
            point.Cost.KnownCostUsd,
            point.Cost.HasUnknownCost);

    private static DailyRowDto Aggregate(IReadOnlyList<DailyRowDto> rows)
    {
        var known = rows.Where(row => row.CostUsd.HasValue).Select(row => row.CostUsd!.Value).Sum();
        return new DailyRowDto(
            "TOTAL",
            rows.Sum(row => row.InputTokens),
            rows.Sum(row => row.OutputTokens),
            rows.Sum(row => row.CacheCreationTokens),
            rows.Sum(row => row.CacheReadTokens),
            rows.Sum(row => row.TotalTokens),
            rows.Any(row => row.CostUsd.HasValue) ? known : null,
            rows.Any(row => row.CostUnknown));
    }
}
