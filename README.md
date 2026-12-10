<div align="center">

  <img src="docs/app-icon.png" width="96" alt="Tokenmetry" />

# Tokenmetry

**Open it and know what your AI coding costs.**

Tokenmetry is a desktop app for Windows, macOS and Linux that reads the local logs your coding
agents already write — Claude Code, Codex, ZCode and 17 more — indexes them incrementally into a
local SQLite store, and lays usage and cost out in a fixed set of views. It stays offline by default —
nothing is uploaded unless you turn on opt-in cross-device sync — and every cost figure can be
checked against ccusage.

[![CI](https://github.com/cholf5/tokenmetry/actions/workflows/ci.yml/badge.svg)](https://github.com/cholf5/tokenmetry/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/cholf5/tokenmetry)](https://github.com/cholf5/tokenmetry/releases/latest)
![.NET](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
[![Website](https://img.shields.io/badge/website-tokenmetry.app-1d9e79)](https://tokenmetry.app)
[![License: AGPL-3.0](https://img.shields.io/badge/License-AGPL--3.0-blue.svg)](LICENSE)

**English** | [简体中文](README.zh-CN.md)

</div>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/overview-en-dark.png">
    <img src="docs/screenshots/overview-en-light.png" alt="Tokenmetry overview: KPI cards for total tokens, estimated cost, sessions and cache-read share; a daily token trend; agent and token-type donuts" width="880" />
  </picture>
</p>

## Why another usage tool

Every agent keeps its own log: JSONL here, session snapshots there, a SQLite database elsewhere.
Use two or three of them and you honestly cannot say what today cost. Tokenmetry reads them all —
read-only, auto-detected, zero config.

`ccusage` re-parses every log on every run, and a cold start can take tens of seconds
([measurements](docs/chore/why-ccusage-so-slow.md)). Tokenmetry tracks files by mtime and size,
re-reads only what changed, and lands results incrementally in SQLite — the numbers are ready when
the window opens.

And an estimate you cannot verify is just a guess. So cost is treated as a correctness target: day
by day, model by model, Tokenmetry's numbers reconcile against the ccusage CLI
([see below](#check-the-numbers)). Models without prices show **unknown** — they are never zeroed
into totals.

## A look inside

Nine fixed views: Overview, Sessions, Agents, Models, Projects, Time, Cost, Data & pricing,
Settings. No plugins, no layout customization — the views are chosen for you, and time-range,
agent, model and project filters run through all of them.

<div align="center">
  <table>
    <tr>
      <td><img src="docs/screenshots/views-sessions-en-dark.png" alt="Sessions view: a searchable table of agent, model, project, tokens and cost per session" width="420" /></td>
      <td><img src="docs/screenshots/views-models-en-dark.png" alt="Models view: token and cost shares per model, with unpriced models marked unknown" width="420" /></td>
    </tr>
    <tr>
      <td><img src="docs/screenshots/views-cost-en-dark.png" alt="Cost analysis: cost KPIs, the three-line cost methodology and period deltas" width="420" /></td>
      <td><img src="docs/screenshots/views-pricing-en-dark.png" alt="Data & pricing view: per-source status and record counts, plus the model price catalog" width="420" /></td>
    </tr>
  </table>
</div>

It also lives in the tray — today's tokens, estimated cost and cache-hit rate at a glance, live
rate tracking, and a badge when spend looks abnormal:

<p align="center">
  <img src="docs/screenshots/tray-en-dark.png" alt="Tray popover: today's tokens, estimated cost, cache-hit KPIs, input/output/cache mix and top agents" width="300" />
</p>

## What it does

<table>
  <tr><td width="230"><strong>20 data sources, read-only</strong></td><td>Auto-detected local logs and databases — streaming JSONL/JSON parsers or read-only SQLite connections. No external processes are spawned.</td></tr>
  <tr><td><strong>Incremental ingestion</strong></td><td>Files are tracked by mtime and size; only changes get re-read. Re-runs never duplicate records, and deleted files drop out of the store.</td></tr>
  <tr><td><strong>Costs you can audit</strong></td><td>costUSD carried by the logs is used as-is; unpriced models show "unknown" and stay out of cost totals.</td></tr>
  <tr><td><strong>Three-tier pricing</strong></td><td>Your overrides → a models.dev refresh in the background (24 h TTL, never blocks the UI) → a price snapshot bundled with the app.</td></tr>
  <tr><td><strong>Tray-resident</strong></td><td>Today's tokens, spend and live rate in the popover; abnormal spend raises a badge.</td></tr>
  <tr><td><strong>CSV export + global filters</strong></td><td>Time range, agent, model and project filters carry across every view.</td></tr>
  <tr><td><strong>Cross-device sync (opt-in)</strong></td><td>Optional relay sync unions every machine's aggregated usage into one account view — nothing leaves the machine until you enable it, and closing it drops back to local-only (<a href="docs/selfhost.md">self-host in one docker run</a>). A self-hosted relay can also issue separate accounts for friends, serves a read-only leaderboard page at <code>/leaderboard</code> for the monthly token and cost boards (opt-in accounts only), and has a token-gated <code>/admin</code> page for member management. The official web boards and official relay are not live yet; see <a href="docs/release/known-limitations.md">known limitations</a>.</td></tr>
  <tr><td><strong>Light & dark, 10 languages</strong></td><td>English, Simplified/Traditional Chinese, Japanese, Korean, Portuguese (BR), Russian, Spanish, German, French — switchable at runtime, follow-system by default.</td></tr>
  <tr><td><strong>An honest empty state</strong></td><td>With no data, the app shows the supported-agent list and a rescan button, not a stack trace.</td></tr>
</table>

## Data sources

All 20 are read-only (streamed JSONL/JSON parsing, or read-only SQLite connections), with
environment-variable overrides for data directories:

| Agent | How it reads | Agent | How it reads |
|---|---|---|---|
| Claude Code | JSONL files | Kimi Code | JSONL files |
| Codex CLI | JSONL files | Amp | JSON thread files |
| ZCode | SQLite (read-only) | Droid (Factory) | session snapshot JSON |
| DSH | session logs (zstd JSONL) | Hermes | SQLite (read-only) |
| GitHub Copilot CLI | events.jsonl + otel | Kilo | SQLite (read-only) |
| OpenCode | SQLite (read-only) | Codebuff | chat-messages JSON |
| Gemini CLI | JSON / JSONL | pi-agent | session directories |
| Qwen Code | JSONL files | OpenClaw | SQLite + dual formats |
| Goose | SQLite (read-only) | Antigravity | SQLite, multi-root dedup |
| Grok | updates.jsonl | Cindy | pi session dirs |

Cindy covers the Pi runtime only: sessions it starts for Claude Code / Codex still count toward
those agents; zero-cost entries backfilled by its gateway count as unknown, never zero; and one
session file is billed once, never twice.

## Private agents / plugins

For agents outside that list, Tokenmetry ships a small local SDK. A plugin is a `.tkmplugin`
package (a C# assembly + `plugin.json`) that you install by hand from **Data & pricing →
Plugins**; its usage then appears in the existing views just like a built-in agent. Plugins are
local third-party code with the same permissions as Tokenmetry — install only from sources you
trust. See [the user guide](docs/plugins.md).

- Authoring guide: [`plugin-sdk/README.md`](plugin-sdk/README.md)
- End-to-end workflow for you or your AI: [`plugin-sdk/SKILL.md`](plugin-sdk/SKILL.md)

## Install

Grab a package from [Releases](https://github.com/cholf5/tokenmetry/releases/latest). CI builds
all three platforms on every tag:

- **Windows x64** — installer (recommended: per-user install with shortcuts and uninstaller,
  silent in-app updates) or portable zip
- **macOS** — Apple Silicon and Intel `.app` builds (Native AOT, plugin host included)
- **Linux x64** — single-file binary zip with `plugin-host/`
- **Self-hosted sync relay (Linux x64)** — `Tokenmetry-relay-linux-x64.tar.gz`: a Native AOT,
  self-contained server that runs straight from the extracted folder, no .NET required;
  see [docs/selfhost.md](docs/selfhost.md)
- **Headless Linux CLI** — `tkm-linux-x64.tar.gz` / `tkm-linux-arm64.tar.gz`: a Native AOT
  collector for servers (no GUI, no .NET runtime); see [headless CLI](docs/headless-cli.md)

File names carry no version (the release tag is the version); sizes live on the Releases page.

Every form updates in place: a new version shows a banner in the main window, "Update now" downloads
with a progress bar and a SHA-256 check, and "Restart and update" swaps the files and reopens the app
(silent install for the Windows installer; on portable/Linux the executable and its sibling
`plugin-host/` are swapped as one unit, macOS replaces the whole `.app`).
If the target folder is read-only the app falls back to downloading the package and revealing it.

**macOS needs one Gatekeeper allowance on first launch** (the app is unsigned, and on macOS 26 the
old right-click → Open trick no longer works). Either allow it in System Settings → Privacy &
Security → "Open Anyway", or run:

```bash
xattr -cr /Applications/Tokenmetry.app
```

Windows is blocked once by SmartScreen (→ "More info" → "Run anyway"). Full steps for both:
[known limitations](docs/release/known-limitations.md), item 9.

**Run from source** — you need the [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)
and local logs from at least one agent in the table above:

```bash
git clone https://github.com/cholf5/tokenmetry.git
cd tokenmetry
dotnet run --project src/Tokenmetry.App
```

**Headless Linux servers** — `tkm` collects and reports usage without a GUI; see
[headless CLI](docs/headless-cli.md).

## Check the numbers

The homegrown pipeline (direct JSONL/SQLite reads → unified usage records → own pricing engine →
UTC calendar-day buckets) is reconciled day-by-day and model-by-model against `npx ccusage@20.0.29`:

- All five token components match exactly — input, output, cache write, cache read, total.
- On real local data (Codex: 19 files / 2,931 records), costs matched to the cent: $101.3856438
  over the full period.
- Reconciliation tests parse only the golden JSON committed to the repo, so they repeat offline.
  The full alignment rules (costUSD priority, `-fast` price stripping, message dedup, cumulative
  guards, …) are in
  [`docs/reconciliation/2026-10-11-reconciliation.md`](docs/reconciliation/2026-10-11-reconciliation.md).

## Privacy

The SQLite store holds aggregated facts and settings only — never prompts, code or conversation
content. Everything stays on your machine (`%LOCALAPPDATA%\Tokenmetry\` on Windows, the user data
directory on macOS/Linux). The only network touchpoints by default are the models.dev price refresh
and the in-app update check. Cross-device sync is a strictly opt-in exception: off = zero outbound
requests; on = only aggregated fact rows and device metadata travel, to a relay you choose
([self-host guide](docs/selfhost.md)).

## Known limitations

Stated plainly rather than hidden
([full list](docs/release/known-limitations.md)):

- Packages are unsigned — SmartScreen (Windows) and Gatekeeper (macOS) each block once.
- A failed read in one source is swallowed silently: the UI still looks normal, but that source may
  undercount. This is the top priority after release.
- Changing the system timezone (or crossing a DST boundary) can double-count some days.
- One corrupt timestamp can knock out the Kimi or DSH source until the offending file is moved.
- In-app updates require the release to ship `<asset>.sha256` sidecars: without a checksum the app
refuses to replace its own files (the download mirrors are third-party; not updating beats running
an unverifiable binary).

## How it's built

```
Tokenmetry.Core             models · adapter interfaces · query/pricing/anomaly services · built-in price snapshot
        ▲
Tokenmetry.Infrastructure   20 source adapters · SQLite facts store (sequential schema_migrations)
                            · ModelsDev pricing client · ccusage CLI reconciliation
        ▲
Tokenmetry.App              Avalonia UI (Semi theme) · 9 views · DI · tray · i18n
```

Three layers, strictly one-way dependencies. Adding a source = a Core interface + an
Infrastructure adapter + DI registration + fixture tests. Engineering conventions for AI agents
(architecture boundaries, i18n/design-token discipline, naming-history traps) live in
[`AGENTS.md`](AGENTS.md).

```bash
dotnet build Tokenmetry.sln     # build
dotnet test  Tokenmetry.sln     # all tests
```

.NET 11 / C# / Avalonia 12; 1,600+ tests (xUnit + FluentAssertions), the UI layer running on
Avalonia Headless so no display is needed. Before changing parsing, pricing or aggregation
semantics, read the
[reconciliation doc](docs/reconciliation/2026-10-11-reconciliation.md) first — the item-by-item
alignment table with ccusage lives there.

## Roadmap

| Milestone | Scope | Status |
|---|---|---|
| v0.1–v0.2 | Real-data dashboard, reports, CSV export, settings | ✅ |
| v0.3 | Own ingestion engine (Claude/Codex direct reads, facts store, pricing engine, reconciliation tests) | ✅ |
| v0.3.5 | Multi-source coverage (all 20 adapters landed) | ✅ |
| v0.4 | UI realization (Semi theme + three-pane shell + 9 views + charts) | ✅ |
| v0.3.1–v0.3.2 | Windows installer + silent in-app updates; Native AOT installers | ✅ |
| v0.9 | Release automation (tag-triggered 3-platform CI packaging + Releases + in-app update check) | ✅ |
| v0.5 | Resident experience (notification dedup, budget thresholds, autostart, refresh reliability) | planned |
| v1.0 | Stable release (Windows installer ✅, macOS notarization ⬜) | in progress |

Full direction in [`docs/kanban/roadmap.md`](docs/kanban/roadmap.md); task cards on the kanban
board in [`docs/kanban/board.md`](docs/kanban/board.md).

## Contributing

Issues and PRs are both welcome — bug reports, wrong prices, rough edges, or anything you miss.
And if your AI coding tool isn't covered by the 20 adapters yet, feel free to add one directly:
adding a source is a fixed recipe (see [How it's built](#how-its-built)), and the engineering
conventions live in [`AGENTS.md`](AGENTS.md).

## License

Released under **AGPL-3.0-or-later** ([full text](LICENSE)). You are free to use, study, modify
and redistribute this project, including inside a company. If you offer a modified version in any
form — a package, or a network service — the complete source must come out under the same
license. If you need a closed-source integration that AGPL doesn't permit, contact the author via
GitHub Issues to discuss a commercial license.

The "Tokenmetry" name and app icon are brand marks, outside the scope of this license; rebrand
derivative distributions or mark them clearly as unofficial.
