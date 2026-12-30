# Run the SDK on the builder's own architecture. The publish output is portable IL
# with no native libraries, so one publish serves every target platform; without
# this, the arm64 release image compiles under QEMU emulation, which is very slow.
# A dependency with architecture-specific assets would need TARGETARCH handling here.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

COPY ["Directory.Build.props", "Directory.Packages.props", "FamilyLibrarian.slnx", "./"]
COPY ["src/FamilyLibrarian.Domain/FamilyLibrarian.Domain.csproj", "src/FamilyLibrarian.Domain/"]
COPY ["src/FamilyLibrarian.Contracts/FamilyLibrarian.Contracts.csproj", "src/FamilyLibrarian.Contracts/"]
COPY ["src/FamilyLibrarian.Application/FamilyLibrarian.Application.csproj", "src/FamilyLibrarian.Application/"]
COPY ["src/FamilyLibrarian.Infrastructure/FamilyLibrarian.Infrastructure.csproj", "src/FamilyLibrarian.Infrastructure/"]
COPY ["src/FamilyLibrarian.Web.Client/FamilyLibrarian.Web.Client.csproj", "src/FamilyLibrarian.Web.Client/"]
COPY ["src/FamilyLibrarian.Web/FamilyLibrarian.Web.csproj", "src/FamilyLibrarian.Web/"]
RUN dotnet restore "src/FamilyLibrarian.Web/FamilyLibrarian.Web.csproj"

COPY . .
# Release builds pass the git tag (without the leading "v"); local builds keep
# the Version in Directory.Build.props.
ARG APP_VERSION=
RUN dotnet publish "src/FamilyLibrarian.Web/FamilyLibrarian.Web.csproj" --configuration Release --no-restore --output /app/publish /p:UseAppHost=false ${APP_VERSION:+/p:Version=$APP_VERSION}

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime-base
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080
# Deliberately not ASPNETCORE_FORWARDEDHEADERS_ENABLED=true: that setting
# clears ForwardedHeadersOptions' KnownProxies/KnownNetworks, so it trusts
# X-Forwarded-For from any caller, not just the deployment's actual reverse
# proxy. Program.cs configures forwarded headers explicitly instead, reading
# trusted proxy networks from the ReverseProxy:TrustedNetworks configuration
# key — see docs/06-deployment-and-recovery.md.
# Baked in (while still root) so a fresh named volume mounted at this path on
# first run inherits this ownership instead of root:root — the security
# pipeline's storage zones live here, and the app runs as the non-root
# $APP_UID user below.
#
# libgssapi-krb5-2 isn't in this base image; without it Npgsql's GSS
# encryption probe against Postgres fails and logs "Cannot load library
# libgssapi_krb5.so.2" straight to stderr on every startup (Npgsql falls
# back automatically either way, but the noise obscures real warnings).
#
# Upgrade these installed packages because the base image can lag Ubuntu fixes.
# The .NET 11 base image is Ubuntu 26.04, where the apt library package is
# libapt-pkg7.0 (libapt-pkg6.0t64 only exists on 24.04, so naming it fails the build).
# Re-check the package names whenever the base image moves to a new Ubuntu release.
# CI Trivy gates on fixable HIGH/CRITICAL findings. --only-upgrade is a
# no-op once the base image already ships the fixed version.
# Use Ubuntu's Azure mirror over HTTPS, retaining Ubuntu's signing keys.
# Bound archive retries and fail an incomplete index refresh at its source.
RUN sed -i \
        -e '/^URIs:/ s|http://|https://|g' \
        -e '/^URIs:/ s|https://archive\.ubuntu\.com/ubuntu/|https://azure.archive.ubuntu.com/ubuntu/|g' \
        -e '/^URIs:/ s|https://security\.ubuntu\.com/ubuntu/|https://azure.archive.ubuntu.com/ubuntu/|g' \
        /etc/apt/sources.list.d/ubuntu.sources \
    && printf '%s\n' \
        'Acquire::Retries "3";' \
        'Acquire::https::Timeout "30";' \
        'APT::Update::Error-Mode "any";' \
        > /etc/apt/apt.conf.d/80-family-librarian-build \
    && apt-get update \
    && apt-get install -y --no-install-recommends --only-upgrade apt libapt-pkg7.0 libc6 libc-bin \
    && apt-get install -y --no-install-recommends bzip2 libgssapi-krb5-2 \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir -p /data/family-librarian \
    && chown -R $APP_UID:$APP_UID /data/family-librarian
EXPOSE 8080
ENTRYPOINT ["dotnet", "FamilyLibrarian.Web.dll"]

# Debug-only prerequisites are deliberately built before any application output
# is copied. Source changes therefore rebuild the application layer without
# rerunning apt or downloading vsdbg. The local VS Code tasks build and tag this
# target as family-librarian:debug-base, refreshing it at most once per UTC day.
# DEBUG_BASE_REFRESH participates in the RUN cache key; changing it explicitly
# refreshes the runtime parent, package index, packages, and debugger download.
FROM runtime-base AS debug-base
ARG DEBUG_BASE_REFRESH=manual
LABEL org.family-librarian.debug-base.refresh-date="${DEBUG_BASE_REFRESH}"
USER root
RUN echo "Refreshing debug prerequisites for ${DEBUG_BASE_REFRESH}" \
    && apt-get update \
    && apt-get install -y --no-install-recommends curl unzip \
    && curl -sSL https://aka.ms/getvsdbgsh | bash /dev/stdin -v latest -l /remote_debugger \
    && apt-get purge -y --auto-remove curl unzip \
    && rm -rf /var/lib/apt/lists/*
USER $APP_UID

# The debug application is only the cached prerequisite base plus the latest
# published app. Used exclusively by compose.debug-attach.yaml.
#
# This exists so attaching does not have to copy the debugger in. VS Code's copy
# writes thousands of small files, and when the target was a Windows bind mount
# every one of them crossed the Docker Desktop filesystem bridge — which is what
# made attaching take minutes. Baked into a layer, it is already there.
#
# Declared BEFORE `final` deliberately: the last stage in a Dockerfile is what a
# bare `docker build` produces, and that must never be the stage carrying a
# debugger. Release builds get `final`; only an explicit `target: debug` gets this.
FROM debug-base AS debug
COPY --from=build /app/publish .
USER $APP_UID

FROM runtime-base AS runtime
COPY --from=build /app/publish .

FROM runtime AS final
USER $APP_UID
