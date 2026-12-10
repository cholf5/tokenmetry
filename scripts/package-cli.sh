#!/usr/bin/env bash
# 打包无头 CLI（tkm）的 Linux Native AOT 发布件：
#   dist/tkm-linux-x64.tar.gz
#   dist/tkm-linux-arm64.tar.gz
#
# 归档内是原生可执行 tkm（目标机不需要 .NET 运行时）、它依赖的 SQLite 原生库
# libe_sqlite3.*（必须与 tkm 同目录）以及用户文档。AOT 不支持 PublishSingleFile，
# 所以不能像桌面端那样打成一个自解压单文件。
#
# Usage: scripts/package-cli.sh [--rids "linux-x64 linux-arm64"]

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
RID_LIST=${RID_LIST:-"linux-x64 linux-arm64"}

# RID 白名单：拼进 rm -rf / 输出路径前先挡住 "../.." 之类的取值（同其它打包脚本）。
rid_re='^[a-z0-9]+(-[a-z0-9.]+)*$'
for rid in $RID_LIST; do
  [[ "$rid" =~ $rid_re ]] || {
    echo "非法 RID: ${rid}（须形如 linux-x64：小写字母数字，短横线或点分段，不含路径分隔符）"
    exit 1
  }
done

cd "$REPO_ROOT"
mkdir -p "$DIST"

# 版本唯一出处 = Tokenmetry.App.csproj（与发版 tag、CI 校验同源）。
APP_VERSION=$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' \
  "$REPO_ROOT/src/Tokenmetry.App/Tokenmetry.App.csproj" | head -1 | tr -d '[:space:]')
APP_VERSION=${APP_VERSION:-1.0}

for rid in $RID_LIST; do
  echo "==> publish tkm $rid (Native AOT)"
  PUBLISH="dist/publish/tkm-$rid"
  rm -rf "$PUBLISH"
  dotnet publish src/Tokenmetry.Cli/Tokenmetry.Cli.csproj -c Release -r "$rid" \
    -p:PublishAot=true \
    -p:SelfContained=true \
    -p:StripSymbols=true \
    -p:Version="$APP_VERSION" \
    -o "$PUBLISH"

  test -f "$PUBLISH/tkm" || { echo "tkm 可执行缺失: $PUBLISH/tkm" >&2; exit 1; }

  # SQLite 是动态库（libe_sqlite3.so），AOT 可执行不会把它嵌进去；必须与 tkm 同目录发布，
  # 否则 scan / 查询在运行期才炸 DllNotFoundException（--version 这类纯文本命令测不出来）。
  SQLITE_LIB=
  for f in "$PUBLISH"/libe_sqlite3.*; do
    [ -f "$f" ] && { SQLITE_LIB=$f; break; }
  done
  [ -n "$SQLITE_LIB" ] || { echo "SQLite 原生库缺失（libe_sqlite3.*）: $PUBLISH" >&2; exit 1; }

  chmod +x "$PUBLISH/tkm"
  cp docs/headless-cli.md "$PUBLISH/headless-cli.md"

  STAGE="dist/stage/tkm-$rid"
  rm -rf "$STAGE"; mkdir -p "$STAGE"
  cp "$PUBLISH/tkm" "$PUBLISH/headless-cli.md" "$SQLITE_LIB" "$STAGE/"

  ASSET="$DIST/tkm-${rid}.tar.gz"
  rm -f "$ASSET"
  (cd "$STAGE" && tar -czf "$ASSET" .)
  echo "    $ASSET"
done

rm -rf dist/stage dist/publish
