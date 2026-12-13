# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS restore
WORKDIR /src

COPY ["Backend/Reservely.API/Reservely.API.csproj", "Backend/Reservely.API/"]
COPY ["Backend/Reservely.Infrastructure/Reservely.Infrastructure.csproj", "Backend/Reservely.Infrastructure/"]
COPY ["Backend/Reserverly.Application/Reserverly.Application.csproj", "Backend/Reserverly.Application/"]
COPY ["Backend/Reserverly.Domain/Reserverly.Domain.csproj", "Backend/Reserverly.Domain/"]
COPY ["Backend/Services/Inventory/Reservely.Inventory.Domain/Reservely.Inventory.Domain.csproj", "Backend/Services/Inventory/Reservely.Inventory.Domain/"]
COPY ["Backend/Services/Inventory/Reservely.Inventory.Infrastructure/Reservely.Inventory.Infrastructure.csproj", "Backend/Services/Inventory/Reservely.Inventory.Infrastructure/"]
COPY ["Backend/Services/Reservation/Reservely.Reservation.Domain/Reservely.Reservation.Domain.csproj", "Backend/Services/Reservation/Reservely.Reservation.Domain/"]
COPY ["Backend/Services/Reservation/Reservely.Reservation.Infrastructure/Reservely.Reservation.Infrastructure.csproj", "Backend/Services/Reservation/Reservely.Reservation.Infrastructure/"]
COPY ["Backend/Directory.Build.props", "Backend/"]

RUN dotnet restore "Backend/Reservely.API/Reservely.API.csproj"

FROM restore AS publish
COPY Backend/BuildingBlocks/Security/ Backend/BuildingBlocks/Security/
COPY Backend/Services/Inventory/ Backend/Services/Inventory/
COPY Backend/Services/Reservation/ Backend/Services/Reservation/
COPY Backend/Reservely.API/ Backend/Reservely.API/
COPY Backend/Reservely.Infrastructure/ Backend/Reservely.Infrastructure/
COPY Backend/Reserverly.Application/ Backend/Reserverly.Application/
COPY Backend/Reserverly.Domain/ Backend/Reserverly.Domain/
RUN dotnet publish "Backend/Reservely.API/Reservely.API.csproj" \
    --configuration Release \
    --no-restore \
    --output /app/publish \
    /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

COPY --from=publish /app/publish .
RUN mkdir -p /app/Logs && chown -R "$APP_UID:$APP_UID" /app

USER $APP_UID
ENTRYPOINT ["dotnet", "Reservely.API.dll"]
