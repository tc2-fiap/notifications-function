#!/usr/bin/env bash
# Runs the test suite in a .NET SDK container. With LIVE=1 it also starts DynamoDB Local
# so the DynamoDB store tests run against the real DynamoDB API instead of being skipped.
set -euo pipefail
cd "$(dirname "$0")/.."

NET=fiap-fn-test
DDB_ENV=()
if [ "${LIVE:-0}" = "1" ]; then
  docker rm -f fiap-fn-ddb >/dev/null 2>&1 || true
  docker network rm "$NET" >/dev/null 2>&1 || true
  docker network create "$NET" >/dev/null
  docker run -d --name fiap-fn-ddb --network "$NET" amazon/dynamodb-local:latest \
    -jar DynamoDBLocal.jar -inMemory -sharedDb >/dev/null
  trap 'docker rm -f fiap-fn-ddb >/dev/null 2>&1; docker network rm "$NET" >/dev/null 2>&1' EXIT
  sleep 3
  DDB_ENV=(--network "$NET" -e DYNAMODB_ENDPOINT=http://fiap-fn-ddb:8000)
fi

docker run --rm "${DDB_ENV[@]}" \
  --user "$(id -u):$(id -g)" \
  -e HOME=/tmp -e DOTNET_CLI_HOME=/tmp -e DOTNET_NOLOGO=1 \
  -v "$PWD":/src -w /src/tests/FiapGames.Notifications.Function.Tests \
  mcr.microsoft.com/dotnet/sdk:10.0 \
  dotnet test --nologo
