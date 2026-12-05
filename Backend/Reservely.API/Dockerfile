# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS restore
WORKDIR /src

COPY ["Backend/Reservely.API/Reservely.API.csproj", "Backend/Reservely.API/"]
COPY ["Backend/Reservely.Infrastructure/Reservely.Infrastructure.csproj", "Backend/Reservely.Infrastructure/"]
COPY ["Backend/Reserverly.Application/Reserverly.Application.csproj", "Backend/Reserverly.Application/"]
COPY ["Backend/Reserverly.Domain/Reserverly.Domain.csproj", "Backend/Reserverly.Domain/"]
COPY ["Backend/Directory.Build.props", "Backend/"]

RUN dotnet restore "Backend/Reservely.API/Reservely.API.csproj"

FROM restore AS publish
COPY Backend/ Backend/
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
