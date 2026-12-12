#!/usr/bin/env bash
# Builds the Toolshed server into ./out. Works offline: every package is already in the NuGet cache (~/.nuget/packages).
set -euo pipefail
cd "$(dirname "$0")"

export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
export DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1

dotnet publish src/Toolshed/Toolshed.csproj -c Release -o out
