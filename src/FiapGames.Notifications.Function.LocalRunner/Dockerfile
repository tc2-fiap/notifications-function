# The local stand-in for the Lambda: the same Function code, fed from a local SQS (see the runner's Program.cs for its variables).
# Base images are pinned by digest so a build is reproducible; Dependabot (docker ecosystem) proposes the bumps.
FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:046c6df62a10abcd536338aeefa0aba0faa63d028f35250e50ef62feb2a034db AS build
WORKDIR /src
COPY src/ src/
RUN dotnet publish src/FiapGames.Notifications.Function.LocalRunner/FiapGames.Notifications.Function.LocalRunner.csproj -c Release -o /app/publish

FROM mcr.microsoft.com/dotnet/runtime:10.0@sha256:b409993d2fb32da00cc82f03e6fbeb3abd4abb8e85807f9b03672bcba3463e0c AS runtime
WORKDIR /app
# OS security fixes published since the pinned base was built.
RUN apt-get update && apt-get upgrade -y --no-install-recommends && rm -rf /var/lib/apt/lists/*
# Numeric UID (the "app" user of the .NET images): lets the cluster's runAsNonRoot check verify a number.
USER 1654
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "FiapGames.Notifications.Function.LocalRunner.dll"]
