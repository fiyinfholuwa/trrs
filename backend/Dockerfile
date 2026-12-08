# TRRS API: build from the backend/ folder (the API embeds ../../db/schema.sql).
#   docker build -t trrs-api backend
#   docker run -p 8080:8080 -e PORT=8080 -e ConnectionStrings__Trrs="Server=...;Database=...;User ID=...;Password=..." trrs-api

# ---- build ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# Restore first so the package layer is cached between builds.
COPY src/Trrs.Core/Trrs.Core.csproj src/Trrs.Core/
COPY src/Trrs.Api/Trrs.Api.csproj src/Trrs.Api/
RUN dotnet restore src/Trrs.Api/Trrs.Api.csproj
COPY db/ db/
COPY src/Trrs.Core/ src/Trrs.Core/
COPY src/Trrs.Api/ src/Trrs.Api/
RUN dotnet publish src/Trrs.Api/Trrs.Api.csproj -c Release -o /app --no-restore

# ---- run ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_ENVIRONMENT=Production
# Render (and most hosts) pass the port in $PORT. --urls overrides the localhost:5080 in appsettings.json.
EXPOSE 10000
USER $APP_UID
CMD ["sh", "-c", "exec dotnet Trrs.Api.dll --urls http://0.0.0.0:${PORT:-10000}"]
