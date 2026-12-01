---
id: I-056
title: 中继版本可见与升级提示——中继上报版本、客户端落后告警、整份快照未被旧中继接受时不推进游标
type: feature
priority: P1
size: M
status: done
created: 2026-12-01
updated: 2026-12-01
blocked: none
---

## Goal

让「中继版本」成为同步链路的一等可见状态，并在版本不支持整份快照时保住清理机会：

1. 中继上报自身版本（与客户端同一发版节奏）；
2. 客户端设置页显示「中转版本」，落后/过新/未知分别告警，并给出升级命令与文档入口；
3. 客户端推 `FullSnapshot` 后若发现中继并不支持整份快照，**不把推送游标推进到新值**，保持可重试并显式报错——避免旧中继静默吞掉快照后，幽灵行永久留存。

明确不做「一键远程升级」：Tokenmetry 中继是自建服务，客户端没有 SSH/远程执行通道，加这个能力会突破「零出站、显式 opt-in」的产品纪律。升级动作保留为「复制命令 + 文档」。

## Background

2026-12-01 真实事故（本次开卡的直接触发）：

- Noria（Home-Mac）显示 2026-11 合计 375.5 亿，Company-Windows 本机显示 283.6 亿；差额 92.57 亿。
- 根因：自建中继（自建地址）仍是 0.7.0 schema（`usage_rows` 无 host 列、`devices` 无 `data_epoch`），而客户端已升级到 0.7.1。0.7.1 迁移 5 把 Cindy 内部 workspace 路径重推导为 `Unknown Project` 并复位推送游标，首轮应推整份快照让中继「先删后写」；旧中继不认识 `FullSnapshot` 字段，按普通增量 upsert 处理——旧 project 键行永不删除，所有拉取方（Noria、Windows 看别的设备、排行榜）都多算。
- 幽灵行集中在 Cindy（+67.8 亿）与 Claude Code（+24.2 亿），ZCode/Joey/DSH/Codex 对齐；`session_facts`（按 `session_id` 唯一键）与 Company-Windows 本机 `usage_facts` 一致，证明多出来的只是 `usage_facts` 的 project 重键旧行。
- 另一个反向误差：旧中继 `usage_rows` 主键没有 host，同键下 host 拆分行互相覆盖（11-30 Claude Code / Unknown Project 少计 2,552 万）。
- 修复：中继升级到 0.7.1 + 三端重推快照，2026-12-01 已把两端收敛到 282.89 亿（详见 `docs/kanban` 本卡 Development Log）。

现有代码的关键缺口（已对照源码）：

- `SyncEngine.RunOnceAsync` 在推完整份快照后，无条件按批内最大 `updated_at` 推进 `lastPushedAt`；服务端是否真的执行了删除完全不可知。
- 旧中继的 `SyncDeviceInfo` 没有 `DataEpoch` 字段，反序列化后与「epoch=0 的新中继」不可区分；客户端因此无法凭 epoch 判断能力。
- 中继 `/health` 只返回 `{status:"ok"}`，`SyncPullResponse` 没有版本字段，客户端没有任何「服务端版本」来源。
- 设置页跨设备同步区只有「上次同步」与设备清单，没有中继版本/升级入口。

## 定案方向

### 1) 协议：中继上报版本

- 新增一个稳定的版本来源：中继程序集版本（`AssemblyInformationalVersion` / `Version`，三段数字）。
- `GET /health` 增加 `version` 字段（匿名、部署脚本已在用，版本不敏感）。
- `SyncPullResponse` 增加 `ServerVersion`（`string?`，旧中继缺省为空）。客户端每轮同步即可拿到，不新增请求。
- `/api/devices` 不强制加版本；设置页未启用/首连时如需预检，可调用 `/health`。
- 线协议向后兼容：旧中继缺字段 → 空；新客户端必须容忍空值，不得因此崩溃。

### 2) 客户端：状态与 UI

- `SyncStateService` 暴露 `RelayVersion`（最近一轮 pull 拿到的值）与 `RelayVersionState`：
  - `Unknown`：`ServerVersion` 为空（旧中继 / 连不上）；
  - `Outdated`：中继版本 < 客户端版本；
  - `Newer`：中继版本 > 客户端版本；
  - `Current`：相等。
- 设置页「已连接通道」区新增「中转版本」行（仅同步已启用可见）：
  - `Current`：显示 `vX.Y.Z`；
  - `Outdated` / `Unknown`：醒目提示「中继版本过旧，跨设备数据可能重复或缺失」，附「复制升级命令」与 `docs/selfhost.md` 链接；
  - `Newer`：提示「客户端版本过旧」，引导走已有的应用内更新（`UpdateChecker`），不做中继降级。
- 「复制升级命令」只复制 `scripts/deploy-relay.sh <user@host>` 形态的文本，不执行任何命令。

### 3) 安全兜底：整份快照未被接受时不推进游标

- `SyncEngine` 在 `fullSnapshot == true` 的轮次：
  - 推送后通过 pull 响应拿到 `ServerVersion`；
  - 若 `ServerVersion` 为空或 < 支持整份快照的最低版本（本卡发版线），**保持 `lastPushedAt` 原值（通常为 null）**，不推进；
  - 把「中继版本过旧，整份快照未被接受」作为显式错误状态交给 `SyncStateService.LastError`/设置页。
- 下一轮仍会重试快照；用户升级中继后自动成功，无需再次复位游标。
- 为避免旧中继期间每 30 秒重推全量：检测到「不支持快照」时进入暂停态，只拉不推；每轮 pull 的 `ServerVersion` 变化（升级后）再恢复推送。具体状态机在实现时定，但必须满足「不空转、不丢快照」。

## Acceptance Criteria

- [x] 中继：`/health` 返回 `version`；`SyncPullResponse.ServerVersion` 有值；旧库启动无迁移破坏
- [x] Core：`SyncPullResponse` / DTO source-gen 往返测试；旧 JSON 缺 `serverVersion` 反序列化为空
- [x] `SyncStateService`：每轮记录 `RelayVersion`，版本比较状态正确（Unknown/Outdated/Current/Newer）
- [x] `SyncEngine`：整份快照 + 旧中继场景不推进 `lastPushedAt`，回归测试锁定「升级中继后下一轮快照成功」
- [x] 设置页：已启用时显示「中转版本」；Outdated/Unknown/Newer 三种告警可见；复制升级命令按钮
- [x] i18n：简体中文为源，9 个语种全量覆盖；`TranslationsTests` 全绿
- [x] Headless：旧中继（无版本）告警行可见、新中继（当前版本）不显示告警；Outdated/Newer 分支也有断言
- [x] 文档：`docs/selfhost.md`「版本与升级」一节 + known-limitations 写明「旧版中继不返回版本」
- [x] 发版纪律：relay 与客户端同版本发布（release.sh/CI 已强制）；部署侧仍需按新版本重推 relay 二进制/镜像（现网 tag v0.7.1 构建不含版本上报）

## 明确不做

- 不做客户端远程升级中继（SSH/远程执行/自动部署）。
- 不做中继自动降级/回滚。
- 不引入完整的协议版本协商矩阵；本卡只用「中继版本 + 是否支持整份快照」这一条能力线。
- 不改 `usage_facts` 行身份、不改成本口径、不改 `data_epoch` 语义。

## Dependencies / Related

- 既有 relay 同步链路（v0.7.1：`FullSnapshot` + `data_epoch`）。
- `UpdateChecker`（应用内更新，`src/Tokenmetry.App/Update/`）。
- `docs/selfhost.md`（自建中继部署与升级）。
- 事故记录：2026-12-01 跨设备 375.5 亿 vs 283.6 亿，92.57 亿幽灵行；修复后 282.89 亿。

## Development Log

### 2026-12-01 开卡（用户明确指示）

- 事故已先按运维修复：中继 0.7.0 → 0.7.1，Company-Windows / Home-Mac 各推一次整份快照，两端收敛到 282.89 亿；Home-Windows 仍 0.7.0 离线，待上线升级。
- 本卡负责代码层根治：版本可见 + 落后告警 + 快照未被接受时不推进游标，避免同类问题再次静默积累。

### 2026-12-01 实现（按卡落地）

- 协议：`SyncPullResponse.ServerVersion`（旧中继缺省 null）；中继 `/health` 匿名返回 `version`；中继 csproj 首次声明 `<Version>0.7.1</Version>` 与客户端同源。`scripts/release.sh` 同步提升两个 csproj，CI 校验两边版本相等。
- Core：新增 `SyncProtocol`（三段版本解析；`MinimumRelayVersionForFullSnapshot = 0.7.1`）。
- 引擎：编排改为 **先 pull 后 push**——整份快照推之前必须从 pull 响应确认中继支持；版本缺失/低于 0.7.1 时不推、保持 `lastPushedAt = null` 只拉不推，升级中继后下一轮自动补推。`SyncRunResult.SnapshotRejected` 把显式状态交给应用层。
- 应用层：`SyncStateService` 暴露 `RelayVersion` / `RelayVersionState`（Unknown / Outdated / Current / Newer），快照被拒时 `LastError` 写明原因；启用/关闭清空版本状态。
- 设置页：已启用区新增「中转版本」行；Outdated / Unknown 显示告警 +「复制升级命令」+ selfhost.md 链接，Newer 引导更新应用（不降级中继）；复制只写剪贴板，不执行命令。
- i18n：简中为源，9 个语种全量覆盖（`TranslationsTests` 全绿）。
- 文档：`docs/selfhost.md` 新增「版本与升级」；`known-limitations` 18b 补 I-056 状态并新增 18c「旧版中继不返回版本」。
- 验证：`dotnet build Tokenmetry.sln` 0 warning / 0 error；`dotnet test Tokenmetry.sln` 全绿（Core 308、Infrastructure 895、Relay 85、App 635、App.Headless 721、Plugins 152、Reconciliation 50 passed / 19 skipped）。
- 未做：客户端远程升级中继、中继降级/回滚、完整协议协商矩阵（卡内明确不做）。

### 2026-12-01 第三方独立审计后的修正

- 审计结论：无 Blocker/High；修正 Medium 1/3、Low 1/3/4/5/6/8 与相关 Nit。
- 文档口径：明确「版本上报从包含本卡的构建开始」——现网 tag v0.7.1 构建不上报版本，必须用新版本重推 relay 二进制/镜像；增量 push 仍不受版本闸门保护，列为已知残余（known-limitations 18c / selfhost「版本与升级」）。
- UI：新增 `HasCompletedPull`，首次成功 pull 前只显示占位符，不把「没连上/还没跑」误报成「中继过旧」；官方通道不显示自建部署命令；告警改用橙色强调；剪贴板获取纳入异常兜底。
- 测试：补 Outdated/Newer headless 用例；`LeaderboardSettingsTests` 的 fake 改为上报当前版本，避免整组用例跑在「旧中继、快照被拒」状态。
- Nit：relay 版本格式化防 `Build == -1`；不可解析版本显示「未知」；引擎/测试注释与实现对齐；AC 全部勾选。
- 未处理（需单独决策）：CI 自动构建/推送 `ghcr.io` 中继镜像。

### 2026-12-01 Noria 侧复核

- 逐文件复核协议 / 引擎 / 应用层 / UI / i18n / 文档与测试；七套测试逐项目跑完全绿：Core 308、Infrastructure 895（3 skipped）、Relay 85、App 635、App.Headless 721、Plugins 152、Reconciliation 50（19 skipped），合计 2846 passed / 0 failed。
- 补充两处非功能性：`ISyncBackend.PullAsync` 契约注释写明「必须上报 `ServerVersion`，否则整份快照永远推不出去」，避免社区实现踩坑；`SyncEngineTests` 一处方法大括号格式对齐。
- 唯一未闭项仍是本卡已登记的「CI 不自动构建/推送 `ghcr.io` 中继镜像」；本机走 systemd 裸机部署，不受影响。
