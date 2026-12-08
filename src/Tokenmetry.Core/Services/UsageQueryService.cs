using System.Globalization;
using Tokenmetry.Core.Abstractions;
using Tokenmetry.Core.Models;

namespace Tokenmetry.Core.Services;

/// <summary>
/// UI 聚合查询服务实现（I-028 / I-029）：基于 <see cref="IUsageStore"/>（I-002 facts 存储，
/// 唯一 SQL 数据面）做只读聚合，与 <see cref="CacheService"/> 同一消费模式——facts 面向桌面本地库，
/// 全量读取后内存聚合的成本可忽略；不引入第二套 SQL 语义（迁移 / cost_usd 文本解析 / 时区分桶
/// 口径单点留在存储层）。
/// 读取口径：同日混源时 full 粒度行优先（CLI 分解行不重复计数，对齐 <see cref="UsageFactsMapper"/>
/// 的既有守则）；会话侧统一按"开始日 = first_seen_at 的本地自然日"落入查询区间，时区默认本机
/// （与采集侧 <c>UsageFactsMapper</c> 的分桶默认一致）。
/// <b>时区前提（审查 P2 文档化）</b>：day 文本由采集侧写入（<c>UsageFactsMapper</c> 默认本机时区分桶），
/// 本服务默认用本机时区解释会话时间与查询范围，两者需一致（同机部署下成立；DI 可注入统一覆盖）。
/// 存储层 <c>FormatTimestamp</c> 保留原始 offset——测试里 substr(first_seen_at,1,10) 的"UTC 日"口径
/// 仅在 offset 恒为 +00:00 时与本地日等价；该等价性由当前适配器链的时间戳解析保证（解析层
/// AdjustToUniversal 统一归一化为 UTC）。
/// <b>线程模型</b>：调用方是页面 VM（UI 线程），而 <c>Microsoft.Data.Sqlite</c> 的 *Async API 实际
/// 同步完成（无真实异步 IO），存储读出后还有全量内存聚合——若内联在调用线程执行，整轮
/// "全表读 + 聚合"都会压在 UI 线程上，采集写库提交期间读被锁阻塞时即表现为 UI 冻结。
/// 因此所有公共查询入口经 <c>Task.Run</c> 把"读 + 聚合"整体移到线程池执行；调用方 await
/// 恢复到 UI 线程后只做 VM 属性回写（公共入口是唯一的线程边界，内部私有方法不再各自调度）。
/// <b>模型别名聚合</b>：构造可注入 <see cref="IModelNameResolver"/>（App 从 AppSettings.ModelAliases
/// 装配，设置页运行时热更新）——模型维度聚合键、会话模型筛选与搜索先经解析器把原始名归一到
/// 规范名；Agent / 项目维度不受影响。
/// </summary>
public class UsageQueryService : IUsageQueryService
{
    private readonly IUsageStore _store;
    private readonly TimeZoneInfo _timeZone;

    /// <summary>
    /// 模型名归一解析（别名映射，可为 null = 恒等）：模型维度聚合与会话筛选经它把原始模型名
    /// 归一到规范名。null 时 <see cref="ResolveModel"/> 原样返回，聚合行为与无映射逐位一致。
    /// </summary>
    private readonly IModelNameResolver? _modelResolver;

    public UsageQueryService(IUsageStore store, TimeZoneInfo? timeZone = null, IModelNameResolver? modelNameResolver = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _timeZone = timeZone ?? TimeZoneInfo.Local;
        _modelResolver = modelNameResolver;
    }

    /// <summary>模型名归一（恒等兜底）：所有模型维度口径的单点入口。</summary>
    private string ResolveModel(string rawModelName) =>
        _modelResolver?.Resolve(rawModelName) ?? rawModelName;

    /// <inheritdoc />
    public Task<IReadOnlyList<DailyUsagePoint>> GetDailySeriesAsync(UsageQueryFilter filter, CancellationToken ct = default) =>
        Task.Run(() => GetDailySeriesCoreAsync(filter, ct));

    private async Task<IReadOnlyList<DailyUsagePoint>> GetDailySeriesCoreAsync(UsageQueryFilter filter, CancellationToken ct)
    {
        ValidateRange(filter);
        var from = UsageQueryFilter.ParseDay(filter.FromDay);
        var to = UsageQueryFilter.ParseDay(filter.ToDay);
        if (from is { } fromDay && to is { } toDay
            && toDay.DayNumber - fromDay.DayNumber + 1 > UsageQueryFilter.MaxDailySeriesDays)
        {
            throw new ArgumentOutOfRangeException(
                nameof(filter),
                $"Daily series range {filter.FromDay}..{filter.ToDay} exceeds the {UsageQueryFilter.MaxDailySeriesDays}-day cap.");
        }

        var byDay = await GetDailyFactsByDayAsync(filter, ct);
        return BuildDailyPoints(byDay, from, to);
    }

    /// <inheritdoc />
    public Task<UsageKpiResult> GetKpiAsync(UsageQueryFilter filter, CancellationToken ct = default) =>
        Task.Run(() => GetKpiCoreAsync(filter, ct));

    private async Task<UsageKpiResult> GetKpiCoreAsync(UsageQueryFilter filter, CancellationToken ct)
    {
        ValidateRange(filter);
        var current = await BuildKpiAggregateAsync(filter, ct);

        KpiPeriodComparison? previous = null;
        if (PreviousPeriodFilter(filter) is { } previousFilter)
        {
            // 上一周期 = 等长回看窗口：[FromDay − N, FromDay − 1]，N 为当前窗口自然日天数（含端点）。
            var previousAggregate = await BuildKpiAggregateAsync(previousFilter, ct);
            previous = BuildPreviousComparison(current, previousAggregate, previousFilter);
        }

        return new UsageKpiResult
        {
            TotalTokens = current.TotalTokens,
            CacheReadTokens = current.CacheReadTokens,
            Cost = current.Cost,
            SessionCount = current.SessionCount,
            CacheReadShare = current.CacheReadShare,
            PreviousPeriod = previous,
        };
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<DimensionUsageRow>> GetAgentBreakdownAsync(UsageQueryFilter filter, CancellationToken ct = default) =>
        Task.Run(() => GetDimensionBreakdownAsync(filter, UsageFactGrain.Agent, fact => fact.Agent, session => session.Agent, withProjectDisplayName: false, withDominantAgent: false, ct, withHosts: true));

    /// <inheritdoc />
    public Task<IReadOnlyList<DimensionUsageRow>> GetModelBreakdownAsync(UsageQueryFilter filter, CancellationToken ct = default) =>
        Task.Run(() => GetDimensionBreakdownAsync(
            filter,
            UsageFactGrain.Model,
            fact => ResolveModel(fact.Model),
            session => ResolveModel(session.DominantModel),
            withProjectDisplayName: false,
            withDominantAgent: true,
            ct,
            withProvider: true));

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> GetRawModelNamesAsync(CancellationToken ct = default) =>
        Task.Run(() => GetRawModelNamesCoreAsync(ct));

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> GetHostsAsync(CancellationToken ct = default) =>
        Task.Run(async () =>
        {
            var weights = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var fact in await _store.GetUsageFactsAsync(ct))
            {
                AccumulateHost(weights, fact.Host, fact.TotalTokens);
            }

            foreach (var session in await _store.GetSessionFactsAsync(ct))
            {
                AccumulateHost(weights, session.Host, session.TotalTokens);
            }

            return (IReadOnlyList<string>)weights
                .OrderByDescending(pair => pair.Value)
                .ThenBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => pair.Key)
                .ToList();
        });

    private static void AccumulateHost(Dictionary<string, long> weights, string? host, long tokens)
    {
        if (tokens <= 0)
        {
            return;
        }

        var key = host ?? string.Empty;
        weights[key] = weights.GetValueOrDefault(key) + tokens;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<DimensionUsageRow>> GetProjectBreakdownAsync(UsageQueryFilter filter, CancellationToken ct = default) =>
        Task.Run(() => GetDimensionBreakdownAsync(filter, UsageFactGrain.Project, fact => fact.Project, session => session.Project, withProjectDisplayName: true, withDominantAgent: false, ct));

    /// <inheritdoc />
    public Task<IReadOnlyList<DimensionUsageRow>> GetDeviceBreakdownAsync(UsageQueryFilter filter, CancellationToken ct = default) =>
        Task.Run(() => GetDeviceBreakdownCoreAsync(filter, ct));

    private async Task<IReadOnlyList<DimensionUsageRow>> GetDeviceBreakdownCoreAsync(UsageQueryFilter filter, CancellationToken ct)
    {
        var scopedFacts = await GetScopedUsageFactsAsync(filter, ct);
        var sessions = await GetScopedSessionsAsync(filter, ct);
        return BuildDeviceBreakdown(scopedFacts, sessions);
    }

    /// <inheritdoc />
    public Task<SessionListResult> GetSessionsAsync(SessionListQuery query, CancellationToken ct = default) =>
        Task.Run(() => GetSessionsCoreAsync(query, ct));

    private async Task<SessionListResult> GetSessionsCoreAsync(SessionListQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var filter = query.Filter ?? new UsageQueryFilter();
        ValidateRange(filter);
        if (query.PageSize is { } requestedPageSize && requestedPageSize <= 0)
        {
            throw new ArgumentException(
                $"PageSize must be a positive number (got {requestedPageSize}); use null for no paging.", nameof(query));
        }

        var rows = (await GetScopedSessionsAsync(filter, ct)).Select(ToRow);

        var project = query.Project;
        if (!string.IsNullOrEmpty(project))
        {
            rows = rows.Where(row => string.Equals(row.Project, project, StringComparison.Ordinal));
        }

        var model = query.Model;
        if (!string.IsNullOrEmpty(model))
        {
            // 模型筛选在别名归一后的规范名空间比较（下拉选项来自模型维度聚合，同口径）；
            // 无映射时 ResolveModel 恒等，行为与原始名精确匹配一致。
            rows = rows.Where(row => string.Equals(ResolveModel(row.DominantModel), model, StringComparison.Ordinal));
        }

        var term = query.SearchTerm?.Trim();
        if (!string.IsNullOrEmpty(term))
        {
            rows = rows.Where(row => MatchesSearch(row, term));
        }

        var ordered = SortRows(rows.ToList(), query.SortBy, query.SortDescending);
        var sorted = ordered.ToList();
        var totalCount = sorted.Count;

        var page = Math.Max(1, query.Page);
        List<SessionListRow> pageRows;
        if (query.PageSize is { } pageSize)
        {
            // skip 用 long 防 (page-1)*pageSize 溢出（审查 P2）；skip 越过总数返回空页而非环绕。
            var skip = (long)(page - 1) * pageSize;
            pageRows = skip >= sorted.Count
                ? new List<SessionListRow>()
                : sorted.Skip((int)skip).Take(pageSize).ToList();
        }
        else
        {
            pageRows = sorted;
        }

        return new SessionListResult
        {
            Rows = pageRows,
            TotalCount = totalCount,
            Page = page,
            PageSize = query.PageSize,
        };
    }

    /// <inheritdoc />
    public Task<HourlyDistributionResult> GetHourlyDistributionAsync(UsageQueryFilter filter, CancellationToken ct = default) =>
        Task.Run(() => GetHourlyDistributionCoreAsync(filter, ct));

    /// <inheritdoc />
    public Task<HourlyDistributionResult> GetHourlyUsageDistributionAsync(UsageQueryFilter filter, CancellationToken ct = default) =>
        Task.Run(() => GetHourlyUsageDistributionCoreAsync(filter, ct));

    /// <inheritdoc />
    public Task<WeeklyRhythmResult> GetWeeklyRhythmAsync(UsageQueryFilter filter, CancellationToken ct = default) =>
        Task.Run(() => GetWeeklyRhythmCoreAsync(filter, ct));

    /// <inheritdoc />
    public Task<OverviewPageSnapshot> GetOverviewSnapshotAsync(UsageQueryFilter filter, CancellationToken ct = default) =>
        Task.Run(() => GetOverviewSnapshotCoreAsync(filter, ct));

    /// <summary>
    /// 复合快照核心（P0-2）：单次 facts 全表读 + 单次 sessions 全表读，KPI 当前/上一周期与
    /// Agent/设备/模型/项目聚合在同一份内存数据上换窗重筛、一次算完——替代页面加载的十余次全表重读。
    /// 线程模型同其余公共入口（Task.Run 边界）；校验与日序列上限一致（超限抛 ArgumentOutOfRange）。
    /// </summary>
    private async Task<OverviewPageSnapshot> GetOverviewSnapshotCoreAsync(UsageQueryFilter filter, CancellationToken ct)
    {
        ValidateRange(filter);
        var from = UsageQueryFilter.ParseDay(filter.FromDay);
        var to = UsageQueryFilter.ParseDay(filter.ToDay);
        if (from is { } fromDay && to is { } toDay
            && toDay.DayNumber - fromDay.DayNumber + 1 > UsageQueryFilter.MaxDailySeriesDays)
        {
            throw new ArgumentOutOfRangeException(
                nameof(filter),
                $"Daily series range {filter.FromDay}..{filter.ToDay} exceeds the {UsageQueryFilter.MaxDailySeriesDays}-day cap.");
        }

        var facts = await _store.GetUsageFactsAsync(ct);
        var sessions = await _store.GetSessionFactsAsync(ct);

        var scopedFacts = ScopeFacts(facts, filter).ToList();
        var scopedSessions = ScopeSessions(sessions, filter).ToList();
        var currentByDay = DailyFactsByDay(scopedFacts);
        var current = BuildKpiAggregate(currentByDay, scopedSessions);

        KpiPeriodComparison? previous = null;
        if (PreviousPeriodFilter(filter) is { } previousFilter)
        {
            var previousByDay = DailyFactsByDay(ScopeFacts(facts, previousFilter).ToList());
            var previousSessions = ScopeSessions(sessions, previousFilter).ToList();
            previous = BuildPreviousComparison(current, BuildKpiAggregate(previousByDay, previousSessions), previousFilter);
        }

        return new OverviewPageSnapshot
        {
            Kpi = new UsageKpiResult
            {
                TotalTokens = current.TotalTokens,
                CacheReadTokens = current.CacheReadTokens,
                Cost = current.Cost,
                SessionCount = current.SessionCount,
                CacheReadShare = current.CacheReadShare,
                PreviousPeriod = previous,
            },
            Daily = BuildDailyPoints(currentByDay, from, to),
            Agents = BuildDimensionBreakdown(
                scopedFacts, scopedSessions, UsageFactGrain.Agent,
                fact => fact.Agent, session => session.Agent,
                withProjectDisplayName: false, withDominantAgent: false, withProvider: false, withHosts: true),
            Devices = BuildDeviceBreakdown(scopedFacts, scopedSessions),
            Models = BuildDimensionBreakdown(
                scopedFacts, scopedSessions, UsageFactGrain.Model,
                fact => ResolveModel(fact.Model), session => ResolveModel(session.DominantModel),
                withProjectDisplayName: false, withDominantAgent: true, withProvider: true),
            Projects = BuildDimensionBreakdown(
                scopedFacts, scopedSessions, UsageFactGrain.Project,
                fact => fact.Project, session => session.Project,
                withProjectDisplayName: true, withDominantAgent: false, withProvider: false),
        };
    }

    private async Task<HourlyDistributionResult> GetHourlyDistributionCoreAsync(UsageQueryFilter filter, CancellationToken ct)
    {
        ValidateRange(filter);
        var sessions = await GetScopedSessionsAsync(filter, ct);

        var buckets = Enumerable.Range(0, 24).Select(hour => new HourBucketAccumulator(hour)).ToArray();
        long unknownSessionCount = 0;
        long unknownTotalTokens = 0;
        foreach (var session in sessions)
        {
            if (!HasMinuteLevelTimestamp(session.FirstSeenAt, _timeZone))
            {
                unknownSessionCount++;
                unknownTotalTokens += session.TotalTokens;
                continue;
            }

            buckets[TimeZoneInfo.ConvertTime(session.FirstSeenAt, _timeZone).Hour].Add(session);
        }

        return new HourlyDistributionResult
        {
            Hours = buckets.Select(bucket => bucket.ToBucket()).ToList(),
            UnknownSessionCount = unknownSessionCount,
            UnknownTotalTokens = unknownTotalTokens,
            TimeZoneId = _timeZone.Id,
        };
    }

    /// <summary>
    /// 按用量事件发生时间归桶的小时分布（单日趋势图）：聚合 facts 行自带的
    /// <see cref="UsageFact.Hourly"/>。每 (device, day) 先按既有粒度兜底取行集（与 KPI 同口径），
    /// 残差 = 行集总量 − 小时槽加总，保证「曲线 + unknown = KPI」。
    /// 窗口内完全没有小时槽（旧库 / 未升级设备 / CLI 日合计）时退回会话开始归因，
    /// 不让升级过渡期出现一张全零死图。
    /// </summary>
    private async Task<HourlyDistributionResult> GetHourlyUsageDistributionCoreAsync(UsageQueryFilter filter, CancellationToken ct)
    {
        ValidateRange(filter);
        var byDay = DailyFactsByDay(await GetScopedUsageFactsAsync(filter, ct));

        var inputTokens = new long[24];
        var outputTokens = new long[24];
        var cacheReadTokens = new long[24];
        var totalTokens = new long[24];
        var knownCosts = new decimal?[24];
        var unknownCosts = new bool[24];
        long dayTotalTokens = 0;
        var hasHourly = false;

        foreach (var rows in byDay.Values)
        {
            foreach (var row in rows)
            {
                dayTotalTokens += row.TotalTokens;
                if (row.Hourly is not { Count: > 0 } hourly)
                {
                    continue;
                }

                hasHourly = true;
                foreach (var slot in hourly)
                {
                    if (slot.Hour is < 0 or > 23)
                    {
                        continue; // 防御越界（写入侧只产出 0..23；越界不猜、不进桶）
                    }

                    inputTokens[slot.Hour] += slot.InputTokens;
                    outputTokens[slot.Hour] += slot.OutputTokens;
                    cacheReadTokens[slot.Hour] += slot.CacheReadTokens;
                    totalTokens[slot.Hour] += slot.TotalTokens;
                    if (slot.KnownCostUsd is { } cost)
                    {
                        knownCosts[slot.Hour] = (knownCosts[slot.Hour] ?? 0m) + cost;
                    }

                    unknownCosts[slot.Hour] |= slot.HasUnknownCost;
                }
            }
        }

        if (!hasHourly && dayTotalTokens > 0)
        {
            // 过渡兜底：库里还没有任何可归小时的用量（升级后尚未重扫 / 远端设备尚未升级）。
            // 用会话开始归因保住曲线的信息量，并由 Attribution 让页面标注真实口径。
            var legacy = await GetHourlyDistributionCoreAsync(filter, ct);
            return new HourlyDistributionResult
            {
                Hours = legacy.Hours,
                UnknownSessionCount = legacy.UnknownSessionCount,
                UnknownTotalTokens = legacy.UnknownTotalTokens,
                TimeZoneId = legacy.TimeZoneId,
                Attribution = HourlyAttributionMode.SessionStart,
            };
        }

        var buckets = new List<HourlyUsageBucket>(24);
        long hourlyTotalTokens = 0;
        for (var hour = 0; hour < 24; hour++)
        {
            hourlyTotalTokens += totalTokens[hour];
            buckets.Add(new HourlyUsageBucket
            {
                Hour = hour,
                SessionCount = 0,
                InputTokens = inputTokens[hour],
                OutputTokens = outputTokens[hour],
                CacheReadTokens = cacheReadTokens[hour],
                TotalTokens = totalTokens[hour],
                Cost = new AggregatedCost(knownCosts[hour], unknownCosts[hour]),
            });
        }

        return new HourlyDistributionResult
        {
            Hours = buckets,
            UnknownSessionCount = 0,
            UnknownTotalTokens = Math.Max(0, dayTotalTokens - hourlyTotalTokens),
            TimeZoneId = _timeZone.Id,
            Attribution = HourlyAttributionMode.RecordTimestamp,
        };
    }

    private async Task<WeeklyRhythmResult> GetWeeklyRhythmCoreAsync(UsageQueryFilter filter, CancellationToken ct)
    {
        ValidateRange(filter);
        var sessions = await GetScopedSessionsAsync(filter, ct);

        var sessionCounts = new long[7 * 24];
        var totalTokens = new long[7 * 24];
        long unknownSessionCount = 0;
        long unknownTotalTokens = 0;
        foreach (var session in sessions)
        {
            if (!HasMinuteLevelTimestamp(session.FirstSeenAt, _timeZone))
            {
                unknownSessionCount++;
                unknownTotalTokens += session.TotalTokens;
                continue;
            }

            var local = TimeZoneInfo.ConvertTime(session.FirstSeenAt, _timeZone);
            // 星期一 = 0（展示口径与打卡热力图的周一起一致；周日 DayOfWeek=0 环回到行 6）
            var index = (((int)local.DayOfWeek + 6) % 7) * 24 + local.Hour;
            sessionCounts[index]++;
            totalTokens[index] += session.TotalTokens;
        }

        return new WeeklyRhythmResult
        {
            Cells = Enumerable.Range(0, 7)
                .SelectMany(weekday => Enumerable.Range(0, 24).Select(hour => new WeeklyRhythmCell
                {
                    Weekday = weekday,
                    Hour = hour,
                    SessionCount = sessionCounts[weekday * 24 + hour],
                    TotalTokens = totalTokens[weekday * 24 + hour],
                }))
                .ToList(),
            UnknownSessionCount = unknownSessionCount,
            UnknownTotalTokens = unknownTotalTokens,
            TimeZoneId = _timeZone.Id,
        };
    }

    // ---- 读取与过滤 ----

    private async Task<List<UsageFact>> GetScopedUsageFactsAsync(UsageQueryFilter filter, CancellationToken ct)
    {
        return ScopeFacts(await _store.GetUsageFactsAsync(ct), filter).ToList();
    }

    /// <summary>facts 范围筛选（纯过滤，不发存储读）：复合快照在单次全表读上对当前/上一窗口复用。</summary>
    private IEnumerable<UsageFact> ScopeFacts(IEnumerable<UsageFact> facts, UsageQueryFilter filter)
    {
        foreach (var fact in facts)
        {
            if (string.IsNullOrWhiteSpace(fact.Day)
                || (filter.FromDay is { } from && string.CompareOrdinal(fact.Day, from) < 0)
                || (filter.ToDay is { } to && string.CompareOrdinal(fact.Day, to) > 0))
            {
                continue;
            }

            if (filter.Device is { } device
                && !string.Equals(fact.Device, device, StringComparison.Ordinal))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(filter.Agent)
                && !string.Equals(fact.Agent, filter.Agent, StringComparison.Ordinal))
            {
                continue;
            }

            // host 是唯一允许空串作为过滤值的维度：null = 不过滤，"" = 只看"未识别 / 直接用 CLI"。
            if (filter.Host is { } host
                && !string.Equals(fact.Host, host, StringComparison.Ordinal))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(filter.Project)
                && !string.Equals(fact.Project, filter.Project, StringComparison.Ordinal))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(filter.Model)
                && !string.Equals(ResolveModel(fact.Model), filter.Model, StringComparison.Ordinal))
            {
                continue;
            }

            yield return fact;
        }
    }

    private async Task<List<SessionFact>> GetScopedSessionsAsync(UsageQueryFilter filter, CancellationToken ct)
    {
        return ScopeSessions(await _store.GetSessionFactsAsync(ct), filter).ToList();
    }

    /// <summary>会话范围筛选（纯过滤，不发存储读；口径同 facts 侧）。</summary>
    private IEnumerable<SessionFact> ScopeSessions(IEnumerable<SessionFact> sessions, UsageQueryFilter filter)
    {
        foreach (var session in sessions)
        {
            if (filter.Device is { } device
                && !string.Equals(session.Device, device, StringComparison.Ordinal))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(filter.Agent)
                && !string.Equals(session.Agent, filter.Agent, StringComparison.Ordinal))
            {
                continue;
            }

            if (filter.Host is { } host
                && !string.Equals(session.Host, host, StringComparison.Ordinal))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(filter.Project)
                && !string.Equals(session.Project, filter.Project, StringComparison.Ordinal))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(filter.Model)
                && !string.Equals(ResolveModel(session.DominantModel), filter.Model, StringComparison.Ordinal))
            {
                continue;
            }

            // 会话归日口径：first_seen_at 换算查询时区的自然日后与范围比较（facts 不存本地日）。
            if (filter.FromDay is { } || filter.ToDay is { })
            {
                var day = LocalDay(session.FirstSeenAt);
                if (filter.FromDay is { } from && string.CompareOrdinal(day, from) < 0)
                {
                    continue;
                }

                if (filter.ToDay is { } to && string.CompareOrdinal(day, to) > 0)
                {
                    continue;
                }
            }

            yield return session;
        }
    }

    private async Task<Dictionary<string, List<UsageFact>>> GetDailyFactsByDayAsync(UsageQueryFilter filter, CancellationToken ct) =>
        DailyFactsByDay(await GetScopedUsageFactsAsync(filter, ct));

    private static Dictionary<string, List<UsageFact>> DailyFactsByDay(IEnumerable<UsageFact> facts)
    {
        // (device, day) 分组粒度兜底（relay 设计 §4.3 地雷 1）：每设备各自 full 优先/分解兜底后
        // 并成单日行集——扫描设备的 full 行不得压掉 CLI 设备同日的分解行（合并视图双算/漏算）。
        // 单机（行 Device 全为空串或同值）退化为按天分组，行为与收窄前逐位一致。
        // 键的存在本身承载"该日有 facts"（Flagged zero point：行都在但不计入日合计时，
        // 日点保持 HasData=true 值为 0，不塌缩成空洞）。
        var byDay = new Dictionary<string, List<UsageFact>>(StringComparer.Ordinal);
        foreach (var group in facts.GroupBy(fact => (fact.Device, fact.Day)))
        {
            if (!byDay.TryGetValue(group.Key.Day, out var list))
            {
                list = new List<UsageFact>();
                byDay[group.Key.Day] = list;
            }

            list.AddRange(ResolveDailyRows(group.ToList()));
        }

        return byDay;
    }

    /// <summary>
    /// 按日分组 → 日序列点：双端有界时补零展开每个自然日（日历窗口语义，D-002 定案——空日
    /// HasData=false 供 UI 图层辨识，稀疏数据的长间隔不画成连续花费）；无界范围只返回实际有数据的日期。
    /// </summary>
    private static List<DailyUsagePoint> BuildDailyPoints(
        Dictionary<string, List<UsageFact>> byDay,
        DateOnly? from,
        DateOnly? to)
    {
        var points = new List<DailyUsagePoint>();
        if (from is { } boundedFrom && to is { } boundedTo)
        {
            for (var day = boundedFrom; day <= boundedTo; day = day.AddDays(1))
            {
                var dayText = UsageQueryFilter.FormatDay(day);
                points.Add(BuildDailyPoint(dayText, byDay.GetValueOrDefault(dayText)));
            }
        }
        else
        {
            foreach (var day in byDay.Keys.OrderBy(day => day, StringComparer.Ordinal))
            {
                points.Add(BuildDailyPoint(day, byDay[day]));
            }
        }

        return points;
    }

    // ---- 日序列与 KPI ----

    /// <summary>
    /// 单设备单日行解析：有 full 粒度行只用 full 行（统一记录聚合，维度齐全）；否则用 Day 粒度行
    /// （CLI 源的日合计）。两者皆无返回空列表（该日在日合计口径下无数据；同日的其他分解行
    /// 不折算进日合计，对齐 <see cref="UsageFactsMapper.ToDailySummaries"/>）。
    /// 调用方必须传入单个 (device, day) 分组的行集——跨设备合并视图的兜底按 (device, day) 收口，
    /// 在这里按整日兜底会互相吞并（relay 设计 §4.3 地雷 1）。
    /// </summary>
    private static List<UsageFact> ResolveDailyRows(IReadOnlyList<UsageFact> dayRows)
    {
        var full = new List<UsageFact>();
        var dayGrain = new List<UsageFact>();
        foreach (var fact in dayRows)
        {
            if (fact.Grain == UsageFactGrain.Full)
            {
                full.Add(fact);
            }
            else if (fact.Grain == UsageFactGrain.Day)
            {
                dayGrain.Add(fact);
            }
        }

        return full.Count > 0 ? full : dayGrain;
    }

    private static DailyUsagePoint BuildDailyPoint(string day, List<UsageFact>? rows)
    {
        if (rows is null)
        {
            return new DailyUsagePoint { Day = day, Cost = AggregatedCost.Empty, HasData = false };
        }

        // rows 已是 (device, day) 分组兜底后的并集（见 DailyFactsByDay），直接累计，不得再兜底
        // ——再兜底会把 CLI 设备的 day 行在存在其他设备 full 行的合并日整组丢掉。
        // 键存在但行集为空 = "flagged zero point"（该日有 facts、均不计入日合计）。
        return new DailyUsagePoint
        {
            Day = day,
            InputTokens = rows.Sum(fact => fact.InputTokens),
            OutputTokens = rows.Sum(fact => fact.OutputTokens),
            CacheCreationTokens = rows.Sum(fact => fact.CacheCreationTokens),
            CacheReadTokens = rows.Sum(fact => fact.CacheReadTokens),
            TotalTokens = rows.Sum(fact => fact.TotalTokens),
            Cost = AggregatedCost.FromRowCosts(rows.Select(fact => fact.CostUsd)),
            HasData = true,
        };
    }

    private async Task<KpiAggregate> BuildKpiAggregateAsync(UsageQueryFilter filter, CancellationToken ct)
    {
        var byDay = DailyFactsByDay(await GetScopedUsageFactsAsync(filter, ct));
        var sessions = await GetScopedSessionsAsync(filter, ct);
        return BuildKpiAggregate(byDay, sessions);
    }

    /// <summary>上一周期等长回看窗口（KPI 与复合快照共用的单一来源）；无界范围返回 null。</summary>
    private static UsageQueryFilter? PreviousPeriodFilter(UsageQueryFilter filter)
    {
        if (filter.FromDay is not { } || filter.ToDay is not { })
        {
            return null;
        }

        var from = UsageQueryFilter.ParseDay(filter.FromDay)!.Value;
        var to = UsageQueryFilter.ParseDay(filter.ToDay)!.Value;
        var length = to.DayNumber - from.DayNumber + 1;
        return new UsageQueryFilter
        {
            FromDay = UsageQueryFilter.FormatDay(from.AddDays(-length)),
            ToDay = UsageQueryFilter.FormatDay(from.AddDays(-1)),
            Agent = filter.Agent,
            Model = filter.Model,
            Project = filter.Project,
            Device = filter.Device,
        };
    }

    private static KpiPeriodComparison BuildPreviousComparison(
        KpiAggregate current, KpiAggregate previous, UsageQueryFilter previousFilter) => new()
    {
        FromDay = previousFilter.FromDay!,
        ToDay = previousFilter.ToDay!,
        TotalTokens = previous.TotalTokens,
        Cost = previous.Cost,
        SessionCount = previous.SessionCount,
        CacheReadShare = previous.CacheReadShare,
        TotalTokensChange = MetricChange.From(current.TotalTokens, previous.TotalTokens),
        CostChange = MetricChange.From(current.Cost.KnownCostUsd, previous.Cost.KnownCostUsd),
        SessionCountChange = MetricChange.From(current.SessionCount, previous.SessionCount),
        CacheReadShareChange = MetricChange.From(current.CacheReadShare, previous.CacheReadShare),
    };

    /// <summary>KPI 聚合（纯计算，不发存储读）：复合快照在单次全表读上对当前/上一窗口复用。
    /// byDay 的行集已按 (device, day) 兜底（见 DailyFactsByDay），直接累计、不得再兜底。</summary>
    private static KpiAggregate BuildKpiAggregate(
        Dictionary<string, List<UsageFact>> byDay, IReadOnlyList<SessionFact> sessions)
    {
        long totalTokens = 0;
        long cacheReadTokens = 0;
        var cost = AggregatedCost.Empty;
        foreach (var dayRows in byDay.Values)
        {
            totalTokens += dayRows.Sum(fact => fact.TotalTokens);
            cacheReadTokens += dayRows.Sum(fact => fact.CacheReadTokens);
            cost = cost.Add(AggregatedCost.FromRowCosts(dayRows.Select(fact => fact.CostUsd)));
        }

        var cacheReadShare = totalTokens > 0 ? (decimal?)Math.Round((decimal)cacheReadTokens / totalTokens, 4) : null;
        return new KpiAggregate(totalTokens, cacheReadTokens, cost, sessions.Count, cacheReadShare);
    }

    private sealed record KpiAggregate(
        long TotalTokens,
        long CacheReadTokens,
        AggregatedCost Cost,
        long SessionCount,
        decimal? CacheReadShare);

    // ---- 维度聚合 ----

    private async Task<IReadOnlyList<DimensionUsageRow>> GetDimensionBreakdownAsync(
        UsageQueryFilter filter,
        string decompositionGrain,
        Func<UsageFact, string> factKey,
        Func<SessionFact, string> sessionKey,
        bool withProjectDisplayName,
        bool withDominantAgent,
        CancellationToken ct,
        bool withProvider = false,
        bool withHosts = false)
    {
        var scopedFacts = await GetScopedUsageFactsAsync(filter, ct);
        var sessions = await GetScopedSessionsAsync(filter, ct);
        return BuildDimensionBreakdown(
            scopedFacts, sessions, decompositionGrain, factKey, sessionKey,
            withProjectDisplayName, withDominantAgent, withProvider, withHosts);
    }

    /// <summary>
    /// 维度聚合（纯计算，不发存储读）：复合快照在单次全表读上复用。口径与拆分前逐位一致——
    /// 单日内 full 优先、CLI 分解日只取本维度分解行、键取 facts/会话并集、项目维度展示名歧义守卫、
    /// 占比分母取同范围全维度行。
    /// </summary>
    private IReadOnlyList<DimensionUsageRow> BuildDimensionBreakdown(
        IEnumerable<UsageFact> scopedFacts,
        IReadOnlyList<SessionFact> sessions,
        string decompositionGrain,
        Func<UsageFact, string> factKey,
        Func<SessionFact, string> sessionKey,
        bool withProjectDisplayName,
        bool withDominantAgent,
        bool withProvider,
        bool withHosts = false)
    {
        var factRowsByKey = new Dictionary<string, List<UsageFact>>(StringComparer.Ordinal);
        // 兜底按 (device, day) 收口（relay 设计 §4.3 地雷 1）：单设备单日内 full 优先，跨设备互不吞并。
        foreach (var dayGroup in scopedFacts.GroupBy(fact => (fact.Device, fact.Day)))
        {
            var dayRows = dayGroup.ToList();
            var full = dayRows.Where(fact => fact.Grain == UsageFactGrain.Full).ToList();
            // 单日内 full 优先；CLI 分解日只取本维度的分解行（Agent/Model/Project 粒度各有总 token 与成本，
            // 无 I/O 细分是 I-002 对 CLI 源的既有语义）。
            var usable = full.Count > 0 ? full : dayRows.Where(fact => fact.Grain == decompositionGrain).ToList();
            foreach (var fact in usable)
            {
                var key = factKey(fact);
                if (string.IsNullOrWhiteSpace(key))
                {
                    continue;
                }

                if (!factRowsByKey.TryGetValue(key, out var list))
                {
                    list = new List<UsageFact>();
                    factRowsByKey[key] = list;
                }

                list.Add(fact);
            }
        }

        var sessionCountByKey = new Dictionary<string, long>(StringComparer.Ordinal);
        var sessionDisplayByKey = new Dictionary<string, string>(StringComparer.Ordinal);
        // D-010 关联 Agent 列（契约演进定案）：与 SessionCount 同一批会话、同一个 sessionKey 分组，
        // 顺带按 Agent 计数——每模型每 Agent 一个 long，成本可忽略；其余维度不累计。
        var agentSessionsByKey = withDominantAgent
            ? new Dictionary<string, Dictionary<string, long>>(StringComparer.Ordinal)
            : null;
        foreach (var session in sessions)
        {
            var key = sessionKey(session);
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            sessionCountByKey[key] = sessionCountByKey.GetValueOrDefault(key) + 1;
            if (withProjectDisplayName
                && !sessionDisplayByKey.ContainsKey(key)
                && !string.IsNullOrWhiteSpace(session.ProjectDisplayName))
            {
                sessionDisplayByKey[key] = session.ProjectDisplayName;
            }

            if (agentSessionsByKey is { } agentMap && !string.IsNullOrWhiteSpace(session.Agent))
            {
                if (!agentMap.TryGetValue(key, out var agents))
                {
                    agents = new Dictionary<string, long>(StringComparer.Ordinal);
                    agentMap[key] = agents;
                }

                agents[session.Agent] = agents.GetValueOrDefault(session.Agent) + 1;
            }
        }

        // 键取并集：只有会话（无 facts 行）与只有 facts 行（无会话，如 CLI 源）都成行。
        var keys = factRowsByKey.Keys.Union(sessionCountByKey.Keys, StringComparer.Ordinal);
        var displayNames = withProjectDisplayName
            ? ResolveProjectDisplayNames(keys, factRowsByKey, sessionDisplayByKey)
            : null;

        var rows = new List<DimensionUsageRow>();
        foreach (var key in keys)
        {
            factRowsByKey.TryGetValue(key, out var list);
            var resolvedCost = list is null
                ? AggregatedCost.Empty
                : AggregatedCost.FromRowCosts(list.Select(fact => fact.CostUsd));

            // 主用 Agent：会话数最多的 Agent（并列取键序数最小，保证确定性）；无会话数据 → null（诚实）。
            string? dominantAgent = null;
            int? agentCount = null;
            if (agentSessionsByKey is { } map && map.TryGetValue(key, out var agents) && agents.Count > 0)
            {
                agentCount = agents.Count;
                dominantAgent = agents
                    .OrderByDescending(pair => pair.Value)
                    .ThenBy(pair => pair.Key, StringComparer.Ordinal)
                    .First().Key;
            }

            // provider（三元组第三元，仅模型维度）：facts 行自带的观测值去重——唯一值即本行的 provider，
            // 多个 provider 共用同一模型时留空 + 计数（展示层出「N 个」），无观测为 0（界面"—"）。
            var provider = string.Empty;
            var providerCount = 0;
            if (withProvider && list is not null)
            {
                var providers = new HashSet<string>(StringComparer.Ordinal);
                foreach (var fact in list)
                {
                    if (!string.IsNullOrWhiteSpace(fact.Provider))
                    {
                        providers.Add(fact.Provider);
                    }
                }

                providerCount = providers.Count;
                provider = providers.Count == 1 ? providers.First() : string.Empty;
            }

            // 宿主拆分（仅 Agent 维度）：把本 Agent 的 token 按 host 汇总，给界面出"Cindy x% · 本机 y%"。
            var hosts = Array.Empty<HostUsageSplit>();
            if (withHosts && list is not null)
            {
                hosts = list
                    .GroupBy(fact => fact.Host ?? string.Empty, StringComparer.Ordinal)
                    .Select(group => new HostUsageSplit(group.Key, group.Sum(fact => fact.TotalTokens)))
                    .OrderByDescending(split => split.TotalTokens)
                    .ThenBy(split => split.Host, StringComparer.Ordinal)
                    .ToArray();
            }

            rows.Add(new DimensionUsageRow
            {
                Key = key,
                // 仅项目维度填充展示名（歧义守卫后，恒非空）；Agent / 模型维度为 null（Key 即展示名）。
                DisplayName = displayNames?.GetValueOrDefault(key),
                SessionCount = sessionCountByKey.GetValueOrDefault(key),
                InputTokens = list?.Sum(fact => fact.InputTokens) ?? 0,
                OutputTokens = list?.Sum(fact => fact.OutputTokens) ?? 0,
                CacheCreationTokens = list?.Sum(fact => fact.CacheCreationTokens) ?? 0,
                CacheReadTokens = list?.Sum(fact => fact.CacheReadTokens) ?? 0,
                TotalTokens = list?.Sum(fact => fact.TotalTokens) ?? 0,
                Cost = resolvedCost,
                DominantAgent = dominantAgent,
                AgentCount = agentCount,
                Provider = provider,
                ProviderCount = providerCount,
                Hosts = hosts,
            });
        }

        // 占比分母取同范围全维度行（分母为 0 时 null，不伪造 0）；成本占比只在已知成本口径上比较。
        var scopeTotalTokens = rows.Sum(row => (decimal)row.TotalTokens);
        decimal? scopeKnownCost = null;
        foreach (var row in rows)
        {
            if (row.Cost.KnownCostUsd is { } known)
            {
                scopeKnownCost = (scopeKnownCost ?? 0m) + known;
            }
        }

        return rows
            .Select(row => new DimensionUsageRow
            {
                Key = row.Key,
                DisplayName = row.DisplayName,
                SessionCount = row.SessionCount,
                InputTokens = row.InputTokens,
                OutputTokens = row.OutputTokens,
                CacheCreationTokens = row.CacheCreationTokens,
                CacheReadTokens = row.CacheReadTokens,
                TotalTokens = row.TotalTokens,
                Cost = row.Cost,
                DominantAgent = row.DominantAgent,
                AgentCount = row.AgentCount,
                Provider = row.Provider,
                ProviderCount = row.ProviderCount,
                Hosts = row.Hosts,
                TokenShare = scopeTotalTokens > 0 ? (decimal?)Math.Round(row.TotalTokens / scopeTotalTokens, 4) : null,
                CostShare = scopeKnownCost is { } denominator and > 0
                             && !row.Cost.HasUnknownCost
                             && row.Cost.KnownCostUsd is { } known
                    ? (decimal?)Math.Round(known / denominator, 4)
                    : null,
            })
            .OrderByDescending(row => row.TotalTokens)
            .ThenBy(row => row.Key, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// 设备维度聚合（纯计算，不发存储读）：按既有 (device, day) 粒度兜底解析行求和——
    /// 每设备单日 full 优先、缺 full 的 CLI 日只取 Day 行（与 KPI / <see cref="DailyFactsByDay"/>
    /// 同一批行），因此 Σ设备 = KPI 合计，不是重新分摊。会话数按 <see cref="SessionFact.Device"/>
    /// 归组；键取 facts/会话并集（只有会话的设备以 0 token 成行）。
    /// 空设备键（历史无主行）跳过：设备视图只在同步开启且 ≥2 台真实设备时出现。
    /// </summary>
    private static IReadOnlyList<DimensionUsageRow> BuildDeviceBreakdown(
        IEnumerable<UsageFact> scopedFacts,
        IReadOnlyList<SessionFact> sessions)
    {
        var factRowsByDevice = new Dictionary<string, List<UsageFact>>(StringComparer.Ordinal);
        foreach (var group in scopedFacts.GroupBy(fact => (fact.Device, fact.Day)))
        {
            if (string.IsNullOrWhiteSpace(group.Key.Device))
            {
                continue;
            }

            var usable = ResolveDailyRows(group.ToList());
            if (usable.Count == 0)
            {
                continue;
            }

            if (!factRowsByDevice.TryGetValue(group.Key.Device, out var list))
            {
                list = new List<UsageFact>();
                factRowsByDevice[group.Key.Device] = list;
            }

            list.AddRange(usable);
        }

        var sessionCountByDevice = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var session in sessions)
        {
            if (string.IsNullOrWhiteSpace(session.Device))
            {
                continue;
            }

            sessionCountByDevice[session.Device] = sessionCountByDevice.GetValueOrDefault(session.Device) + 1;
        }

        var keys = factRowsByDevice.Keys.Union(sessionCountByDevice.Keys, StringComparer.Ordinal);
        var rows = new List<DimensionUsageRow>();
        foreach (var key in keys)
        {
            factRowsByDevice.TryGetValue(key, out var list);
            rows.Add(new DimensionUsageRow
            {
                Key = key,
                SessionCount = sessionCountByDevice.GetValueOrDefault(key),
                InputTokens = list?.Sum(fact => fact.InputTokens) ?? 0,
                OutputTokens = list?.Sum(fact => fact.OutputTokens) ?? 0,
                CacheCreationTokens = list?.Sum(fact => fact.CacheCreationTokens) ?? 0,
                CacheReadTokens = list?.Sum(fact => fact.CacheReadTokens) ?? 0,
                TotalTokens = list?.Sum(fact => fact.TotalTokens) ?? 0,
                Cost = list is null
                    ? AggregatedCost.Empty
                    : AggregatedCost.FromRowCosts(list.Select(fact => fact.CostUsd)),
            });
        }

        var scopeTotalTokens = rows.Sum(row => (decimal)row.TotalTokens);
        decimal? scopeKnownCost = null;
        foreach (var row in rows)
        {
            if (row.Cost.KnownCostUsd is { } known)
            {
                scopeKnownCost = (scopeKnownCost ?? 0m) + known;
            }
        }

        return rows
            .Select(row => new DimensionUsageRow
            {
                Key = row.Key,
                SessionCount = row.SessionCount,
                InputTokens = row.InputTokens,
                OutputTokens = row.OutputTokens,
                CacheCreationTokens = row.CacheCreationTokens,
                CacheReadTokens = row.CacheReadTokens,
                TotalTokens = row.TotalTokens,
                Cost = row.Cost,
                TokenShare = scopeTotalTokens > 0 ? (decimal?)Math.Round(row.TotalTokens / scopeTotalTokens, 4) : null,
                CostShare = scopeKnownCost is { } denominator and > 0
                             && !row.Cost.HasUnknownCost
                             && row.Cost.KnownCostUsd is { } known
                    ? (decimal?)Math.Round(known / denominator, 4)
                    : null,
            })
            .OrderByDescending(row => row.TotalTokens)
            .ThenBy(row => row.Key, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// 项目展示名归一化（路径末段，采集层同式）+ 歧义守卫（对齐 I-025"宁可显示原始也不猜"）：
    /// 同一结果集内 ≥2 个不同原始路径归一化出相同展示名时，这些路径全部退回显示原始路径，
    /// 绝不把不同项目合并成一行；无候选展示名的路径同样显示原始路径。展示名候选优先取
    /// usage_facts 的 project_display_name（存储读取序确定），缺失时取 session_facts 的值。
    /// </summary>
    private static Dictionary<string, string> ResolveProjectDisplayNames(
        IEnumerable<string> keys,
        Dictionary<string, List<UsageFact>> factRowsByKey,
        Dictionary<string, string> sessionDisplayByKey)
    {
        var candidates = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            var fromFacts = factRowsByKey.TryGetValue(key, out var list)
                ? list.Select(fact => fact.ProjectDisplayName)
                    .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name))
                : null;
            var candidate = fromFacts
                ?? (sessionDisplayByKey.TryGetValue(key, out var fromSession) ? fromSession : null);
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                candidates[key] = candidate;
            }
        }

        // 碰撞检测用 ordinal-ignore-case（审查 P2）：/work/Tools 与 /work/tools 在大小写不敏感的
        // 本地文件系统上是同一路径，仅 ordinal 逐位比较会漏判歧义。语义保持"碰撞即全部退回原始
        // 路径，绝不合并"——与 I-025 模型名归一化守卫（ordinal，归一化已折叠大小写）相比，这里的
        // 检测范围更宽，因为路径末段不做归一化折叠。
        var ambiguous = candidates
            .GroupBy(pair => pair.Value, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return keys.ToDictionary(
            key => key,
            key => candidates.TryGetValue(key, out var name) && !ambiguous.Contains(name) ? name : key,
            StringComparer.Ordinal);
    }

    // ---- 会话列表 ----

    private static SessionListRow ToRow(SessionFact session) => new()
    {
        SessionId = session.SessionId,
        Agent = session.Agent,
        Host = session.Host,
        Project = session.Project,
        ProjectDisplayName = session.ProjectDisplayName,
        DominantModel = session.DominantModel,
        FirstSeenAt = session.FirstSeenAt,
        LastSeenAt = session.LastSeenAt,
        InputTokens = session.InputTokens,
        OutputTokens = session.OutputTokens,
        CacheCreationTokens = session.CacheCreationTokens,
        CacheCreationEphemeral5mTokens = session.CacheCreationEphemeral5mTokens,
        CacheCreationEphemeral1hTokens = session.CacheCreationEphemeral1hTokens,
        CacheReadTokens = session.CacheReadTokens,
        TotalTokens = session.TotalTokens,
        CostUsd = session.CostUsd,
    };

    /// <summary>搜索词命中：模型列对原始名与别名归一名都匹配（规范名可搜到原始名不同的会话，
    /// 原始名也保留可搜——会话行显示的是原始名）。</summary>
    private bool MatchesSearch(SessionListRow row, string term) =>
        row.SessionId.Contains(term, StringComparison.OrdinalIgnoreCase)
        || row.Agent.Contains(term, StringComparison.OrdinalIgnoreCase)
        || row.Host.Contains(term, StringComparison.OrdinalIgnoreCase)
        || row.Project.Contains(term, StringComparison.OrdinalIgnoreCase)
        || row.ProjectDisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)
        || row.DominantModel.Contains(term, StringComparison.OrdinalIgnoreCase)
        || (!string.Equals(row.DominantModel, ResolveModel(row.DominantModel), StringComparison.Ordinal)
            && ResolveModel(row.DominantModel).Contains(term, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 原始模型名候选清单（绕过别名归一，映射录入的源必须是映射前的名字）：
    /// usage_facts 的模型键 + 会话 dominant_model 取并集，权重 = facts TotalTokens 之和 +
    /// 会话 TotalTokens 之和，降序排列让常用名排在候选列表前面（平局按名称序数稳定）。
    /// </summary>
    private async Task<IReadOnlyList<string>> GetRawModelNamesCoreAsync(CancellationToken ct)
    {
        var weights = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var fact in await _store.GetUsageFactsAsync(ct))
        {
            var model = fact.Model;
            if (string.IsNullOrWhiteSpace(model) || fact.TotalTokens <= 0)
            {
                continue;
            }

            weights[model] = weights.GetValueOrDefault(model) + fact.TotalTokens;
        }

        foreach (var session in await _store.GetSessionFactsAsync(ct))
        {
            var model = session.DominantModel;
            if (string.IsNullOrWhiteSpace(model) || session.TotalTokens <= 0)
            {
                continue;
            }

            weights[model] = weights.GetValueOrDefault(model) + session.TotalTokens;
        }

        return weights
            .OrderByDescending(pair => pair.Value)
            .ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => pair.Key)
            .ToList();
    }
    /// <summary>排序：主键按查询声明，平局键恒为 SessionId（序数）保证分页稳定。</summary>
    private static IOrderedEnumerable<SessionListRow> SortRows(List<SessionListRow> rows, SessionSortField sortBy, bool descending)
    {
        IOrderedEnumerable<SessionListRow> ordered = sortBy switch
        {
            SessionSortField.TotalTokens => descending
                ? rows.OrderByDescending(row => row.TotalTokens)
                : rows.OrderBy(row => row.TotalTokens),
            // 未知成本（null）视为最小值：降序时排在已知成本之后，不折 0 参与比较。
            SessionSortField.Cost => descending
                ? rows.OrderByDescending(row => row.CostUsd ?? decimal.MinValue)
                : rows.OrderBy(row => row.CostUsd ?? decimal.MinValue),
            _ => descending
                ? rows.OrderByDescending(row => row.LastSeenAt)
                : rows.OrderBy(row => row.LastSeenAt),
        };
        return ordered.ThenBy(row => row.SessionId, StringComparer.Ordinal);
    }

    // ---- 时间口径 ----

    private string LocalDay(DateTimeOffset timestamp) =>
        TimeZoneInfo.ConvertTime(timestamp, _timeZone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// 分钟级时间精度判定（I-029 小时分布，规则与已知边界见 <see cref="HourlyDistributionResult"/>）。
    /// 规则实现与采集侧共用 <see cref="UsageTimestampPrecision"/>，不在这里另写一份。
    /// </summary>
    internal static bool HasMinuteLevelTimestamp(DateTimeOffset timestamp, TimeZoneInfo timeZone) =>
        UsageTimestampPrecision.IsMinuteLevel(timestamp, timeZone);

    private static void ValidateRange(UsageQueryFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (!filter.IsRangeValid)
        {
            throw new ArgumentException(
                $"FromDay ({filter.FromDay}) must not be after ToDay ({filter.ToDay}).", nameof(filter));
        }

        if (filter.FromDay is { } from && UsageQueryFilter.ParseDay(from) is null)
        {
            throw new ArgumentException($"FromDay '{from}' is not a yyyy-MM-dd date.", nameof(filter));
        }

        if (filter.ToDay is { } to && UsageQueryFilter.ParseDay(to) is null)
        {
            throw new ArgumentException($"ToDay '{to}' is not a yyyy-MM-dd date.", nameof(filter));
        }
    }

    /// <summary>小时分布的单桶累加器（成本按 <see cref="AggregatedCost"/> 契约合并）。</summary>
    private sealed class HourBucketAccumulator
    {
        private readonly int _hour;
        private decimal? _knownCost;
        private bool _hasUnknownCost;

        public HourBucketAccumulator(int hour)
        {
            _hour = hour;
        }

        public long SessionCount { get; private set; }

        public long InputTokens { get; private set; }

        public long OutputTokens { get; private set; }

        public long CacheReadTokens { get; private set; }

        public long TotalTokens { get; private set; }

        public void Add(SessionFact session)
        {
            SessionCount++;
            InputTokens += session.InputTokens;
            OutputTokens += session.OutputTokens;
            CacheReadTokens += session.CacheReadTokens;
            TotalTokens += session.TotalTokens;
            if (session.CostUsd is { } cost)
            {
                _knownCost = (_knownCost ?? 0m) + cost;
            }
            else
            {
                // 会话成本 null = 会话内全部记录成本未知（I-002 行语义），按未知标记并入。
                _hasUnknownCost = true;
            }
        }

        public HourlyUsageBucket ToBucket() => new()
        {
            Hour = _hour,
            SessionCount = SessionCount,
            InputTokens = InputTokens,
            OutputTokens = OutputTokens,
            CacheReadTokens = CacheReadTokens,
            TotalTokens = TotalTokens,
            Cost = new AggregatedCost(_knownCost, _hasUnknownCost),
        };
    }
}
