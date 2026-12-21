# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Backend/Directory.Build.props Backend/
COPY Backend/BuildingBlocks/Reservely.Observability/ Backend/BuildingBlocks/Reservely.Observability/
COPY Backend/Services/Auth/ Backend/Services/Auth/
RUN dotnet publish Backend/Services/Auth/Reservely.Auth.Api/Reservely.Auth.Api.csproj \
    -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
COPY --from=build /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "Reservely.Auth.Api.dll"]
