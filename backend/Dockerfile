# syntax=docker/dockerfile:1
# LabSoft API image (Guide 6.1). Build from the repository root:
#   docker build -f backend/Dockerfile -t labsoft-api:<version> .
# Runs as uid 10001 with a read-only root filesystem; the only writable paths are /tmp (tmpfs)
# and /var/lib/labsoft/keys (Data Protection key ring volume).

FROM mcr.microsoft.com/dotnet/sdk:10.0.405-noble AS build
WORKDIR /src
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
# Optional extra CA for networks that inspect TLS (campus proxies). Pass with
#   --secret id=extra_ca,src=/path/to/ca.pem
# It is used for restore only and is not copied into any image layer.
COPY backend/Directory.Build.props backend/Directory.Packages.props backend/LabSoft.sln backend/
COPY backend/src/LabSoft.Domain/LabSoft.Domain.csproj backend/src/LabSoft.Domain/
COPY backend/src/LabSoft.Application/LabSoft.Application.csproj backend/src/LabSoft.Application/
COPY backend/src/LabSoft.Infrastructure/LabSoft.Infrastructure.csproj backend/src/LabSoft.Infrastructure/
COPY backend/src/LabSoft.WebApi/LabSoft.WebApi.csproj backend/src/LabSoft.WebApi/
RUN --mount=type=secret,id=extra_ca,required=false \
    if [ -s /run/secrets/extra_ca ]; then export SSL_CERT_FILE=/run/secrets/extra_ca; fi; \
    dotnet restore backend/src/LabSoft.WebApi/LabSoft.WebApi.csproj
COPY backend/ backend/
COPY ops/seed/ ops/seed/
COPY ops/cloudflare/ ops/cloudflare/
RUN dotnet publish backend/src/LabSoft.WebApi/LabSoft.WebApi.csproj -c Release -o /app \
        --no-restore -p:UseAppHost=false -warnaserror

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16-noble AS runtime
RUN groupadd --system --gid 10001 labsoft \
 && useradd --system --uid 10001 --gid 10001 --no-create-home --shell /usr/sbin/nologin labsoft \
 && mkdir -p /var/lib/labsoft/keys \
 && chown -R 10001:10001 /var/lib/labsoft \
 && chmod 700 /var/lib/labsoft/keys
WORKDIR /app
COPY --from=build --chown=root:root /app ./
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_EnableDiagnostics=0 \
    DOTNET_NOLOGO=1 \
    TZ=UTC \
    DataProtection__KeysPath=/var/lib/labsoft/keys
USER 10001:10001
EXPOSE 8080
# No curl/wget in the runtime image: probe with bash's /dev/tcp. 200 = Healthy or Degraded; 503 = not ready.
HEALTHCHECK --interval=15s --timeout=5s --start-period=30s --retries=5 \
  CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/8080 && printf 'GET /health/ready HTTP/1.1\\r\\nHost: localhost\\r\\nConnection: close\\r\\n\\r\\n' >&3 && head -n1 <&3 | grep -q ' 200 '"]
ENTRYPOINT ["dotnet", "LabSoft.WebApi.dll"]
