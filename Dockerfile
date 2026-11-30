# Infra file: on the homelab host, changes here are held until approved (GitHub "homelab-infra" environment, or sudo homelab-deploy approve).
# Build
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
# Warnings stay errors in CI; here a newer SDK patch adding an analyzer warning shouldn't break a deploy.
RUN dotnet test --configuration Release -p:TreatWarningsAsErrors=false \
 && dotnet publish src/HomelabDashboard.Web -c Release -o /app --no-restore -p:TreatWarningsAsErrors=false \
 && mkdir /keys

# Run: chiseled image = no shell, no package manager, non-root user by default.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled
WORKDIR /app
COPY --from=build /app .
# Owned by the non-root app user so the named volume mounted here is writable.
COPY --from=build --chown=$APP_UID /keys /keys
ENV ASPNETCORE_HTTP_PORTS=8090
EXPOSE 8090
HEALTHCHECK --interval=30s --timeout=5s --start-period=30s \
  CMD ["dotnet", "/app/HomelabDashboard.Web.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "/app/HomelabDashboard.Web.dll"]
