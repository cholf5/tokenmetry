namespace Tokenmetry.Infrastructure.Tests.LocalIngestion;

using Tokenmetry.Core.Models;
using Tokenmetry.Core.Services;
using Tokenmetry.Infrastructure.Cache;
using Tokenmetry.Infrastructure.LocalIngestion;

/// <summary>
/// 20 源装配的单一出处（无头 CLI 设计 §4.3）：CLI 与 SmokeScan 都通过工厂接线，
/// 不允许在调用方各自手抄适配器清单。
/// </summary>
public sealed class LocalIngestionPipelineFactoryTests
{
    [Fact]
    public async Task Create_BuildsPipelineWithAllBuiltInSources()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tokenmetry-test-{Guid.NewGuid():N}.db");
        var store = new SqliteUsageStore(path);
        await store.InitializeAsync();
        var registry = new IngestionScanRegistry();

        _ = LocalIngestionPipelineFactory.Create(new AppSettings(), store, registry);

        Assert.Equal(20, registry.RegisteredSources.Count);
    }
}
