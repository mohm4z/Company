# Build context: the solution root. Development and CI only (the app refuses any other environment).
#   docker build -f Tools/MockPartner/Dockerfile -t mockpartner .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish "Tools/MockPartner/MockPartner.csproj" -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
USER $APP_UID
EXPOSE 8080
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "MockPartner.dll"]
