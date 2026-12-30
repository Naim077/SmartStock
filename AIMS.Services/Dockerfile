# Build from the repository root so all referenced AIMS projects are available.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY . .

RUN dotnet restore AIMS.Services/AIMS.Services.csproj
RUN dotnet publish AIMS.Services/AIMS.Services.csproj \
    --configuration Release \
    --output /app/publish \
    --no-restore

# Run the published ASP.NET Core service on Render's HTTP port.
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

COPY --from=build /app/publish .

ENV ASPNETCORE_URLS=http://+:10000
EXPOSE 10000

ENTRYPOINT ["dotnet", "AIMS.Services.dll"]
