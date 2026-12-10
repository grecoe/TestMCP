FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY src/TestMcp.Server/TestMcp.Server.csproj src/TestMcp.Server/
RUN dotnet restore src/TestMcp.Server/TestMcp.Server.csproj
COPY src/TestMcp.Server/ src/TestMcp.Server/
RUN dotnet publish src/TestMcp.Server/TestMcp.Server.csproj \
    --configuration Release --no-restore --output /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
ENV URLS=http://0.0.0.0:8080
EXPOSE 8080
COPY --from=build /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "TestMcp.Server.dll"]
