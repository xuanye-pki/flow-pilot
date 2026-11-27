#!/usr/bin/env bash
set -euo pipefail

cd "$(dirname "$0")/.."
dotnet build FlowPilot.sln --no-restore
dotnet test FlowPilot.sln --no-build --no-restore -m:1
pnpm --dir web/flow-pilot-web build
pnpm --dir web/flow-pilot-web test
python3 tests/fixtures/wine-analysis/verify.py
