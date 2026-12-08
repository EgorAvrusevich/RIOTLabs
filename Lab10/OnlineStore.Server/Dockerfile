# Dockerfile для OnlineStore.Server (ЛР №8 — контейнеризация распределённого приложения)
# Многоэтапная сборка:
#  Этап 1 (build): сборка приложения с помощью .NET SDK
#  Этап 2 (run):   запуск опубликованного приложения на .NET Runtime

# -------------------------------------------------
# Этап 1: сборка
# -------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# Копируем файлы проектов для восстановления зависимостей
COPY OnlineStore.Shared/OnlineStore.Shared.csproj ./OnlineStore.Shared/
COPY OnlineStore.Server/OnlineStore.Server.csproj ./OnlineStore.Server/
RUN dotnet restore OnlineStore.Server/OnlineStore.Server.csproj

# Копируем остальные файлы и публикуем приложение
# (restore выполняется внутри контейнера, чтобы избежать путей к пакетам хоста)
COPY OnlineStore.Shared/ ./OnlineStore.Shared/
COPY OnlineStore.Server/ ./OnlineStore.Server/
WORKDIR /src/OnlineStore.Server
RUN dotnet publish OnlineStore.Server.csproj -c Release -o /app/publish

# -------------------------------------------------
# Этап 2: запуск
# -------------------------------------------------
FROM mcr.microsoft.com/dotnet/runtime:8.0 AS runtime
WORKDIR /app

# Копируем опубликованные файлы из этапа сборки
COPY --from=build /app/publish ./

# Переменные окружения со значениями по умолчанию
# ONLINESTORE_PORT — порт, на котором сервер принимает TCP-подключения
# ONLINESTORE_DB_PATH — путь к файлу primary.db (volume монтируется в /data/primary.db)
# ONLINESTORE_REPLICA_DB_PATH — путь к файлу replica.db (volume монтируется в /data/replica.db)
ENV ONLINESTORE_PORT=5000 \
    ONLINESTORE_DB_PATH=/data/primary.db \
    ONLINESTORE_REPLICA_DB_PATH=/data/replica.db

# Документируемый порт сервера (не публикуется автоматически)
EXPOSE 5000

# Точка входа: запуск сервера
ENTRYPOINT ["dotnet", "OnlineStore.Server.dll"]
