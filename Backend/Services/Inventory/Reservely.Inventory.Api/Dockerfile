# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Backend/Directory.Build.props Backend/
COPY Backend/BuildingBlocks/Security/ Backend/BuildingBlocks/Security/
COPY Backend/Services/Inventory/ Backend/Services/Inventory/
RUN dotnet publish Backend/Services/Inventory/Reservely.Inventory.Api/Reservely.Inventory.Api.csproj \
    -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
COPY --from=build /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "Reservely.Inventory.Api.dll"]
