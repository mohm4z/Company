# Build context: the solution root.
#   docker build -f Platform/Integration/deploy/Dockerfile -t integration-api .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish "Platform/Integration/src/Integration.Api/Integration.Api.csproj" -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
# Round-2 A-09: run as the image's unprivileged "app" user (UID $APP_UID = 1654), never root. Nothing is written
# under /app; Data Protection keys live in Redis. The Helm chart also sets runAsNonRoot and a read-only root.
USER $APP_UID
EXPOSE 8080 8081
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Integration.Api.dll"]
