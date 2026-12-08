# Dockerfile для OnlineStore.Client (ЛР №8 — контейнеризация клиента)
# Клиент можно запускать на хосте или в отдельном контейнере.
# Адрес сервера берётся из переменных окружения ONLINESTORE_HOST / ONLINESTORE_PORT.

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY OnlineStore.Shared/OnlineStore.Shared.csproj ./OnlineStore.Shared/
COPY OnlineStore.Client/OnlineStore.Client.csproj ./OnlineStore.Client/
RUN dotnet restore OnlineStore.Client/OnlineStore.Client.csproj

COPY OnlineStore.Shared/ ./OnlineStore.Shared/
COPY OnlineStore.Client/ ./OnlineStore.Client/
WORKDIR /src/OnlineStore.Client
RUN dotnet publish OnlineStore.Client.csproj -c Release -o /app/publish

FROM mcr.microsoft.com/dotnet/runtime:8.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish ./

ENV ONLINESTORE_HOST=onlinestore-server \
    ONLINESTORE_PORT=5000

ENTRYPOINT ["dotnet", "OnlineStore.Client.dll"]
