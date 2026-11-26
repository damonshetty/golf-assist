# Container image for Azure Container Apps. Build locally or in CI. Do not include secrets in the context.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
LABEL org.opencontainers.image.source=https://github.com/damonshetty/golf-assist

WORKDIR /src
COPY . .
RUN dotnet publish src/GolfAssist.Api -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
COPY data/sample /app/data/sample
COPY data/geo /app/data/geo
# ids/README are in git; courses.json is gitignored and is only present when built from a machine that has the snapshot.
COPY data/launch92 /app/data/launch92
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "GolfAssist.Api.dll"]
