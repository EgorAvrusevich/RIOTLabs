# ЛР №5. Репликация данных и отказоустойчивость распределенного приложения

Продолжение проекта OnlineStore (вариант 1 — интернет-магазин), выполнено на
основе ЛР №4.

Архитектура расширена до: **Client → Server → Primary + Replica**. Данные
предметной области хранятся в двух независимых экземплярах:

- **Primary** — основной экземпляр (`primary.db`), с которым сервер работает в
  штатном режиме;
- **Replica** — резервный экземпляр (`replica.db`), куда после каждого
  успешного изменения Primary передаются изменения.

Реализованный учебный цикл отказоустойчивости:

```
NORMAL → REPLICATION → FAILURE → FAILOVER → RECOVERY → SYNCHRONIZATION
```

## Часть 1. Организация основной и резервной копий данных

### Реплицируемые данные

Основной реплицируемый ресурс варианта 1 — **количество товара на складе**
(`Products.StockQuantity`): изменяется в ходе работы, имеет понятное состояние
(числовой остаток), легко проверить совпадение копий и связан с общим ресурсом
ЛР №2–№4. Реплицируются также заказы и платежи — полностью, снимком состояния.

### Создание Primary и Replica

Экземпляры — два независимых файла SQLite с одинаковой схемой:

| Экземпляр | Файл | Класс доступа |
| --- | --- | --- |
| Primary | `%LOCALAPPDATA%\OnlineStore\primary.db` | [AppDbContext.cs](OnlineStore.Server/Data/AppDbContext.cs) |
| Replica | `%LOCALAPPDATA%\OnlineStore\replica.db` | [ReplicaDbContext.cs](OnlineStore.Server/Data/ReplicaDbContext.cs) |

Начальное состояние: обе базы заполняются одинаковыми данными (2 клиента,
3 товара: Laptop — 10 шт., Mouse — 50 шт., Keyboard — 30 шт.) — идентификаторы
заданы явно, поэтому `Primary = Replica` ([DbInitializer.SeedReplica](OnlineStore.Server/Data/DbInitializer.cs)).

### Состояние экземпляров

Каждый экземпляр обернут в [DataNode](OnlineStore.Server/Replication/DataNode.cs),
который хранит состояние `AVAILABLE` / `UNAVAILABLE` и выполняет проверку
доступности (`CheckHealth` — попытка открыть соединение и выполнить запрос).

### Репликация

[ReplicationService](OnlineStore.Server/Replication/ReplicationService.cs)
после каждого успешного изменения Primary выполняет передачу изменений в
Replica (последовательная snapshot-репликация в одной транзакции). Если
Replica недоступна — изменение остается только в Primary, сервер продолжает
работать и пишет событие `Replication → FAIL`.

## Часть 2. Реализация и проверка репликации

Журнал сервера при обработке запроса (время, клиент, операция, экземпляр,
результат, событие репликации):

```
[14:25:10.100] Client 1 → START (ReserveProduct)
[14:25:10.110] Client 1 → LOCK
[14:25:10.120] REPLICATION → CHECK: Client 1 → ReserveProduct: Primary CHECK
[14:25:10.130] REPLICATION → CHECK: Primary AVAILABLE — запрос в Primary
[14:25:10.140] Client 1 → CHECK — Available = 10
[14:25:10.150] Client 1 → SUCCESS — New Available = 8 (Primary)
[14:25:10.160] REPLICATION → START: Client 1 → ReserveProduct
[14:25:10.170] REPLICATION → Snapshot Primary → Replica выполнен
[14:25:10.180] REPLICATION → SUCCESS: Primary = Replica
```

### Таблица результатов репликации

Начальное состояние: Laptop = 10, Mouse = 50, Keyboard = 30 (в обеих копиях).

| № | Операция | Primary до | Primary после | Replica до | Replica после | Репликация | Результат |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 1 | ReserveProduct Laptop, 2 шт. | 10 | 8 | 10 | 8 | SUCCESS | SUCCESS, остаток 8 |
| 2 | CreateOrder Mouse, 1 шт. | 50 | 49 | 50 | 49 | SUCCESS | SUCCESS, заказ #1 |
| 3 | CancelOrder #1 (возврат) | 49 | 50 | 49 | 50 | SUCCESS | SUCCESS, остаток 50 |

После каждой операции `Primary = Replica` — совпадение проверяется командой
клиента **12 (GetReplicationStatus)**, которая сравнивает состояние обоих
экземпляров и возвращает `Состояния идентичны`.

## Часть 3. Моделирование отказа и Failover

### Штатное состояние

```
Primary → AVAILABLE
Replica → AVAILABLE
```

### Моделирование отказа

Отказ моделируется командой клиента **13 (FailPrimary)** — Primary
переводится в `UNAVAILABLE` (имитация ошибки подключения: `CheckHealth`
возвращает false, сервер не пытается открыть соединение с этим узлом).
Сервер при этом не аварийно завершается — запрос обрабатывается через Replica.

### Журнал переключения (Failover)

```
[15:10:01.100] Client 1 → START (GetProducts)
[15:10:01.110] REPLICATION → CHECK: Primary CHECK
[15:10:01.120] REPLICATION → FAILOVER START: Primary UNAVAILABLE
[15:10:01.130] REPLICATION → CHECK: Replica CHECK
[15:10:01.140] REPLICATION → FAILOVER SUCCESS: Replica AVAILABLE — запрос перенаправлен в Replica
[15:10:01.160] Client 1 → END (GetProducts, Success=True)
```

### Таблица результатов отказа

Отказ смоделирован после успешной репликации (Laptop = 8 в обеих копиях).

| № | Клиент | Операция | Primary | Replica | Результат | Использованный экземпляр |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | Client 1 | GetProducts (Read) | UNAVAILABLE | AVAILABLE | SUCCESS | Replica |
| 2 | Client 2 | GetProducts (Read) | UNAVAILABLE | AVAILABLE | SUCCESS | Replica |
| 3 | Client 1 | ReserveProduct Laptop, 2 шт. (Update) | UNAVAILABLE | AVAILABLE | SUCCESS (8 → 6) | Replica |
| 4 | Client 2 | GetProduct Laptop (Read) | UNAVAILABLE | AVAILABLE | SUCCESS, остаток 6 | Replica |

Приложение продолжает обработку запросов при недоступном Primary. Если
недоступны оба экземпляра — клиент получает понятное сообщение
«Оба экземпляра данных недоступны».

## Часть 4. Восстановление и итоговый анализ

### Проверка согласованности после восстановления

Primary восстанавливается командой **14 (RestorePrimary)**. Во время отказа
изменения выполнялись только в Replica, поэтому после восстановления:

```
Primary:  Laptop = 8
Replica:  Laptop = 6
```

Ответ сервера фиксирует расхождение и указывает, что актуальное состояние —
в Replica.

Ответы на вопросы анализа:

1. **Какие операции выполнялись во время отказа?** GetProducts (чтение) и
   ReserveProduct (изменение остатка Laptop на 2).
2. **На каком экземпляре они выполнялись?** Все — в Replica (failover).
3. **Какие данные отличаются?** Остаток Laptop: Primary = 8, Replica = 6
   (изменение из Replica не дошло до Primary).
4. **Какая копия содержит актуальное состояние?** Replica — она пережила отказ
   и принимала изменения.
5. **Каким способом восстановить согласованность?** Полной синхронизацией
   Replica → Primary (команда Synchronize), затем контрольная операция
   подтверждает репликацию.

### Синхронизация

Команда **15 (Synchronize)** переносит актуальное состояние Replica → Primary
в одной транзакции:

```
Primary → AVAILABLE
Replica → AVAILABLE
        ↓ Synchronization (Replica → Primary)
Primary = Replica  (Laptop = 6 в обеих копиях)
```

Контрольная операция после восстановления: ReserveProduct в Primary →
репликация → `Primary = Replica` (Laptop = 5).

### Итоговый цикл отказоустойчивости

| Шаг | Событие | Состояние |
| --- | --- | --- |
| 1 | Штатный режим | Primary AVAILABLE, Replica AVAILABLE |
| 2 | Изменение в Primary | Primary: Laptop 10→8 |
| 3 | Репликация | Replica: Laptop 8 (Primary = Replica) |
| 4 | Отказ Primary | Primary UNAVAILABLE, Replica AVAILABLE |
| 5 | Failover | запросы перенаправлены в Replica |
| 6 | Работа через Replica | чтение и изменение успешны (Laptop 8→6) |
| 7 | Восстановление Primary | Primary AVAILABLE (Laptop = 8, расхождение) |
| 8 | Синхронизация | Primary: Laptop 8→6 (Replica → Primary) |
| 9 | Итог | Primary = Replica (Laptop = 5 после контрольной операции) |

## Unit-тесты

`dotnet test` — 26 тестов, все проходят:

- `Lab5Tests.cs` — 14 тестов ЛР №4 (адаптированы под маршрутизацию через
  Primary/Replica);
- `Lab5ReplicationTests.cs` — 12 новых тестов ЛР №5:

| Тест | Проверяет |
| --- | --- |
| Test1_InitialSeeded_PrimaryEqualsReplica | корректное создание начального состояния Primary и Replica |
| Test2_Replication_AfterUpdate_CopiesMatch | совпадение данных после успешной репликации |
| Test3_SequentialUpdates_CopiesStayConsistent | корректную обработку серии последовательных изменений |
| Test4_PrimaryFailure_Detected | определение недоступного Primary |
| Test5_Failover_SelectsAvailableReplica | выбор доступной Replica |
| Test6_AfterFailover_RequestsSucceedViaReplica | успешное выполнение запросов после Failover |
| Test7_PrimaryRecovery_NodeBackOnline | восстановление Primary |
| Test8_Synchronization_RemovesDivergence | синхронизацию после восстановления (устранение расхождений) |
| Test9_FullCycle_FinalStateConsistent | полный цикл: штатная работа → отказ → failover → recovery → sync → совпадение данных |
| Test10_BothNodesDown_ThrowsClearError | понятную ошибку при недоступности обоих экземпляров |
| Test11_ReplicaDown_NormalOperationContinues | продолжение работы Primary при недоступной Replica |
| Test12_Synchronize_FailsIfNodeUnavailable | корректный отказ синхронизации при недоступном узле |

## Запуск

### Обычный запуск (без Docker)

```bash
# сервер (создает и синхронизирует Primary и Replica)
dotnet run --project OnlineStore.Server

# клиент №1 и №2 (в отдельных терминалах)
dotnet run --project OnlineStore.Client -- 1
dotnet run --project OnlineStore.Client -- 2
```

### Контейнеризированный запуск (Дocker, ЛР №8)

Требуется [Docker Desktop](https://www.docker.com/products/docker-desktop/) с поддержкой Linux-контейнеров.

```bash
# Собрать и запустить все сервисы (сервер + клиент) через Docker Compose:
docker compose up --build

# Посмотреть состояние сервисов:
docker compose ps

# Посмотреть журналы:
docker compose logs -f

# Остановить сервисы:
docker compose down
```

Docker-конфигурация:

| Файл | Назначение |
| --- | --- |
| [OnlineStore.Server/Dockerfile](OnlineStore.Server/Dockerfile) | Многоэтапная сборка сервера: .NET 8 SDK → .NET 8 Runtime |
| [OnlineStore.Client/Dockerfile](OnlineStore.Client/Dockerfile) | Сборка клиента на .NET 8 SDK |
| [compose.yaml](compose.yaml) | Сервисы `onlinestore-server` (порт 5000, тома для БД) и `onlinestore-client` (подключается по имени сервиса внутри сети Docker) |

Переменные окружения:

| Переменная | Значение по умолчанию | Описание |
| --- | --- | --- |
| `ONLINESTORE_PORT` | `5000` | TCP-порт сервера |
| `ONLINESTORE_HOST` | `127.0.0.1` | Адрес сервера для клиента |
| `ONLINESTORE_DB_PATH` | `%LOCALAPPDATA%\OnlineStore\primary.db` | Путь к primary.db (в Docker: `/data/primary.db`) |
| `ONLINESTORE_REPLICA_DB_PATH` | `%LOCALAPPDATA%\OnlineStore\replica.db` | Путь к replica.db (в Docker: `/data/replica.db`) |

Клиент подключается к серверу по имени сервиса `onlinestore-server` (внутри сети Docker), а не через `localhost` — это соответствует требованию ЛР: контейнеры обращаются друг к другу по сетевым именам.

Данные БД хранятся в именованном томе `onlinestore-data` — сохраняются при пересоздании контейнеров.

Меню клиента: пункты 1–11 — операции ЛР №4; пункты 12–15 — операции ЛР №5:

| Пункт | Операция | Назначение |
| --- | --- | --- |
| 12 | GetReplicationStatus | состояние обоих экземпляров, сравнение копий, журнал |
| 13 | FailPrimary | моделирование отказа Primary |
| 14 | RestorePrimary | восстановление Primary (показывает расхождения) |
| 15 | Synchronize | синхронизация Replica → Primary |

Тесты: `dotnet test OnlineStore.Tests`.

## Обработка ошибок

| Ситуация | Поведение |
| --- | --- |
| Сервер недоступен | клиент сообщает «сервер недоступен» (`SocketException`) |
| Primary недоступен | failover → запросы через Replica |
| Replica недоступна | изменение выполняется в Primary, событие `Replication → FAIL`, сервер продолжает работать |
| Оба экземпляра недоступны | клиенту возвращается «Оба экземпляра данных недоступны» |
| Ошибка подключения/чтения/изменения | `Response.Success = false` с описанием, сервер не падает |
| Ошибка репликации | журнал `Replication → FAIL`, работа продолжается |
| Нарушение согласованности | обнаруживается сравнением, устраняется Synchronize |
| Невозможность failover | `FAILOVER FAIL` + понятная ошибка клиенту |
| Невозможность синхронизации | `SYNC FAIL` + понятная ошибка клиенту |
| Некорректный запрос клиента | «Неизвестная операция» / «Некорректный JSON» / «Отсутствует операция» |

Приложение не аварийно завершается ни при одной из ожидаемых ошибок.

### Обработка ошибок в контейнерах

| Ситуация | Поведение |
| --- | --- |
| Ошибка сборки Docker-образа | `docker build` завершается с кодом ≠ 0, сообщение об ошибке выводится в консоль |
| Контейнер не удалось запустить | `docker compose up` показывает `Exited` с кодом ошибки; посмотреть — `docker logs <имя>` |
| Сервер недоступен | Клиент пробует подключиться 30 секунд с интервалом 2 сек, затем сообщает «сервер недоступен» |
| Нужный сервис недоступен | Сервер возвращает понятную ошибку «Оба экземпляра данных недоступны» |
| Некорректный запрос | `Response.Success = false` с описанием («Некорректный JSON», «Отсутствует операция» и т.д.) |
| Контейнер остановился во время операции | После `docker start` (или `docker compose up`) сервис восстанавливается, данные сохраняются в томе |
| Порт занят | `docker compose` сообщает об ошибке привязки порта; изменить опубликованный порт в `compose.yaml` |
| Ошибка конфигурации Compose | `docker compose config` покажет ошибку YAML/сервиса |

## Контрольные вопросы

Ответы — в [ОТВЕТЫ_на_контрольные_вопросы.md](ОТВЕТЫ_на_контрольные_вопросы.md).

## Ключевые понятия

- **Репликация** — поддержание нескольких копий одних и тех же данных; в ЛР —
  передача снимка Primary → Replica после каждого успешного изменения.
- **Отказоустойчивость** — способность системы продолжать работу при отказе
  компонента; в ЛР — продолжение обработки запросов после отказа Primary.
- **Failover** — автоматическое переключение с отказавшего экземпляра на
  доступный резервный.
- **Recovery** — восстановление экземпляра и его повторная синхронизация.
- Репликация и отказоустойчивость связаны, но не одинаковы: копии данных —
  необходимое условие failover, но переключение требует также обнаружения
  отказа, маршрутизации запросов и синхронизации после восстановления.
