namespace Tokenmetry.Cli.Output;

using Tokenmetry.Core.Models;

/// <summary>CLI 的 JSON 契约（投影 DTO 而非直接序列化 Core 记录，避免把计算属性带出去）。</summary>
public sealed record DailyRowDto(
    string Date,
    long InputTokens,
    long OutputTokens,
    long CacheCreationTokens,
    long CacheReadTokens,
    long TotalTokens,
    decimal? CostUsd,
    bool CostUnknown);

public sealed record DailyReportDto(
    IReadOnlyList<DailyRowDto> Days,
    DailyRowDto Total,
    int UnpricedModelCount);

public sealed record PeriodComparisonDto(
    string FromDay,
    string ToDay,
    long TotalTokens,
    decimal? CostUsd,
    long SessionCount,
    decimal? CacheReadShare);

public sealed record SummaryDto(
    long TotalTokens,
    decimal? CostUsd,
    bool CostUnknown,
    long SessionCount,
    long CacheReadTokens,
    decimal? CacheReadShare,
    PeriodComparisonDto? PreviousPeriod);

public sealed record DimensionRowDto(
    string Key,
    string Display,
    long SessionCount,
    long TotalTokens,
    decimal? CostUsd,
    bool CostUnknown,
    decimal? TokenShare);

public sealed record DimensionReportDto(IReadOnlyList<DimensionRowDto> Rows);

public sealed record SessionRowDto(
    string SessionId,
    string Agent,
    string Host,
    string Model,
    string Project,
    DateTimeOffset FirstSeenAt,
    DateTimeOffset LastSeenAt,
    long TotalTokens,
    decimal? CostUsd,
    bool CostUnknown);

public sealed record SessionReportDto(IReadOnlyList<SessionRowDto> Rows, long TotalCount);

public sealed record HourBucketDto(int Hour, long TotalTokens, decimal? CostUsd, bool CostUnknown);

public sealed record HourlyReportDto(
    IReadOnlyList<HourBucketDto> Hours,
    long UnknownTotalTokens,
    string Attribution,
    string TimeZoneId);

public sealed record TodayDto(SummaryDto Summary, DimensionReportDto Agents);

public sealed record OfflineStatusDto(
    string Status,
    string DataDirectory,
    bool DatabaseInitialized,
    string? DeviceId,
    string? DeviceName,
    DateTimeOffset? LastPushedAt,
    long LastPullSeq);

public sealed record DoctorReportDto(
    string DataDirectory,
    string SettingsFile,
    string CacheDbPath,
    bool DatabasePresent,
    string? DeviceId,
    string? DeviceName,
    bool SyncEnabled,
    string? SyncEndpoint,
    bool SyncTokenSet,
    bool SyncConfigured,
    string? RelayHealth);
