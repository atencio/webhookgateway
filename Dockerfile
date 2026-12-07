# Etapa 1: Restaurar y compilar
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY . .
RUN dotnet restore WebhookGateway.sln
RUN dotnet publish src/WebhookGateway.Api/WebhookGateway.Api.csproj -c Release -o /app/publish --no-restore

# Etapa 2: Runtime ligero
FROM mcr.microsoft.com/dotnet/aspnet:8.0-alpine
WORKDIR /app
COPY --from=build /app/publish .
# Garantiza que wwwroot/index.html esté presente en producción
COPY --from=build /src/src/WebhookGateway.Api/wwwroot ./wwwroot
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "WebhookGateway.Api.dll"]