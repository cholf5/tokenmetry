using Tokenmetry.Core.Models;
using Tokenmetry.Reconciliation.Tests.CCUsageCli;
using Tokenmetry.Reconciliation.Tests.Comparison;
using Tokenmetry.Reconciliation.Tests.Support;

namespace Tokenmetry.Reconciliation.Tests;

/// <summary>
/// TC-001（Qwen 侧，I-011）：仓库内 Qwen fixture（合成 projects/*/chats/*.jsonl）上，自研链路
/// （QwenCodeAdapter → PricingEngine 内置快照 → 按 UTC 日聚合）与 golden
/// （ccusage 20.1.3 qwen daily --json --offline，QWEN_DATA_DIR 钉住 fixture，录制命令见
/// fixtures/golden/README.md）在容差内一致。qwen daily 输出形状与 claude 相同
/// （modelBreakdowns 逐模型带 cost），golden 复用 claude DTO。
/// fixture 语义覆盖：projects/&lt;p&gt;/chats/&lt;f&gt;.jsonl 三段布局过滤（transcripts/ 与 chats/deep/
/// 不发现）、user 行与无标记行预过滤、坏 JSON 行、usageMetadata null/非对象（"oops"）/全零拒绝、
/// totalTokenCount 恰等四桶和（no-op 兜底边界）、candidates 缺失时 total 缺口补 output、
/// 同内容键跨文件 first-wins 去重、双项目双日。
/// 20.1.3 起 cached 含在 prompt、thinking 含在 candidates（#2377）；fixture 仍规避
/// 「candidates 已知且 total 有余量」的行——余量在 CLI 只计入 total，本仓库并入 OutputTokens
/// （既有 fail-loud 分歧），该语义由 Infrastructure 单测覆盖。
/// </summary>
public class QwenFixtureReconciliationTests
{
    [Fact]
    public async Task Fixture_chain_matches_cli_golden_within_tolerance()
    {
        var golden = CcusageGoldenFiles.LoadQwen(FixturePaths.QwenGoldenPath);
        var ours = await UsageChainAggregator.AggregateQwenAsync(FixturePaths.QwenRoot);

        // 链路健康检查：布局过滤与预过滤生效、坏行显式计数、去重折叠一条。
        ours.Diagnostics.Status.Should().Be(JsonlScanStatus.Partial, "存在坏 JSON 行与被拒记录");
        ours.Diagnostics.FilesDiscovered.Should().Be(4, "仅 projects/*/chats/*.jsonl 三段布局（transcripts/ 与 chats/deep/ 不发现）");
        ours.Diagnostics.MalformedLines.Should().Be(1, "chat-b 的坏 JSON 行");
        ours.Diagnostics.InvalidRecords.Should().Be(4, "全零 usage + usageMetadata null + usageMetadata 非对象 + user 行带 usageMetadata");
        ours.Diagnostics.DuplicateRecords.Should().Be(1, "dupe-chat 与 chat-a 的同内容键记录 first-wins 折叠");
        ours.Diagnostics.LinesSkipped.Should().Be(1, "chat-a 的 user 行无 usageMetadata 标记");
        ours.RecordCount.Should().Be(4, "chat-a 1 + chat-b 1 + chat-c 2（dupe-chat 折叠）");
        ours.UnpricedModels.Should().BeEmpty("qwen3-coder-plus 由新增 qwen 快照段覆盖");

        var modelReport = ReconciliationComparator.Compare(
            golden.ModelEntries, ours.ModelEntries, goldenLabel: GoldenLabel(), oursLabel: OursLabel());
        var totalReport = ReconciliationComparator.Compare(
            golden.TotalEntries, ours.TotalEntries, goldenLabel: GoldenLabel(), oursLabel: OursLabel());

        modelReport.HasDifferences.Should().BeFalse(modelReport.Render());
        totalReport.HasDifferences.Should().BeFalse(totalReport.Render());
    }

    [Fact]
    public async Task Fixture_exercises_layout_fallback_and_dedup_semantics()
    {
        var ours = await UsageChainAggregator.AggregateQwenAsync(FixturePaths.QwenRoot);

        // 02-23：chat-a（prompt 100 - cached 5 → 95/50/5）+ chat-b（prompt 200 - cached 20，
        // candidates 100 被 total-prompt 80 截断） + dupe-chat（同内容键折叠）。
        var first = ours.TotalEntries.Single(entry => entry.Date == "2026-02-23");
        first.InputTokens.Should().Be(275);
        first.OutputTokens.Should().Be(130);
        first.CacheCreationTokens.Should().Be(0);
        first.CacheReadTokens.Should().Be(25);
        first.TotalTokens.Should().Be(430);

        // 02-24：chat-c 记录一（candidates 缺失、total 40 > prompt 10 → 缺口补 output 30）
        // + 记录二（prompt 300 - cached 100 → 200/150/100）。
        var second = ours.TotalEntries.Single(entry => entry.Date == "2026-02-24");
        second.InputTokens.Should().Be(210);
        second.OutputTokens.Should().Be(180, "30（total 缺口补入）+ 150");
        second.CacheReadTokens.Should().Be(100);
        second.TotalTokens.Should().Be(490);

        // 记录内容：模型口径跨日合计（ModelEntries 为 日期×模型 粒度）。
        ours.ModelEntries.Where(entry => entry.Model == "qwen3-coder-plus")
            .Sum(entry => entry.TotalTokens).Should().Be(920);
    }

    // Qwen golden 用 20.1.3 录制（其余 fixture 仍 20.0.29），标签只引用文件名，避免版本误导。
    private static string GoldenLabel() => $"golden({Path.GetFileName(FixturePaths.QwenGoldenPath)})";

    private static string OursLabel() => "自研链路(QwenCodeAdapter+PricingEngine)";
}
