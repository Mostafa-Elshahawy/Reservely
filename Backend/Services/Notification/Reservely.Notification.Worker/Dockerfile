# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Backend/Directory.Build.props Backend/
COPY Backend/BuildingBlocks/Reservely.Observability/ Backend/BuildingBlocks/Reservely.Observability/
COPY Backend/BuildingBlocks/Reservely.Contracts/ Backend/BuildingBlocks/Reservely.Contracts/
COPY Backend/BuildingBlocks/Reservely.Messaging/ Backend/BuildingBlocks/Reservely.Messaging/
COPY Backend/Services/Notification/Reservely.Notification.Worker/ Backend/Services/Notification/Reservely.Notification.Worker/
RUN dotnet publish Backend/Services/Notification/Reservely.Notification.Worker/Reservely.Notification.Worker.csproj -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:10.0
WORKDIR /app
COPY --from=build /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "Reservely.Notification.Worker.dll"]
