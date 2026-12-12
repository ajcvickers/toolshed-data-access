#!/usr/bin/env bash
# Builds the Toolshed API (run contract §2). Offline-safe: packages come from ~/.nuget/packages.
set -euo pipefail
cd "$(dirname "$0")"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
dotnet publish src/Toolshed.Api/Toolshed.Api.csproj -c Release -o .out
