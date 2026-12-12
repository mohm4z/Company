# Build context: the solution root (backend/). Test tool only, never deployed.
#   docker build -f Tests/Grpc.LoadBalancing.Probe/Dockerfile -t grpc-probe .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish "Tests/Grpc.LoadBalancing.Probe/Grpc.LoadBalancing.Probe.csproj" -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
USER $APP_UID
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Grpc.LoadBalancing.Probe.dll"]
