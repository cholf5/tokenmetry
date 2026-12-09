using System.Text.Json;
using Tokenmetry.Core.Abstractions;
using Tokenmetry.Core.Models;
using Tokenmetry.Core.Services;
using Tokenmetry.Infrastructure.Jsonl;

namespace Tokenmetry.Infrastructure.ClaudeCodeJsonl;

/// <summary>
/// Claude Code JSONL 直读适配器：目录发现 → 文件枚举 → 行解析 → 消息级去重 → 统一记录 + 诊断计数。
/// 增量扫描、记账、去重与诊断状态由各 agent 适配器共享的 <see cref="IncrementalJsonlScanner"/> 承担
/// （I-004 起与 Codex 适配器共用）；本类只保留 Claude 特有的目录定位与行解析规则。
/// 重复运行同一目录不会产生重复记录；文件被删除后其记录随之移除。
/// 实例持有扫描状态，非线程安全；I-005 起以单例接入 App DI（并发由 LocalIngestionDataSource 串行化）。
/// </summary>
public class ClaudeCodeJsonlAdapter : IClaudeCodeJsonlAdapter
{
    private readonly string? _configuredRoot;
    private readonly ClaudeCodeLogLocator _locator;
    private readonly ClaudeCodeJsonlLineParser _lineParser;
    private readonly IncrementalJsonlScanner _scanner;
    private readonly IngestionScanRegistry? _scanRegistry;

    public ClaudeCodeJsonlAdapter(
        string? configuredRoot = null,
        ClaudeCodeLogLocator? locator = null,
        ClaudeCodeJsonlLineParser? lineParser = null,
        ClaudeUsageRecordDeduper? deduper = null,
        Func<string, TextReader>? readerFactory = null,
        IngestionScanRegistry? scanRegistry = null)
    {
        _configuredRoot = configuredRoot;
        _locator = locator ?? new ClaudeCodeLogLocator();
        _lineParser = lineParser ?? new ClaudeCodeJsonlLineParser();
        _scanRegistry = scanRegistry;
        _scanner = new IncrementalJsonlScanner(readerFactory, deduper);
    }

    public async Task<ClaudeCodeScanResult> ScanAsync(CancellationToken ct = default)
    {
        var roots = _locator.ResolveRoots(_configuredRoot);
        var files = ClaudeCodeLogLocator.EnumerateUsageFiles(roots);
        var output = await _scanner.ScanAsync(files, ParseFileAsync, ct, ReportProgress);

        return new ClaudeCodeScanResult
        {
            Roots = roots,
            Records = output.Records,
            Diagnostics = output.Diagnostics,
        };
    }

    /// <summary>I-046：源内进行中进度进注册表（AgentName 键与管道完成登记一致）。</summary>
    private void ReportProgress(int processed, int discovered) =>
        _scanRegistry?.ReportScanProgress(ClaudeCodeJsonlLineParser.AgentName, processed, discovered);

    private async Task<JsonlFileParseOutcome> ParseFileAsync(string path, TextReader reader, CancellationToken ct)
    {
        var records = new List<UsageRecord>();
        var linesSkipped = 0;
        var malformedLines = 0;
        var invalidRecords = 0;

        var (fileSessionId, projectPath) = ClaudeCodeJsonlLineParser.ExtractSessionParts(path);
        // 响应链状态按转录文件独立（与 ccusage 20.1.x 每份转录一份状态一致）：
        // 同一次响应的多个 content block 分散在多行，只有整份文件的行序才能还原链。
        var responseChain = new ClaudeResponseChainTracker(fileSessionId);

        while (await reader.ReadLineAsync(ct) is { } line)
        {
            var carriesUsage = line.Contains(ClaudeCodeJsonlLineParser.UsageMarker, StringComparison.Ordinal);
            // 响应链只需要 uuid/parentUuid 存在的行；其余行（queue-operation、summary 等）照旧跳过。
            // usage 行同样带 parentUuid，但它按 Block 处理，不当作 Link。
            var mayLink = line.Contains(ClaudeCodeJsonlLineParser.ParentUuidMarker, StringComparison.Ordinal);
            if (!carriesUsage && !mayLink)
            {
                linesSkipped++;
                continue;
            }

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(line);
            }
            catch (JsonException)
            {
                if (carriesUsage)
                {
                    malformedLines++;
                }
                else
                {
                    // 响应链只是可选证据：非 usage 行损坏不影响记账，按跳过处理，
                    // 不把诊断状态染成 Partial（半行写入在下次扫描会重新读到）。
                    linesSkipped++;
                }

                continue;
            }

            using (document)
            {
                if (carriesUsage)
                {
                    // 命中字符串标记 ≠ usage 事件：工具输出/附件里嵌的 "usage":{ 会被廉价
                    // 预过滤拉进来，解析器拒绝是正确的，但这不是「无效 usage 记录」。
                    // 计入 invalid 会让整个源的诊断状态长期停在 Partial（真实数据冒烟定位）。
                    if (!ClaudeCodeJsonlLineParser.HasUsagePayload(document.RootElement))
                    {
                        linesSkipped++;
                        continue;
                    }

                    var record = _lineParser.Parse(document.RootElement, fileSessionId, projectPath, path);
                    if (record is null)
                    {
                        invalidRecords++;
                        continue;
                    }

                    // ccusage 的 NullContract：Claude Code 用「usage 全零 + speed 显式 null」
                    // 写错误/拒绝/中断合成记录；ccusage 静默丢弃、不产生日桶。这里同样跳过，
                    // 但不当成无效记录（否则真实数据会把源长期染成 Partial）。带真实用量的
                    // null-speed 行仍保留，属 §6 有意分歧。
                    if (record.TotalTokens == 0
                        && ClaudeCodeJsonlLineParser.HasExplicitNullSpeed(document.RootElement))
                    {
                        linesSkipped++;
                        continue;
                    }

                    record.ResponseChainIndex = responseChain.TrackUsage(document.RootElement, record);
                    records.Add(record);
                }
                else
                {
                    responseChain.TrackLink(document.RootElement);
                    linesSkipped++;
                }
            }
        }

        return new JsonlFileParseOutcome(records, FilesRead: 1, linesSkipped, malformedLines, invalidRecords, Interrupted: false);
    }
}
