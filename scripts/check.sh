#!/usr/bin/env bash
set -euo pipefail

cd "$(dirname "$0")/.."
unset FLOWPILOT_TEST_POSTGRES FLOWPILOT_TEST_POSTGRES_SECOND FLOWPILOT_TEST_POSTGRES_SPECTRAL_PREVIEW \
    FLOWPILOT_POSTGRES_ACCEPTANCE FLOWPILOT_TEST_DEVICEHOST_DLL
printf '%s\n' 'Quick checks only: PostgreSQL and simulator acceptance are not verified. Run bash scripts/check-postgres.sh separately.'
dotnet build FlowPilot.sln --no-restore
dotnet test FlowPilot.sln --no-build --no-restore -m:1 --filter 'RequiresPostgres!=true'
pnpm --dir web/flow-pilot-web build
pnpm --dir web/flow-pilot-web test
PYTHONDONTWRITEBYTECODE=1 python3 -m unittest discover -s scripts -p test_check_postgres.py
python3 tests/fixtures/wine-analysis/verify.py
