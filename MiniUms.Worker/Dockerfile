FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS base
WORKDIR /app

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY ["MiniUms.Core/MiniUms.Core.csproj", "MiniUms.Core/"]
COPY ["MiniUms.Worker/MiniUms.Worker.csproj", "MiniUms.Worker/"]
RUN dotnet restore "MiniUms.Worker/MiniUms.Worker.csproj"
COPY . .
RUN dotnet publish "MiniUms.Worker/MiniUms.Worker.csproj" -c Release -o /app/publish --no-restore

FROM base AS final
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "MiniUms.Worker.dll"]
