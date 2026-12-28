FROM mcr.microsoft.com/dotnet/sdk:10.0.405-alpine3.25@sha256:13358777d2b00b97ba6b357a97a16907f57a87c36755c8acc78870a0a12f367c AS build
RUN apk upgrade --no-cache \
    && rm -rf /usr/share/dotnet/sdk/*/DotnetTools
WORKDIR /src

COPY Directory.Build.props ./
COPY src/Logonexus.Core/Logonexus.Core.csproj src/Logonexus.Core/
COPY src/Logonexus.Module.Identity/Logonexus.Module.Identity.csproj src/Logonexus.Module.Identity/
COPY src/Logonexus.Module.Ai/Logonexus.Module.Ai.csproj src/Logonexus.Module.Ai/
COPY src/Logonexus.Module.Documents/Logonexus.Module.Documents.csproj src/Logonexus.Module.Documents/
COPY src/Logonexus.Module.Knowledge/Logonexus.Module.Knowledge.csproj src/Logonexus.Module.Knowledge/
COPY src/Logonexus.Module.Workspace/Logonexus.Module.Workspace.csproj src/Logonexus.Module.Workspace/
COPY src/Logonexus.Api/Logonexus.Api.csproj src/Logonexus.Api/
RUN dotnet restore src/Logonexus.Api/Logonexus.Api.csproj

COPY src/ src/
RUN dotnet publish src/Logonexus.Api/Logonexus.Api.csproj -c Release -o /app/publish --no-restore \
    && mkdir -p /app/keys /app/storage /app/admin-secrets \
    && dotnet nuget locals global-packages --clear

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16-noble-chiseled-extra@sha256:d423e62cc92855b5bfcd0ddde7d03d11731d5e689ec82f7e93a1756302a400a8 AS runtime
WORKDIR /app

COPY --from=build --chown=app:app /app/keys ./keys
COPY --from=build --chown=app:app /app/admin-secrets ./admin-secrets
COPY --from=build --chown=app:app /app/storage ./storage
COPY --from=build --chown=app:app /app/publish ./

ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DataProtection__KeysPath=/app/keys \
    Admin__KeyDirectory=/app/admin-secrets \
    FileStorage__RootPath=/app/storage

USER app
EXPOSE 8080

HEALTHCHECK --interval=10s --timeout=3s --start-period=10s --retries=5 \
    CMD ["dotnet", "Logonexus.Api.dll", "--healthcheck"]

ENTRYPOINT ["dotnet", "Logonexus.Api.dll"]
