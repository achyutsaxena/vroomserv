# Builds the screens and the server from source; nothing but Docker is needed.
# The race server program is not included: Vroom Helper sends it from your own copy of the game.
FROM node:24.24.0-bookworm-slim AS web
WORKDIR /src/web
COPY web/package.json web/package-lock.json ./
RUN npm ci
COPY web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:9.0.321-bookworm-slim AS server
WORKDIR /src
COPY global.json ./
COPY shared/ shared/
COPY server/Vroomserv.Server/ server/Vroomserv.Server/
RUN dotnet publish server/Vroomserv.Server -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:9.0.23-bookworm-slim
WORKDIR /app
COPY --from=server /app ./
COPY --from=web /src/web/dist ./wwwroot
# A new volume takes this owner, so the app can write to it.
RUN mkdir /data && chown 1000:1000 /data
USER 1000:1000
EXPOSE 8100 9600/tcp 9600/udp 8081
ENTRYPOINT ["dotnet", "Vroomserv.Server.dll"]
