<div align="center">

  <img src="docs/app-icon.png" width="96" alt="Tokenmetry" />

# Tokenmetry

**打开就知道 AI 编程花了多少钱、是否异常、钱花在哪。**

Tokenmetry 是一款 Windows / macOS / Linux 桌面应用：直读你各个 AI 编程 Agent 留在本机的日志——
Claude Code、Codex、ZCode 等 20 个源——增量落进 SQLite，聚成一套替你选好的固定视图。默认零网络、
数据不上传（跨设备同步是显式 opt-in 的例外），每个成本数字都能与 ccusage 对账。

[![CI](https://github.com/cholf5/tokenmetry/actions/workflows/ci.yml/badge.svg)](https://github.com/cholf5/tokenmetry/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/cholf5/tokenmetry)](https://github.com/cholf5/tokenmetry/releases/latest)
![.NET](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
[![Website](https://img.shields.io/badge/website-tokenmetry.app-1d9e79)](https://tokenmetry.app)
[![License: AGPL-3.0](https://img.shields.io/badge/License-AGPL--3.0-blue.svg)](LICENSE)

[English](README.md) | **简体中文**

</div>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/overview-zh-dark.png">
    <img src="docs/screenshots/overview-zh-light.png" alt="Tokenmetry 总览视图：总 Token、估算成本、会话数、缓存读取占比四张 KPI 卡，按日 Token 趋势图，Agent 与 Token 类型环形图" width="880" />
  </picture>
</p>

## 为什么做这个

每个 Agent 一套日志：JSONL、会话快照、SQLite……格式不同、位置不同，混用时你根本说不清今天烧了
多少钱。Tokenmetry 把它们全部只读收进来——零配置自动探测，不 spawn 外部进程。

`ccusage` 每次全量重扫日志，冷启动动辄几十秒（[实测分析](docs/chore/why-ccusage-so-slow.md)）。
Tokenmetry 按文件 mtime 与大小记账，变更才重扫，增量落进本地 SQLite——窗口打开，数字就在。

而估算就是估算，没法核对的数字只是猜。所以成本被当作正确性指标来做：逐日、逐模型，与 ccusage CLI
对账（[见下文](#数字可对账)）。缺价模型显示**未知**——绝不折零、不混进合计。

## 界面一览

9 个固定视图：总览、会话明细、Agent 统计、模型统计、项目统计、时间分析、成本分析、数据与计价、
设置。不做插件、不做布局自定义——视图是替你选好的，时间范围与 Agent / 模型 / 项目三维筛选贯穿
所有视图。

<div align="center">
  <table>
    <tr>
      <td><img src="docs/screenshots/views-sessions-zh-dark.png" alt="会话明细视图：按会话逐行列出 Agent、模型、项目、Token 与成本，可搜索筛选" width="420" /></td>
      <td><img src="docs/screenshots/views-models-zh-dark.png" alt="模型统计视图：各模型 Token 与成本占比，缺价模型标「未知」" width="420" /></td>
    </tr>
    <tr>
      <td><img src="docs/screenshots/views-cost-zh-dark.png" alt="成本分析视图：成本 KPI、成本口径三行与环比变化" width="420" /></td>
      <td><img src="docs/screenshots/views-pricing-zh-dark.png" alt="数据与计价视图：各数据源状态与记录数，以及模型价格目录" width="420" /></td>
    </tr>
  </table>
</div>

它还常驻托盘——今日 Token、估算成本、缓存命中一眼可见，实时速率跟踪，成本异常以徽章标出：

<p align="center">
  <img src="docs/screenshots/tray-zh-dark.png" alt="托盘快捷信息窗：今日 Token、估算成本、缓存命中 KPI，输入/输出/缓存构成与主要 Agent" width="300" />
</p>

## 它做什么

<table>
  <tr><td width="220"><strong>20 个数据源只读直读</strong></td><td>零配置自动探测本地日志与数据库——JSONL/JSON 流式解析，或 SQLite 只读连接；不 spawn 外部进程。</td></tr>
  <tr><td><strong>增量采集</strong></td><td>按文件 mtime/大小记账，变更才重扫；重复运行不产生重复记录，文件删除后记录随之移除。</td></tr>
  <tr><td><strong>成本可审计</strong></td><td>日志自带 costUSD 直接采用；缺价模型显示「未知」，不计入成本合计。</td></tr>
  <tr><td><strong>三级定价回退</strong></td><td>用户覆盖 → models.dev 后台刷新（TTL 24 小时，永不阻塞 UI）→ 随应用内置的价格快照。</td></tr>
  <tr><td><strong>托盘常驻</strong></td><td>弹层即见今日 Token、花费与实时速率；成本异常以徽章标出。</td></tr>
  <tr><td><strong>CSV 导出 + 全局筛选</strong></td><td>时间范围、Agent、模型、项目四维筛选贯穿所有视图。</td></tr>
  <tr><td><strong>跨设备同步（显式 opt-in）</strong></td><td>可选的中继同步把每台机器的聚合用量并为一个账号视图——不开启就零网络，关闭即回落纯本机（<a href="docs/selfhost.md">一条 docker run 自建</a>）。自建中继还能给朋友签发独立账号，自带只读榜单页 <code>/leaderboard</code> 看月度 Token 榜与金额榜（只有 opt-in 账号出现），并提供运营者 token 保护的 <code>/admin</code> 成员管理页。官方网页榜单与官方中继尚未上线，见<a href="docs/release/known-limitations.md">已知限制</a>。</td></tr>
  <tr><td><strong>明暗双主题，10 种界面语言</strong></td><td>简体/繁体中文、英、日、韩、葡（BR）、俄、西、德、法——运行时即时切换，默认跟随系统。</td></tr>
  <tr><td><strong>诚实的空态</strong></td><td>无数据时显示支持的 Agent 清单与重扫按钮，不甩堆栈。</td></tr>
</table>

## 数据源

全部为只读访问（JSONL/JSON 流式解析，或 SQLite 只读连接），支持环境变量覆盖数据目录：

| Agent | 读取方式 | Agent | 读取方式 |
|---|---|---|---|
| Claude Code | JSONL 直读 | Kimi Code | JSONL 直读 |
| Codex CLI | JSONL 直读 | Amp | 线程 JSON |
| ZCode | SQLite 只读 | Droid (Factory) | 会话快照 JSON |
| DSH | zstd 会话日志 | Hermes | SQLite 只读 |
| GitHub Copilot CLI | events.jsonl + otel | Kilo | SQLite 只读 |
| OpenCode | SQLite 只读 | Codebuff | chat-messages JSON |
| Gemini CLI | JSON / JSONL | pi-agent | 会话目录 |
| Qwen Code | JSONL 直读 | OpenClaw | SQLite + 双格式 |
| Goose | SQLite 只读 | Antigravity | SQLite 多根去重 |
| Grok | updates.jsonl | Cindy | pi 会话目录 |

Cindy 只接 Pi runtime：用它启动的 Claude Code / Codex 会话仍计入各自 Agent；网关回填的 0 成本按
「未知」处理，不折零；同一份会话文件只出一份账，不双算。

## 私有 Agent / 插件

官方支持列表之外的 Agent，可以用随仓库分发的本地 SDK 接入。插件是一个 `.tkmplugin` 包（C#
程序集 + `plugin.json`），在「**数据与计价 → 插件**」里手动安装后，其用量会像内置 Agent 一样
出现在现有视图里。插件是本地第三方代码，权限与 Tokenmetry 相同——只安装来自可信来源的包。
用户侧说明见 [插件指南](docs/plugins.md)。

- 作者指南：[`plugin-sdk/README.md`](plugin-sdk/README.md)
- 交给工程师或 AI 的完整工作流：[`plugin-sdk/SKILL.md`](plugin-sdk/SKILL.md)

## 安装

从 [Releases](https://github.com/cholf5/tokenmetry/releases/latest) 下载。每次打 tag，CI 都会
产出三平台安装包：

- **Windows x64** —— 安装器（推荐：按用户安装，带快捷方式与卸载器，应用内静默升级）或便携 zip
- **macOS** —— Apple Silicon / Intel 各一个 `.app`（Native AOT，含插件宿主）
- **Linux x64** —— 单文件二进制 zip（含 `plugin-host/`）
- **自建同步中继（Linux x64）** —— `Tokenmetry-relay-linux-x64.tar.gz`：Native AOT 自包含服务器，
  解包即跑、目标机不需要 .NET；见 [docs/selfhost.md](docs/selfhost.md)
- **无头 Linux CLI（x64 / arm64）** —— `tkm-linux-x64.tar.gz` / `tkm-linux-arm64.tar.gz`：
  Native AOT 采集器，服务器上不需要图形界面与 .NET；见[无头 CLI](docs/headless-cli.md)

文件名不带版本号（版本以 Release tag 为准），体积以 Releases 页为准。

所有形态都支持应用内一键更新：发现新版本后主窗顶部出横幅，点「立即更新」走下载进度条并按
SHA-256 校验，再点「重启并更新」——安装版走静默安装；便携版与 Linux 就地把主程序与
`plugin-host/` 作为整体替换（任一失败整套回滚），macOS 替换整个 `.app` 后自动重开。目标目录
不可写时退回「下载 + 在文件管理器中显示」，不会把「装不动」变成「更不了」。

**macOS 首次打开需放行一次**（应用未签名，且 macOS 26 上右键「打开」已经不管用了）：要么在
「系统设置 → 隐私与安全性 → 仍要打开」里放行，要么一行命令省掉全部麻烦：

```bash
xattr -cr /Applications/Tokenmetry.app
```

Windows 会被 SmartScreen 拦一次（→「更多信息」→「仍要运行」）。两者的完整步骤见
[已知限制](docs/release/known-limitations.md)第 9 条。

**从源码运行**——需要 [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)，且本机
用过上表任一 Agent（有本地日志）：

```bash
git clone https://github.com/cholf5/tokenmetry.git
cd tokenmetry
dotnet run --project src/Tokenmetry.App
```

**无图形界面的 Linux 服务器**——用 `tkm` 常驻采集并上报，见[无头 CLI](docs/headless-cli.md)。

## 数字可对账

自研链路（JSONL / SQLite 直读 → 统一 usage 记录 → 自有定价引擎 → UTC 自然日聚合）与
`npx ccusage@20.0.29` 逐日 × 逐模型对账：

- tokens 五分量精确一致——输入、输出、缓存写入、缓存读取、合计；
- 真实数据实测（本机 Codex：19 个文件 / 2,931 条记录），cost 全期**逐分钱一致**：$101.3856438；
- 对账测试只解析提交进仓库的 golden JSON，离线可重复。口径逐项对齐规则（costUSD 优先、`-fast`
  剥价、消息去重、cumulative 守卫等）见
  [`docs/reconciliation/2026-10-11-reconciliation.md`](docs/reconciliation/2026-10-11-reconciliation.md)。

## 隐私

SQLite 只存**聚合事实与配置**，不存 prompt、代码、会话内容。所有数据留在本机（Windows 为
`%LOCALAPPDATA%\Tokenmetry\`，macOS / Linux 为用户数据目录）。默认的网络触点只有 models.dev
价格刷新与应用内更新检查。跨设备同步是显式 opt-in 的例外：关闭 = 零出站请求；开启后过线的也只有
聚合事实行与设备元数据，去往你选择的中继（[自建指南](docs/selfhost.md)）。

## 已知限制

宁可写成文字，也不假装没有（[完整清单](docs/release/known-limitations.md)）：

- 所有包均未签名——Windows 的 SmartScreen 与 macOS 的 Gatekeeper 首次会各拦一次。
- 某源读失败会被静默吞掉：界面仍显示正常，但该源可能少算。这是发版后的第一优先级。
- 改过系统时区（或经历夏令时切换）后，某些日子可能双算。
- 一条坏时间戳能让 Kimi 或 DSH 整源停摆，直到移走坏文件。
- 应用内更新要求 Release 附带 `<资产名>.sha256`：没有校验文件就拒绝替换（镜像前缀是第三方，
  宁可不更新也不执行来路不明的包）。

## 架构与开发

```
Tokenmetry.Core             模型 · 适配器接口 · 查询/定价/异常检测 · 内置价格快照
        ▲
Tokenmetry.Infrastructure   20 源适配器 · SQLite facts 存储（schema_migrations 顺序迁移）
                            · ModelsDev 定价客户端 · ccusage CLI 对账集成
        ▲
Tokenmetry.App              Avalonia UI（Semi 主题）· 9 视图 · DI · 托盘 · i18n
```

三层严格单向依赖。新增一个数据源 = Core 接口 + Infrastructure 适配器 + DI 注册 + fixture 测试。
面向 AI Agent 的工程约定（架构边界、i18n/设计令牌纪律、命名史陷阱）见 [`AGENTS.md`](AGENTS.md)。

```bash
dotnet build Tokenmetry.sln     # 构建
dotnet test  Tokenmetry.sln     # 全部测试
```

.NET 11 / C# / Avalonia 12；1,600+ 测试（xUnit + FluentAssertions），UI 层跑在 Avalonia Headless
上，无需显示器。改解析、计价或聚合口径之前，先读
[对账文档](docs/reconciliation/2026-10-11-reconciliation.md)——与 ccusage 的逐项对齐表在那里。

## 路线图

| 里程碑 | 内容 | 状态 |
|---|---|---|
| v0.1–v0.2 | 真实数据 Dashboard、Reports、CSV 导出、Settings | ✅ |
| v0.3 | 自主采集引擎（Claude/Codex 直读、facts 存储、定价引擎、对账测试） | ✅ |
| v0.3.5 | 多源覆盖（20 源适配器全部落地） | ✅ |
| v0.4 | UI 原型落地（Semi 主题 + 三栏外壳 + 9 视图 + 图表） | ✅ |
| v0.3.1–v0.3.2 | Windows 安装器 + 应用内静默升级；安装器切 Native AOT | ✅ |
| v0.9 | 发布自动化（tag 触发三平台 CI 打包 + Releases + 应用内更新检查） | ✅ |
| v0.5 | 常驻体验（通知去重、预算阈值、自启、刷新可靠性） | 规划 |
| v1.0 | 稳定发布（Windows 安装器 ✅，macOS 公证 ⬜） | 进行中 |

完整方向见 [`docs/kanban/roadmap.md`](docs/kanban/roadmap.md)，任务卡片看板见
[`docs/kanban/board.md`](docs/kanban/board.md)。

## 参与贡献

欢迎提 Issue 或 PR——bug、价格不对、用着别扭的地方，或者想看的功能，都欢迎。如果你常用的 AI
编程工具还没有适配器，也欢迎直接动手加一个：新增数据源是固定套路（见[架构与开发](#架构与开发)），
工程约定见 [`AGENTS.md`](AGENTS.md)。

## License

以 **AGPL-3.0-or-later** 发布（全文见 [`LICENSE`](LICENSE)）。你可以自由地使用、学习、修改和再
分发本项目，包括在公司内部日常使用；修改后的版本无论以何种形式提供——分发安装包，还是仅作为
网络服务运行——都必须以相同许可证开放完整源代码。需要在不满足 AGPL 义务的场景下闭源集成，欢迎
通过 GitHub Issues 联系作者单独协商商业授权。

「Tokenmetry」名称与应用图标属于项目品牌标识，不在本许可证授权范围内；再分发衍生版本时请更换
品牌，或明确标注为非官方版本。
