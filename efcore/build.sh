#!/usr/bin/env bash
# Builds the Toolshed API into /work/out. Works offline: packages come from the
# local NuGet cache (~/.nuget/packages), which is part of the container snapshot.
set -euo pipefail
cd "$(dirname "$0")"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
export PATH="/usr/local/bin:/usr/share/dotnet:$PATH"

dotnet restore src/Toolshed.Api/Toolshed.Api.csproj --source "$HOME/.nuget/packages"
dotnet publish src/Toolshed.Api/Toolshed.Api.csproj -c Release -o out --no-restore
