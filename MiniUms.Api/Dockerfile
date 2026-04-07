FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS base
WORKDIR /app
EXPOSE 8080

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY ["MiniUms.Core/MiniUms.Core.csproj", "MiniUms.Core/"]
COPY ["MiniUms.Api/MiniUms.Api.csproj", "MiniUms.Api/"]
RUN dotnet restore "MiniUms.Api/MiniUms.Api.csproj"
COPY . .
RUN dotnet publish "MiniUms.Api/MiniUms.Api.csproj" -c Release -o /app/publish --no-restore

FROM base AS final
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "MiniUms.Api.dll"]
