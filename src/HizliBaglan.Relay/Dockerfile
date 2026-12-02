FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY src/HizliBaglan.Core/HizliBaglan.Core.csproj src/HizliBaglan.Core/
COPY src/HizliBaglan.Relay/HizliBaglan.Relay.csproj src/HizliBaglan.Relay/
RUN dotnet restore src/HizliBaglan.Relay/HizliBaglan.Relay.csproj
COPY src/ src/
RUN dotnet publish src/HizliBaglan.Relay/HizliBaglan.Relay.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/runtime:8.0
WORKDIR /app
COPY --from=build /app/publish .
ENV PORT=5150
ENV HOST=0.0.0.0
EXPOSE 5150
ENTRYPOINT ["dotnet", "HizliBaglan.Relay.dll"]
