# Build context: the repository root (docker build -f src/ShopConnector/Dockerfile .)
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
RUN apt-get update && apt-get install -y --no-install-recommends clang zlib1g-dev && rm -rf /var/lib/apt/lists/*
WORKDIR /src
COPY global.json Directory.Build.props ./
COPY src/ShopClient/ src/ShopClient/
COPY src/ShopConnector/ src/ShopConnector/
RUN dotnet publish src/ShopConnector/ShopConnector.csproj -c Release -o /out

FROM mcr.microsoft.com/dotnet/runtime-deps:10.0
WORKDIR /app
COPY --from=build /out/shop-connector /app/shop-connector
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["/app/shop-connector"]
