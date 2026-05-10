# ── Build stage ───────────────────────────────────────────────────────────────
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY src/AIEventProcessor.API/AIEventProcessor.API.csproj ./AIEventProcessor.API/
RUN dotnet restore ./AIEventProcessor.API/AIEventProcessor.API.csproj

COPY src/AIEventProcessor.API/ ./AIEventProcessor.API/
RUN dotnet publish ./AIEventProcessor.API/AIEventProcessor.API.csproj \
    -c Release -o /app/publish --no-restore

# ── Runtime stage ─────────────────────────────────────────────────────────────
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app

# Non-root user for security
RUN adduser --disabled-password --gecos "" appuser
USER appuser

COPY --from=build /app/publish .

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "AIEventProcessor.API.dll"]
