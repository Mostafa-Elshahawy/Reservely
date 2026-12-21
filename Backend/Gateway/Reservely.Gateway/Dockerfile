# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS restore
WORKDIR /src

COPY ["Backend/Gateway/Reservely.Gateway/Reservely.Gateway.csproj", "Backend/Gateway/Reservely.Gateway/"]
COPY ["Backend/Directory.Build.props", "Backend/"]

COPY Backend/BuildingBlocks/Reservely.Observability/Reservely.Observability.csproj Backend/BuildingBlocks/Reservely.Observability/
RUN dotnet restore "Backend/Gateway/Reservely.Gateway/Reservely.Gateway.csproj"

FROM restore AS publish
COPY Backend/BuildingBlocks/Reservely.Observability/ Backend/BuildingBlocks/Reservely.Observability/
COPY Backend/BuildingBlocks/Security/ Backend/BuildingBlocks/Security/
COPY Backend/Gateway/Reservely.Gateway/ Backend/Gateway/Reservely.Gateway/
RUN dotnet publish "Backend/Gateway/Reservely.Gateway/Reservely.Gateway.csproj" \
    --configuration Release \
    --no-restore \
    --output /app/publish \
    /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

COPY --from=publish /app/publish .
RUN chown -R "$APP_UID:$APP_UID" /app

USER $APP_UID
ENTRYPOINT ["dotnet", "Reservely.Gateway.dll"]
