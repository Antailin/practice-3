FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src
COPY Api/ .
RUN dotnet publish -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:9.0
RUN apt-get update && apt-get install -y --no-install-recommends libsqlite3-0 && rm -rf /var/lib/apt/lists/* \
    && mkdir /data && chown app /data
WORKDIR /app
COPY --from=build /app/ .
ENV ASPNETCORE_HTTP_PORTS=8080 Clothing__Database=/data/clothing.db
EXPOSE 8080
USER app
ENTRYPOINT ["dotnet","ClothingApi.dll"]
