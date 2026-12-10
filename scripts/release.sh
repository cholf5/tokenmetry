#!/bin/sh
# Release script: bump all three csprojs' <Version> -> commit -> tag vX.Y.Z -> push;
# CI (.github/workflows/ci.yml) then tests, packages all platforms plus the
# Native AOT relay and the headless tkm CLI, and creates the GitHub Release.
# Asset file names carry no version (the tag is the only version statement);
# the in-app update check reads releases/latest expecting a v-prefixed app tag.
#
# Usage: scripts/release.sh <x.y.z> [--skip-test] [--watch]
#   --skip-test  skip local dotnet test (CI still runs them; a failing test
#                produces no release)
#   --watch      poll CI after push and verify the release assets are complete
#                (requires gh and a login)
#
# Recovery: if CI fails the tag is already pushed. After fixing:
#   git push origin :refs/tags/vX.Y.Z && git tag -d vX.Y.Z
# then rerun this script (a csproj already at the target version skips the
# bump commit). The version must equal the csproj <Version>; the workflow
# enforces this on tags.
#
# Note: variables adjacent to full-width characters in echo must be written
# ${VAR}, or macOS sh (bash 3.2) folds multibyte characters into the variable
# name and dies with unbound variable (UTF-8 locales report high bytes as
# alpha in isalpha).
set -eu
cd "$(dirname "$0")/.."

usage() { echo "用法: scripts/release.sh <x.y.z> [--skip-test] [--watch]" >&2; exit 1; }

VERSION=""
SKIP_TEST=false
WATCH=false
for arg in "$@"; do
  case "$arg" in
    --skip-test) SKIP_TEST=true ;;
    --watch) WATCH=true ;;
    *) VERSION=$arg ;;
  esac
done
[ -n "$VERSION" ] || usage

# Three numeric segments, matching the update checker's version comparison.
# Leading zeros are rejected: 01.02.003 is never a version anyone meant to
# type, and the tag drives the csproj, the asset names and the update check
# alike. (Optional monotonicity check deliberately not done: a downgrade must
# also lower the csproj <Version> to pass the tag/csproj equality check — a
# deliberate, visible commit — and the update checker treats a lower remote
# as up-to-date, so a stray downgrade is loud to make and harmless in effect.)
echo "$VERSION" | grep -Eq '^([0-9]|[1-9][0-9]*)\.([0-9]|[1-9][0-9]*)\.([0-9]|[1-9][0-9]*)$' || { echo "版本号须为 x.y.z 三段数字：${VERSION}" >&2; exit 1; }

PROJECT=src/Tokenmetry.App/Tokenmetry.App.csproj
# 中继版本必须与客户端同版本发布（I-056）：/health 与 pull 响应上报的版本是客户端判断
# 「是否支持整份快照」「中转版本是否落后」的唯一依据，发版时三个 csproj 一起提升。
RELAY_PROJECT=src/Tokenmetry.Relay/Tokenmetry.Relay.csproj
# tkm 与桌面端同版本（CI 的 test job 强制三处 <Version> 相等）；漏掉它 tag 会卡在版本校验。
CLI_PROJECT=src/Tokenmetry.Cli/Tokenmetry.Cli.csproj
TAG=v$VERSION

[ "$(git symbolic-ref --short HEAD)" = main ] || { echo "不在 main 分支" >&2; exit 1; }
git fetch --quiet
BEHIND=$(git rev-list --count HEAD..@{u})
[ "$BEHIND" -eq 0 ] || { echo "main 落后远端 $BEHIND 个提交，先 pull" >&2; exit 1; }
git diff --quiet && git diff --cached --quiet || { echo "工作树有未提交改动，先提交或暂存" >&2; exit 1; }
UNTRACKED=$(git ls-files --others --exclude-standard | wc -l | tr -d ' ')
[ "$UNTRACKED" -eq 0 ] || echo "注意：有 $UNTRACKED 个未跟踪文件，不会进入本次发布" >&2

# "Already released" really means the tag exists; a matching csproj version
# only means no bump is needed (a pre-written first version and a failed
# release retry both land on this path).
git rev-parse -q --verify "refs/tags/$TAG" >/dev/null && { echo "本地已存在 $TAG" >&2; exit 1; }
[ -z "$(git ls-remote --tags origin "refs/tags/$TAG")" ] || { echo "远端已存在 $TAG" >&2; exit 1; }

CUR=$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' "$PROJECT" | head -1 | tr -d '[:space:]')
[ -n "$CUR" ] || { echo "无法从 $PROJECT 读取 <Version>" >&2; exit 1; }
RELAY_CUR=$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' "$RELAY_PROJECT" | head -1 | tr -d '[:space:]')
[ -n "$RELAY_CUR" ] || { echo "无法从 $RELAY_PROJECT 读取 <Version>" >&2; exit 1; }
CLI_CUR=$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' "$CLI_PROJECT" | head -1 | tr -d '[:space:]')
[ -n "$CLI_CUR" ] || { echo "无法从 $CLI_PROJECT 读取 <Version>" >&2; exit 1; }

# 手写发版说明：CI 的 release 步骤优先 --notes-file，缺文件才回落 --generate-notes。
# 首个版本（没有上一个 tag）缺文件时，Release 会把全部提交历史按合抖出来，所以这里早提示。
NOTES="docs/release/notes/${TAG}.md"
[ -f "$NOTES" ] || echo "注意：没有 ${NOTES}，CI 将回落 --generate-notes（无上一个 tag 时=全部提交历史）" >&2

if [ "$SKIP_TEST" != true ]; then
  echo "本地跑测试（--skip-test 可跳过）..."
  dotnet test Tokenmetry.sln --nologo -v q || { echo "本地测试失败，中止" >&2; exit 1; }
fi

if [ "$CUR" != "$VERSION" ] || [ "$RELAY_CUR" != "$VERSION" ] || [ "$CLI_CUR" != "$VERSION" ]; then
  # Replace <Version>, writing through a temp file for BSD/GNU sed compat.
  # mktemp next to the project (not /tmp) so the final mv is an atomic
  # same-volume rename; chmod restores the csproj's 644 since mktemp creates
  # 0600. The EXIT trap clears a leftover temp file when sed/verify fails —
  # after a successful rename it is a no-op.
  for target in "$PROJECT" "$RELAY_PROJECT" "$CLI_PROJECT"; do
    TMP=$(mktemp "$target.tmp.XXXXXX")
    trap 'rm -f "$TMP"' EXIT
    sed "s#\(<Version>\)[^<]*\(</Version>\)#\1$VERSION\2#" "$target" > "$TMP"
    chmod 644 "$TMP"
    mv "$TMP" "$target"
    NEW=$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' "$target" | head -1 | tr -d '[:space:]')
    [ "$NEW" = "$VERSION" ] || { echo "版本替换校验失败（${target}）：期望 ${VERSION}，实得 ${NEW}" >&2; exit 1; }
  done

  git add "$PROJECT" "$RELAY_PROJECT" "$CLI_PROJECT"
  git commit -m "chore: 版本提升至 ${VERSION}（scripts/release.sh 自动提交，发版 tag ${TAG} 与之配套，CI 校验 App/Relay/CLI 版本一致）"
else
  echo "csproj 已是 ${VERSION}，跳过 bump 提交，直接打 tag"
fi

git tag -a "$TAG" -m "Tokenmetry $TAG"
git push origin main "$TAG"

SLUG=$(git remote get-url origin | sed -E 's#.*github\.com[:/]##; s#\.git$##')
RUN_URL="https://github.com/$SLUG/actions"
REL_URL="https://github.com/$SLUG/releases/tag/$TAG"

if [ "$WATCH" != true ]; then
  echo "已推送 ${TAG}，CI 会自动打包并发布："
  echo "  Actions: $RUN_URL"
  echo "  Release: ${REL_URL}（流水线跑完后出现）"
  exit 0
fi

command -v gh >/dev/null 2>&1 || { echo "未安装 gh，无法 watch，手动看 $RUN_URL" >&2; exit 1; }

# gh 调用一律包超时。脚本声明"最长 45 分钟"，但 gh 自己没有超时：网络卡住、代理挂死或凭据
# 失效时 `gh run view` 会无限期挂着，watch 就永远不返回——v0.6.0 发版实测过（两条 --watch
# 进程过了 30 分钟还在，只能手 kill）。这里用后台看门狗杀，不用 coreutils 的 timeout：
# macOS 自带 sh/bash 3.2 环境没有它，与脚本已有的"macOS 可移植"约束一致。
gh_with_timeout() {
  _gh_secs=$1
  shift
  "$@" &
  _gh_pid=$!
  ( sleep "$_gh_secs"; kill -9 "$_gh_pid" 2>/dev/null ) &
  _gh_watchdog=$!
  if wait "$_gh_pid"; then _gh_rc=0; else _gh_rc=$?; fi
  kill -9 "$_gh_watchdog" 2>/dev/null || true
  wait "$_gh_watchdog" 2>/dev/null || true
  return "$_gh_rc"
}

# Find the run triggered by the tag (registration takes a few seconds after
# push). Filter by the commit the tag points at: re-releasing the same
# version has an older run matching --branch's tag name, and taking the first
# by branch alone would grab that stale run.
TAG_SHA=$(git rev-parse "$TAG^{commit}")
RUN_ID=
i=0
while [ $i -lt 12 ]; do
  RUN_ID=$(gh_with_timeout 25 gh run list --branch "$TAG" --limit 10 --json databaseId,headSha \
    --jq "[.[] | select(.headSha == \"$TAG_SHA\")][0].databaseId" 2>/dev/null || true)
  [ -n "$RUN_ID" ] && [ "$RUN_ID" != null ] && break
  i=$((i + 1)); sleep 5
done
if [ -z "$RUN_ID" ] || [ "$RUN_ID" = null ]; then
  echo "未找到 $TAG 触发的 CI run，手动看 $RUN_URL" >&2
  exit 1
fi
echo "等待 CI（run ${RUN_ID}，最长 45 分钟）..."

# 截止时间驱动（不是计数驱动）：每次轮询的 gh 调用有 25 秒上限，按次数算会把总时长乘胖。
DEADLINE=$(( $(date +%s) + 45 * 60 ))
while :; do
  STATE=$(gh_with_timeout 25 gh run view "$RUN_ID" --json status,conclusion --jq '.status+"/"+(.conclusion // "-")' 2>/dev/null || echo unknown)
  case "$STATE" in
    completed/success) break ;;
    completed/*)
      echo "CI 失败（${STATE}）。修复后删除 tag 重跑：git push origin :refs/tags/$TAG && git tag -d $TAG" >&2
      echo "日志：$RUN_URL/$RUN_ID" >&2
      exit 1
      ;;
  esac
  if [ "$(date +%s)" -ge "$DEADLINE" ]; then
    echo "等待超时（45 分钟，最后状态 ${STATE}），手动看 $RUN_URL/$RUN_ID" >&2
    exit 1
  fi
  sleep 20
done

# Verify the platform builds are present. Asset names are a cross-component
# contract with src/Tokenmetry.App/Update/UpdateAssets.cs (the in-app
# downloader), scripts/package.sh, scripts/package-relay.sh and
# scripts/package-cli.sh (tkm) — keep them in sync. Names carry no version:
# the tag above already names it.
# Distinguish "the view query itself failed" (network hiccup, gh not logged in)
# from "assets really missing": a failed query used to surface as an empty
# asset list and sent an actually-successful release off to a pointless Re-run.
# Retry a few times first; if the query still fails, say so instead of claiming
# assets are missing.
ASSETS=
i=0
while [ "$i" -lt 3 ]; do
  if ASSETS=$(gh_with_timeout 25 gh release view "$TAG" --json assets --jq '[.assets[].name] | join(",")' 2>/dev/null); then
    break
  fi
  i=$((i + 1)); [ "$i" -lt 3 ] && sleep 5
done
if [ "$i" -eq 3 ]; then
  echo "无法核对 Release 产物：gh release view 连续 3 次失败（网络抖动或未 gh auth login）。" >&2
  echo "请手动核对 ${REL_URL}：产物齐全则无需任何补救动作；确有缺失再 Re-run release job 或删 tag 重跑。" >&2
  exit 1
fi
MISSING=
for want in "Tokenmetry-osx-arm64.zip" "Tokenmetry-osx-x64.zip" \
  "Tokenmetry-win-x64.zip" "Tokenmetry-win-x64-setup.exe" \
  "Tokenmetry-linux-x64.zip" "Tokenmetry-relay-linux-x64.tar.gz" \
  "tkm-linux-x64.tar.gz" "tkm-linux-arm64.tar.gz"; do
  case ",$ASSETS," in
    *",$want,"*) ;;
    *) MISSING="$MISSING $want" ;;
  esac
  # 应用内自更新把校验和当硬前提：资产在而 sidecar 缺，同样是坏发布。
  case ",$ASSETS," in
    *",$want.sha256,"*) ;;
    *) MISSING="$MISSING $want.sha256" ;;
  esac
done
if [ -n "$MISSING" ]; then
  echo "Release 产物缺失：${MISSING}。可在 Actions 页 Re-run release job，或删 tag 重跑脚本。" >&2
  exit 1
fi

echo "发版完成 ${TAG}：$REL_URL"
echo "产物：$ASSETS"
