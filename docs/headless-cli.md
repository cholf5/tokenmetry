# tkm：无头采集与上报（Linux 服务器）

`tkm` 是 Tokenmetry 的无图形界面版本：在 Linux 服务器上常驻采集本机 Claude Code / Codex 等
Agent 的用量，写入与桌面端同 schema 的 SQLite；配置了中继后增量上报，桌面端的总览与设备筛选
就能看到这台机器。也可以只在本机查询，不配置中继。

同一台机器**只运行一个采集者**：跑 `tkm daemon` 的机器不要再同时跑桌面端（同库同设备会抢
同步游标）。

## 安装

从 Release 下载 `tkm-linux-x64.tar.gz`（或 `linux-arm64`）。归档里有三个文件，其中
`tkm` 与 `libe_sqlite3.so` **必须放在同一目录**。推荐装进 tkm 自己的目录，再往 PATH
里放一个软链，避免和别的程序的文件混在一起：

```bash
tar -xzf tkm-linux-x64.tar.gz
sudo install -d /usr/local/libexec/tkm
sudo install -m 0755 tkm /usr/local/libexec/tkm/tkm
sudo install -m 0644 libe_sqlite3.so /usr/local/libexec/tkm/libe_sqlite3.so
sudo ln -sf ../libexec/tkm/tkm /usr/local/bin/tkm
tkm --version
```

升级时替换 `/usr/local/libexec/tkm/` 下的两个文件即可，软链不用动；然后
`systemctl --user restart tokenmetry`——运行中的 daemon 不会自动换成新二进制。

`tkm` 是 Native AOT 原生可执行，不需要预装 .NET 运行时，也不会在启动时往临时目录解压。
`libe_sqlite3.so` 是 SQLite 原生库（AOT 不把它嵌进可执行）：只复制 `tkm` 而漏掉它，
`scan` 和查询会在运行期报库加载失败。

运行前提：**glibc 的 Linux**（x64/arm64），系统需有 **libicu** 与 **tzdata**（Ubuntu/Debian/
RHEL 默认都有；`hourly` 与会话日期过滤要按本地时区换算）。不提供 Alpine/musl 版本。

不用担心别的程序也带 `libe_sqlite3.so`：动态库按**进程**解析，tkm 优先从自己可执行文件
所在目录（软链会解析到真实目录）加载，系统里其它同名库不会被选中；只有同一个目录里放了
两个不同版本互相覆盖才会出问题，单独目录就是为避开这一点。

若你想在源码目录直接跑：

```bash
dotnet run --project src/Tokenmetry.Cli -- --help
```

## 配置中继

中继 token 是**账号级凭据**。任选一台已登录同步的桌面端：设置页 → 跨设备同步 → 显示 token，
复制到服务器执行：

```bash
tkm setup --endpoint https://your-relay.example.com --token <token> --name dev-box
```

- `--name` 是设备在桌面端设备筛选里显示的名字，之后可用
  `tkm config set device.name <name>` 修改。
- `--interval <分钟>` 可同时修改采集/同步间隔（默认 5 分钟）。
- 自建中继用 `http://host:port` 即可；注意明文 token 过线，优先 https 或内网。

`tkm setup` 会复位同步游标（换中继/换账号必须整份快照重推），并尝试让已经运行的 daemon
立即重载。

## 常驻服务

```bash
tkm install              # 写 systemd user unit 并 enable --now
tkm install --linger     # 没有登录会话的服务器：同时 loginctl enable-linger
tkm status               # daemon pid、最近采集/同步、中继版本
tkm uninstall            # 停服务并删 unit，保留数据目录
```

- 必须作为**你自己的用户**运行；root 读不到用户 home 下的 Agent 日志。
- 日志：`journalctl --user -u tokenmetry -f`；采集明细仍写
  `~/.local/share/Tokenmetry/logs/app.log`。
- `tkm install --dry-run` 只打印 unit，不碰系统。

## 查询

查询直接读本地 SQLite，**不需要 daemon 在跑**：

```bash
tkm today                         # 今天 KPI + 分 Agent
tkm summary --days 7              # 近 7 天 KPI
tkm daily --days 30               # 每日明细（ccusage 风格）
tkm agents --days 30
tkm models --days 30
tkm projects --from 2026-12-01 --to 2026-12-09
tkm devices                       # 本机 + 已拉取的远端设备
tkm sessions --search refactor --limit 20
tkm hourly --today
```

所有查询支持 `--json`（稳定契约，字段 camelCase），以及
`--agent/--model/--project/--host/--device` 过滤。范围四选一：
`--today`、`--days N`（默认 7）、`--from YYYY-MM-DD --to YYYY-MM-DD`、`--all`。

设备口径与桌面端一致：同步开启时默认看全部设备（合并视图），同步关闭时强制只看本机。

## 手动触发与排障

```bash
tkm scan                  # 立即采集一轮（daemon 在跑就让 daemon 跑）
tkm sync                  # 立即同步一轮
tkm sync --reset-cursor   # 换过中继/账号但手工改的配置：复位游标后重推
tkm doctor                # 路径/库/设备/同步配置/中继 /health 自检
tkm config show           # token 打码显示
tkm config path           # settings.json 位置
```

退出码：`0` 成功，`1` 运行错误（网络、daemon 异常、未配置同步），`2` 用法错误。

常见问题：

- **`daemon: not running`**：`tkm install` 或 `tkm daemon --foreground`；`systemctl --user status tokenmetry`。
- **`daemon is running but the control socket is unavailable`**：进程还在但 socket 被删/不可达，
  先 `systemctl --user restart tokenmetry`。
- **401**：token 失效或被撤销；重新 `tkm setup`。采集不受影响。
- **中继版本过旧**：`tkm status` 显示 snapshot rejected；升级中继后自动恢复整份快照。
- **库被锁**：确认没有第二个 daemon / 桌面端在写同一数据目录；WAL + 30 秒等待通常足够。
- **`libe_sqlite3.so` 加载失败**：`tkm` 与 `libe_sqlite3.so` 不在同一目录；把两个文件放在一起
  （升级时也要两个一起换，不能只替换 `tkm`）。
- **启动报 `Couldn't find a valid ICU package`**：目标机缺 libicu，或跑在 Alpine/musl 上；
  换 glibc 发行版并安装 libicu 与 tzdata。
- **手工改 settings.json 换了账号**：执行 `tkm sync --reset-cursor`。

## 隐私

只上传 `usage_facts` / `session_facts` 聚合行；不读、不存、不上传 prompt / 代码 / 会话内容。
未配置中继时没有任何同步出站请求（models.dev 定价刷新与桌面端采集管道一致，仍会发生）。
