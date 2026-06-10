FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
WORKDIR /app
# Web UI (HTTP), MQTT (plain) and MQTT (TLS)
EXPOSE 80
EXPOSE 1883
EXPOSE 8883

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore as a distinct layer so dependency restore is cached across source changes.
COPY global.json ./
COPY MQTTServer/MQTTServer.csproj MQTTServer/
COPY MQTTServer.Backend/MQTTServer.Backend.csproj MQTTServer.Backend/
COPY MQTTServer.Client/MQTTServer.Client.csproj MQTTServer.Client/
RUN dotnet restore "MQTTServer/MQTTServer.csproj"

COPY . ./
RUN dotnet publish "MQTTServer/MQTTServer.csproj" -c Release -o /app/publish

FROM base AS final
WORKDIR /app
COPY --from=build /app/publish .
# Run as the non-root user provided by the .NET base image.
USER app
ENTRYPOINT ["dotnet", "MQTTServer.dll"]
