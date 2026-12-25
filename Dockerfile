FROM node:22-bookworm-slim AS frontend
WORKDIR /src

COPY package.json package-lock.json ./
RUN npm ci

COPY DocVersion.Server/tsconfig.json DocVersion.Server/
COPY DocVersion.Server/src/ DocVersion.Server/src/
COPY DocVersion.Server/wwwroot/ DocVersion.Server/wwwroot/
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY DocVersion.Core/DocVersion.Core.csproj DocVersion.Core/
COPY DocVersion.Server/DocVersion.Server.csproj DocVersion.Server/
RUN dotnet restore DocVersion.Server/DocVersion.Server.csproj

COPY DocVersion.Core/ DocVersion.Core/
COPY DocVersion.Server/ DocVersion.Server/
COPY --from=frontend /src/DocVersion.Server/wwwroot/ DocVersion.Server/wwwroot/
RUN dotnet publish DocVersion.Server/DocVersion.Server.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
RUN apt-get update && apt-get install -y --no-install-recommends curl && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
RUN mkdir -p /app/Data && chown $APP_UID /app/Data

ENV ASPNETCORE_HTTP_PORTS=8080
ENV Storage__Path=/app/Data/files
EXPOSE 8080
USER $APP_UID

ENTRYPOINT ["dotnet", "DocVersion.Server.dll"]
