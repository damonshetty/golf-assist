# Container image for Azure Container Apps (Phase 1). Not built or pushed in Phase 0.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/GolfAssist.Api -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
# The full course export is mounted or baked in at deploy time; the sample is the fallback.
COPY data/sample /app/data/sample
COPY data/geo /app/data/geo
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "GolfAssist.Api.dll"]
