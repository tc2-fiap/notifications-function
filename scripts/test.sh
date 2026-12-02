#!/usr/bin/env bash
# Runs the whole suite in a .NET SDK container, with line coverage. The DynamoDB store tests start their own DynamoDB Local
# through Testcontainers, so the Docker socket is mounted and the container uses the host network to reach it (notes.md 113).
# Without Docker access those tests are skipped with a message. Turn Cloudflare WARP off before the first image pull.
set -euo pipefail
cd "$(dirname "$0")/.."

docker run --rm --network host -v /var/run/docker.sock:/var/run/docker.sock \
  -e TESTCONTAINERS_HOST_OVERRIDE=localhost -e TESTCONTAINERS_RYUK_DISABLED=true \
  -e HOME=/tmp -e DOTNET_CLI_HOME=/tmp -e DOTNET_NOLOGO=1 \
  -v "$PWD":/src -w /src/tests/FiapGames.Notifications.Function.Tests \
  mcr.microsoft.com/dotnet/sdk:10.0 \
  dotnet test --nologo --collect:"XPlat Code Coverage" --settings coverlet.runsettings --results-directory /tmp/coverage
