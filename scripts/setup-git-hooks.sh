#!/usr/bin/env bash
# 首次 clone / 换机器后运行一次，启用仓库内置钩子（.githooks）。
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
chmod +x .githooks/*
git config --local core.hooksPath .githooks
echo "已启用 .githooks（core.hooksPath=$(git config --local --get core.hooksPath)）"
