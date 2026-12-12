#!/usr/bin/env bash
# Starts the Toolshed server in the foreground. Reads PORT, DATABASE_URL, ADMIN_API_KEY and TEST_HOOKS from the environment.
set -euo pipefail
cd "$(dirname "$0")"

export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1

exec dotnet out/Toolshed.dll
