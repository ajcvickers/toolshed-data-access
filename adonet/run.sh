#!/usr/bin/env bash
# Starts the Toolshed API in the foreground (run contract §2). Reads PORT, DATABASE_URL, ADMIN_API_KEY, TEST_HOOKS.
set -euo pipefail
cd "$(dirname "$0")"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
export ASPNETCORE_ENVIRONMENT=Production
exec dotnet .out/Toolshed.Api.dll
