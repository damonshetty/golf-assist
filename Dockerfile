# Container image for Azure Container Apps. Build locally or in CI.
# Includes the public 92-course snapshot. Secrets (Foundry key, access tokens) are supplied at runtime only.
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
COPY data/launch92 /app/data/launch92
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8080
ENV GolfAssist__DataPath=/app/data/launch92/courses.json
ENV GolfAssist__ListingBaseUrl=https://ukgolfmap.co.uk
EXPOSE 8080
ENTRYPOINT ["dotnet", "GolfAssist.Api.dll"]
