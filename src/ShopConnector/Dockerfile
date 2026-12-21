# Build context: the repository root (docker build -f src/ShopConnector/Dockerfile .)
# A JIT image: EF Core's experimental Native AOT mode fails at publish in EF 10 (specs/005-catalog-events/research.md R3).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props ./
COPY src/ShopClient/ src/ShopClient/
COPY src/ShopConnector/ src/ShopConnector/
RUN dotnet publish src/ShopConnector/ShopConnector.csproj -c Release -o /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out/ /app/
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["/app/shop-connector"]
