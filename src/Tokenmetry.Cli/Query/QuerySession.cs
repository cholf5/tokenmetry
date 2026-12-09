namespace Tokenmetry.Cli.Query;

using Tokenmetry.Core.Abstractions;
using Tokenmetry.Core.Models;
using Tokenmetry.Core.Services;

/// <summary>只读查询的装配结果：同一份 store 上解析设备名与跑聚合，不涉及 daemon。</summary>
public sealed record QuerySession(IUsageStore Store, UsageQueryService Query, AppSettings Settings);
