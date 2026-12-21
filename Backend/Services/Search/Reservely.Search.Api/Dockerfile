# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Backend/Directory.Build.props Backend/
COPY Backend/BuildingBlocks/Reservely.Observability/ Backend/BuildingBlocks/Reservely.Observability/
COPY Backend/BuildingBlocks/Reservely.Contracts/ Backend/BuildingBlocks/Reservely.Contracts/
COPY Backend/BuildingBlocks/Reservely.Messaging/ Backend/BuildingBlocks/Reservely.Messaging/
COPY Backend/Services/Search/Reservely.Search.Api/ Backend/Services/Search/Reservely.Search.Api/
RUN dotnet publish Backend/Services/Search/Reservely.Search.Api/Reservely.Search.Api.csproj -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
COPY --from=build /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "Reservely.Search.Api.dll"]
