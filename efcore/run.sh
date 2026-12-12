#!/usr/bin/env bash
# Starts the Toolshed API in the foreground on 0.0.0.0:$PORT.
set -euo pipefail
# The published output is the content root, so out/appsettings.json (log levels) is loaded.
cd "$(dirname "$0")/out"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
export PATH="/usr/local/bin:/usr/share/dotnet:$PATH"
export ASPNETCORE_URLS="http://0.0.0.0:${PORT:-8080}"
export ASPNETCORE_ENVIRONMENT=Production

exec dotnet Toolshed.Api.dll
