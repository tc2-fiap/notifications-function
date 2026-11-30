#!/usr/bin/env bash
# Publishes the function into build/function/ (what template.yaml's CodeUri points at)
# using a .NET SDK container, so no local .NET install is needed.
set -euo pipefail
cd "$(dirname "$0")/.."

rm -rf build/function
mkdir -p build

docker run --rm \
  --user "$(id -u):$(id -g)" \
  -e HOME=/tmp -e DOTNET_CLI_HOME=/tmp -e DOTNET_NOLOGO=1 \
  -v "$PWD":/src -w /src \
  mcr.microsoft.com/dotnet/sdk:10.0 \
  dotnet publish src/FiapGames.Notifications.Function \
    -c Release -r linux-arm64 --self-contained false \
    -o build/function

echo "Built build/function ($(du -sh build/function | cut -f1))"
