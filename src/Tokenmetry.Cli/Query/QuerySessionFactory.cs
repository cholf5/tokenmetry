namespace Tokenmetry.Cli.Query;

using Tokenmetry.Core.Models;
using Tokenmetry.Core.Services;
using Tokenmetry.Infrastructure.Cache;
using Tokenmetry.Infrastructure.Configuration;

/// <summary>
/// 查询会话工厂（设计 §3.2）：库不存在直接返回 null（查询不建库），存在则执行幂等迁移并以
/// 与桌面端相同的模型目录（用户覆盖 + 别名）构造 <see cref="UsageQueryService"/>。
/// </summary>
public static class QuerySessionFactory
{
    public static async Task<QuerySession?> OpenAsync(
        AppPaths paths, AppSettings settings, CancellationToken ct)
    {
        if (!File.Exists(paths.CacheDbPath))
        {
            return null;
        }

        var store = new SqliteUsageStore(paths.CacheDbPath);
        await store.InitializeAsync(ct);

        var catalog = new ModelCatalog(
            remoteSource: null,
            ModelCatalog.MergeUserDefinitions(settings),
            settings.ModelAliases);
        var query = new UsageQueryService(store, modelNameResolver: catalog);
        return new QuerySession(store, query, settings);
    }
}
