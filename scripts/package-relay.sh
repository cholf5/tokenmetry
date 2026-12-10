#!/usr/bin/env bash
# 打包自建中继的 Native AOT 发布件，放进 dist/：
#   dist/Tokenmetry-relay-linux-x64.tar.gz
#
# 归档根目录直接是发布目录内容（Tokenmetry.Relay + 原生库），解包即得可运行的服务器：
#   mkdir relay && tar -xzf dist/Tokenmetry-relay-linux-x64.tar.gz -C relay
#   TOKENMETRY_RELAY_TOKEN=<token> ./relay/Tokenmetry.Relay
#
# 为什么先出 AOT：自建中继的目标机常常只想要“下载一个文件、起一个服务”，不该要求预装
# .NET 运行时。AOT 产物不依赖 CoreCLR，冷启动接近原生；代价是不支持 PublishSingleFile
# （产物是「可执行 + 原生库」的一组文件，所以用 tar.gz 保住可执行位）。
#
# InvariantGlobalization：中继所有日期/数字格式都显式走 InvariantCulture，关掉 ICU 让
# 产物在最小化服务器（无 libicu 的 Alpine/裁剪镜像）上也能直接跑。
#
# 资产名与版本无关：版本只由 Release tag 回答（scripts/release.sh 校验）。中继版本必须
# 与客户端相同（I-056），CI 在 test job 先校验 App/Relay/CLI 三处 <Version> 一致。
#
# Usage: scripts/package-relay.sh [--rids "linux-x64"]
#   默认只打 linux-x64 —— 中继是服务器件，发布面就这一个；保留 --rids 供本机冒烟别的平台。

set -euo pipefail

REPO_ROOT="$(cd "$(dirname "$0")/.." && pwd)"
DIST="$REPO_ROOT/dist"
RID_LIST=""

while [[ $# -gt 0 ]]; do
  case "$1" in
    --rids) RID_LIST="$2"; shift 2 ;;
    *) echo "未知参数: $1" >&2; exit 1 ;;
  esac
done
RID_LIST=${RID_LIST:-"linux-x64"}

# RID 白名单：拼进 rm -rf / 输出路径前先挡住 "../.." 之类的取值（同 package.sh）。
rid_re='^[a-z0-9]+(-[a-z0-9.]+)*$'
for rid in $RID_LIST; do
  [[ "$rid" =~ $rid_re ]] || {
    echo "非法 RID: ${rid}（须形如 linux-x64：小写字母数字，短横线或点分段，不含路径分隔符）"
    exit 1
  }
done

cd "$REPO_ROOT"
mkdir -p "$DIST"

for rid in $RID_LIST; do
  echo "==> publish relay $rid (Native AOT)"
  # AOT 不支持 PublishSingleFile：输出是一组文件（可执行 + e_sqlite3 等原生库），
  # 整目录搬运，不猜哪些文件是必需的——漏一个就是启动即崩。
  dotnet publish src/Tokenmetry.Relay/Tokenmetry.Relay.csproj -c Release -r "$rid" \
    -p:PublishAot=true -p:PublishSingleFile=false -p:SelfContained=true \
    -p:InvariantGlobalization=true \
    -p:StripSymbols=true \
    -o "dist/publish/relay-$rid"

  STAGE="dist/stage/relay-$rid"
  rm -rf "$STAGE"; mkdir -p "$STAGE"
  cp -R "dist/publish/relay-$rid"/. "$STAGE"/
  # 诊断符号不进发布包（AOT 的可执行本身已无 IL；.dbg/pdb/dSYM 只让包胖一截）。
  rm -f "$STAGE"/*.pdb "$STAGE"/*.xml "$STAGE"/*.dbg
  rm -rf "$STAGE"/*.dSYM

  EXE="Tokenmetry.Relay"
  [[ "$rid" == win-* ]] && EXE="Tokenmetry.Relay.exe"
  [[ -f "$STAGE/$EXE" ]] || { echo "中继产物缺失: $STAGE/$EXE" >&2; exit 1; }
  [[ -x "$STAGE/$EXE" ]] || chmod +x "$STAGE/$EXE"

  ASSET="$DIST/Tokenmetry-relay-${rid}.tar.gz"
  rm -f "$ASSET"
  # tar 保留可执行位；zip 做不到在浏览器下载后可靠还原。
  (cd "$STAGE" && tar -czf "$ASSET" .)
  echo "    $ASSET"
done

rm -rf dist/stage dist/publish

echo
echo "=== dist/ ==="
ls -lh "$DIST" | awk 'NR>1 {print "  " $9 "  (" $5 ")"}'
