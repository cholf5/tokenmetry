namespace Tokenmetry.Reconciliation.Tests.Support;

/// <summary>对账测试资源路径：fixtures（Claude/Codex/Copilot/OpenCode 合成日志）与 golden（CLI 录制输出）。</summary>
public static class FixturePaths
{
    private const string ClaudeGoldenFileName = "claude-fixture-daily-v20.0.29.json";

    private const string ClaudeProxyGoldenFileName = "claude-proxy-fixture-daily-v20.1.1.json";

    private const string CodexGoldenFileName = "codex-fixture-daily-v20.0.29.json";

    private const string CopilotGoldenFileName = "copilot-fixture-daily-v20.0.29.json";

    private const string OpenCodeGoldenFileName = "opencode-fixture-daily-v20.0.29.json";

    private const string GooseGoldenFileName = "goose-fixture-daily-v20.0.29.json";

    private const string HermesGoldenFileName = "hermes-fixture-daily-v20.0.29.json";

    private const string KiloGoldenFileName = "kilo-fixture-daily-v20.0.29.json";

    private const string GeminiGoldenFileName = "gemini-fixture-daily-v20.0.29.json";

    private const string AmpGoldenFileName = "amp-fixture-daily-v20.0.29.json";

    private const string DroidGoldenFileName = "droid-fixture-daily-v20.0.29.json";

    // Qwen 自 2026-11-20 #2377 起改变 token 归属（cached 含在 prompt、thinking 含在 candidates），
    // 旧 20.0.29 golden 不再适用；固定用 20.1.3 录制的 golden。
    private const string QwenGoldenFileName = "qwen-fixture-daily-v20.1.3.json";

    private const string KimiGoldenFileName = "kimi-fixture-daily-v20.0.29.json";

    private const string CodebuffGoldenFileName = "codebuff-fixture-daily-v20.0.29.json";

    private const string PiGoldenFileName = "pi-fixture-daily-v20.0.29.json";

    private const string GrokGoldenFileName = "grok-fixture-daily-v20.0.29.json";

    private const string OpenClawGoldenFileName = "openclaw-fixture-daily-v20.0.29.json";

    private const string AntigravityGoldenFileName = "antigravity-fixture-daily-v20.0.29.json";

    public static string Root { get; } = Path.Combine(AppContext.BaseDirectory, "fixtures");

    /// <summary>Claude fixture 配置目录（内含 projects/），供 CLAUDE_CONFIG_DIR 等价使用。</summary>
    public static string ClaudeRoot => Path.Combine(Root, "claude");

    /// <summary>Claude 代理网关多 block 响应 fixture（20.1.x 响应链口径，golden 用 20.1.1 录制）。</summary>
    public static string ClaudeProxyRoot => Path.Combine(Root, "claude-proxy");

    /// <summary>Codex fixture home（内含 sessions/），供 CODEX_HOME 等价使用。</summary>
    public static string CodexRoot => Path.Combine(Root, "codex");

    /// <summary>Copilot fixture home（内含 session-state/），供 COPILOT_HOME 等价使用（I-008）。</summary>
    public static string CopilotRoot => Path.Combine(Root, "copilot");

    /// <summary>OpenCode fixture 数据目录（内含 opencode.db），供 OPENCODE_DATA_DIR 等价使用（I-009）。</summary>
    public static string OpenCodeRoot => Path.Combine(Root, "opencode");

    /// <summary>Goose fixture 根目录（内含 data/sessions/sessions.db），供 GOOSE_PATH_ROOT 等价使用（I-012）。</summary>
    public static string GooseRoot => Path.Combine(Root, "goose");

    /// <summary>Hermes fixture home（内含 state.db），供 HERMES_HOME 等价使用（I-016）。</summary>
    public static string HermesRoot => Path.Combine(Root, "hermes");

    /// <summary>Kilo fixture 数据目录（内含 kilo.db），供 KILO_DATA_DIR 等价使用（I-017）。</summary>
    public static string KiloRoot => Path.Combine(Root, "kilo");

    /// <summary>Gemini fixture 数据目录（内含 project-*/chats 日志），供 GEMINI_DATA_DIR 等价使用（I-010）。</summary>
    public static string GeminiRoot => Path.Combine(Root, "gemini");

    /// <summary>Amp fixture 数据目录（内含 threads/T-*.json），供 AMP_DATA_DIR 等价使用（I-014）。</summary>
    public static string AmpRoot => Path.Combine(Root, "amp");

    /// <summary>Droid fixture 会话目录（内含 *.settings.json），供 DROID_SESSIONS_DIR 等价使用（I-015）。</summary>
    public static string DroidRoot => Path.Combine(Root, "droid");

    /// <summary>Qwen fixture 数据目录（内含 projects/*/chats 日志），供 QWEN_DATA_DIR 等价使用（I-011）。</summary>
    public static string QwenRoot => Path.Combine(Root, "qwen");

    /// <summary>Kimi fixture 数据目录（内含 sessions/**/wire.jsonl 与 config.json），供 KIMI_DATA_DIR 等价使用（I-013）。</summary>
    public static string KimiRoot => Path.Combine(Root, "kimi");

    /// <summary>Codebuff fixture 数据目录（内含 projects/**/chat-messages.json），供 CODEBUFF_DATA_DIR 等价使用（I-018）。</summary>
    public static string CodebuffRoot => Path.Combine(Root, "codebuff");

    /// <summary>pi fixture 数据目录（内含 sessions/**&#47;*.jsonl），供 PI_AGENT_DIR 等价使用（I-019）。</summary>
    public static string PiRoot => Path.Combine(Root, "pi", "sessions");

    /// <summary>Grok fixture 数据目录（内含 sessions/**&#47;updates.jsonl），供 GROK_HOME 等价使用（I-022）。</summary>
    public static string GrokRoot => Path.Combine(Root, "grok");

    /// <summary>OpenClaw fixture 数据目录（内含 sessions/**&#47;*.jsonl 与 agents/*/agent/openclaw-agent.sqlite），供 OPENCLAW_DIR 等价使用（I-020）。</summary>
    public static string OpenClawRoot => Path.Combine(Root, "openclaw");

    /// <summary>Antigravity fixture 数据目录（内含 conversations/**&#47;*.db），供 ANTIGRAVITY_DATA_DIR 等价使用（I-021）。</summary>
    public static string AntigravityRoot => Path.Combine(Root, "antigravity");

    public static string GoldenDir => Path.Combine(Root, "golden");

    public static string ClaudeGoldenPath => Path.Combine(GoldenDir, ClaudeGoldenFileName);

    public static string ClaudeProxyGoldenPath => Path.Combine(GoldenDir, ClaudeProxyGoldenFileName);

    public static string CodexGoldenPath => Path.Combine(GoldenDir, CodexGoldenFileName);

    public static string CopilotGoldenPath => Path.Combine(GoldenDir, CopilotGoldenFileName);

    public static string OpenCodeGoldenPath => Path.Combine(GoldenDir, OpenCodeGoldenFileName);

    public static string GooseGoldenPath => Path.Combine(GoldenDir, GooseGoldenFileName);

    public static string HermesGoldenPath => Path.Combine(GoldenDir, HermesGoldenFileName);

    public static string KiloGoldenPath => Path.Combine(GoldenDir, KiloGoldenFileName);

    public static string GeminiGoldenPath => Path.Combine(GoldenDir, GeminiGoldenFileName);

    public static string AmpGoldenPath => Path.Combine(GoldenDir, AmpGoldenFileName);

    public static string DroidGoldenPath => Path.Combine(GoldenDir, DroidGoldenFileName);

    public static string QwenGoldenPath => Path.Combine(GoldenDir, QwenGoldenFileName);

    public static string KimiGoldenPath => Path.Combine(GoldenDir, KimiGoldenFileName);

    public static string CodebuffGoldenPath => Path.Combine(GoldenDir, CodebuffGoldenFileName);

    public static string PiGoldenPath => Path.Combine(GoldenDir, PiGoldenFileName);

    public static string GrokGoldenPath => Path.Combine(GoldenDir, GrokGoldenFileName);

    public static string OpenClawGoldenPath => Path.Combine(GoldenDir, OpenClawGoldenFileName);

    public static string AntigravityGoldenPath => Path.Combine(GoldenDir, AntigravityGoldenFileName);
}
