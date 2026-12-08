using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OnlineStore.Server.Cluster;
using OnlineStore.Server.PubSub;
using OnlineStore.Server.Replication;
using OnlineStore.Server.Services;
using OnlineStore.Shared.Cluster;
using OnlineStore.Shared.Events;
using OnlineStore.Shared.Models;
using OnlineStore.Shared.Protocol;

namespace OnlineStore.Server.Handlers;

/// <summary>
/// Обработчик запросов клиентов.
/// Клиент не обращается к БД напрямую: сервер принимает запрос, выполняет
/// бизнес-логику, обращается к экземплярам данных (Primary/Replica) и
/// возвращает результат.
/// </summary>
public class OperationHandler
{
    private readonly IOrderService _orderService;
    private readonly IProductService _productService;
    private readonly ReplicationService _replication;
    private readonly EventBrokerService _events;
    private readonly ClusterService _cluster;

    public OperationHandler(ReplicationService replication)
    {
        _replication = replication;
        _orderService = new OrderService(replication);
        _productService = new ProductService(replication);
        _events = new EventBrokerService();
        _cluster = new ClusterService();
        SetupSubscribers();
    }

    /// <summary>
    /// Регистрация подписчиков Pub/Sub (ЛР №6).
    /// </summary>
    private void SetupSubscribers()
    {
        var logger = new LoggerSubscriber();
        var stock = new StockServiceSubscriber();
        var notification = new NotificationServiceSubscriber();
        var analytics = new AnalyticsServiceSubscriber();

        _events.RegisterSubscriber(logger);
        _events.RegisterSubscriber(stock);
        _events.RegisterSubscriber(notification);
        _events.RegisterSubscriber(analytics);

        // Второй Broker (Часть 5 — работа с несколькими Broker).
        _events.AddBroker("Broker-2");
        _events.RegisterSubscriber(logger, EventType.OrderCreated, EventType.PaymentCompleted);
        _events.RegisterSubscriber(notification, EventType.OrderCreated);
    }

    public Response Handle(Request request, string clientTag = "Client")
    {
        try
        {
            return request.Operation.ToLower() switch
            {
                "getproducts" => HandleGetProducts(),
                "getproduct" => HandleGetProduct(request.Payload),
                "createorder" => HandleCreateOrder(request.Payload, clientTag),
                "reserveproduct" => HandleReserveProduct(request.Payload, clientTag),
                "cancelorder" => HandleCancelOrder(request.Payload),
                "payorder" => HandlePayOrder(request.Payload),
                "getstate" => HandleGetState(),
                "resetdatabase" => HandleResetDatabase(),

                // Операции ЛР №5: репликация и отказоустойчивость.
                "getreplicationstatus" => HandleGetReplicationStatus(),
                "failprimary" => HandleFailPrimary(),
                "restoreprimary" => HandleRestorePrimary(),
                "synchronize" => HandleSynchronize(),

                // Операции ЛР №7: выбор лидера, консенсус.
                "clusterstatus" => HandleClusterStatus(),
                "electleader" => HandleElectLeader(),
                "heartbeat" => HandleHeartbeat(),
                "failnode" => HandleFailNode(request.Payload),
                "restorenode" => HandleRestoreNode(request.Payload),
                "propose" => HandlePropose(request.Payload),
                "clusterlog" => HandleClusterLog(),
                "experiments" => HandleExperiments(),

                // Операции ЛР №6: Pub/Sub события и подписчики.
                "pubsubstatus" => HandlePubSubStatus(),
                "publish" => HandlePublish(request.Payload),
                "failservice" => HandleFailService(request.Payload),
                "restoreservice" => HandleRestoreService(request.Payload),
                "addsubscriber" => HandleAddSubscriber(request.Payload),
                "secondbroker" => HandleSecondBroker(),
                "resetpubsub" => HandleResetPubSub(),
                _ => new Response
                {
                    Success = false,
                    Message = $"Неизвестная операция: '{request.Operation}'"
                }
            };
        }
        catch (DbUpdateException ex)
        {
            return new Response
            {
                Success = false,
                Message = $"Нарушение ограничения БД: {ex.InnerException?.Message ?? ex.Message}"
            };
        }
        catch (ArgumentException ex)
        {
            return new Response { Success = false, Message = $"Ошибка данных: {ex.Message}" };
        }
        catch (InvalidOperationException ex)
        {
            return new Response { Success = false, Message = $"Ошибка операции: {ex.Message}" };
        }
        catch (Exception ex)
        {
            return new Response { Success = false, Message = $"Внутренняя ошибка: {ex.Message}" };
        }
    }

    private Response HandleGetProducts()
    {
        var products = _productService.GetProducts();
        return new Response
        {
            Success = true,
            Message = $"Получено {products.Count} товаров",
            Data = products
        };
    }

    private Response HandleGetProduct(Dictionary<string, object> payload)
    {
        var productId = GetInt(payload, "productId");
        var product = _orderService.GetProduct(productId);
        if (product == null)
            return new Response { Success = false, Message = $"Товар с ID={productId} не найден" };

        return new Response
        {
            Success = true,
            Message = $"Товар '{product.Name}': остаток {product.StockQuantity}",
            Data = product
        };
    }

    private Response HandleCreateOrder(Dictionary<string, object> payload, string clientTag)
    {
        var customerId = GetInt(payload, "customerId");
        var items = GetItems(payload);
        var useTransaction = GetBool(payload, "useTransaction", defaultValue: true);
        var simulateError = GetBool(payload, "simulateError", defaultValue: false);
        var delayMs = GetInt(payload, "delayMs", required: false, defaultValue: 0);

        var (order, events) = _orderService.CreateOrder(
            customerId, items, useTransaction, simulateError, delayMs, clientTag);

        // Публикация доменных событий через Pub/Sub (Publisher → Broker → Subscriber).
        PublishDomainEvents(events, clientTag);

        return new Response
        {
            Success = true,
            Message = $"Заказ #{order.Id} создан. Сумма: {order.TotalAmount:C}" +
                      (useTransaction ? " [COMMIT]" : " [без транзакции]"),
            Data = order,
            Events = events.Select(e => e.Name).ToList()
        };
    }

    private Response HandleReserveProduct(Dictionary<string, object> payload, string clientTag)
    {
        var productId = GetInt(payload, "productId");
        var quantity = GetInt(payload, "quantity", required: false, defaultValue: 1);
        var delayMs = GetInt(payload, "delayMs", required: false, defaultValue: 0);

        var (success, remaining, message) =
            _orderService.ReserveProduct(productId, quantity, delayMs, clientTag);

        if (success)
        {
            // Изменение остатка — доменное событие StockUpdated.
            PublishDomainEvent(EventType.StockUpdated, productId,
                new Dictionary<string, object>
                {
                    ["ProductId"] = productId,
                    ["ReservedQuantity"] = quantity,
                    ["RemainingStock"] = remaining
                }, clientTag);
        }

        return new Response
        {
            Success = success,
            Message = message,
            Data = new { RemainingStock = remaining }
        };
    }

    private Response HandleCancelOrder(Dictionary<string, object> payload)
    {
        var orderId = GetInt(payload, "orderId");
        var (order, events) = _orderService.CancelOrder(orderId);

        // Публикация доменных событий через Pub/Sub.
        PublishDomainEvents(events, "Server");

        return new Response
        {
            Success = true,
            Message = $"Заказ #{orderId} отменен [COMMIT]",
            Data = order,
            Events = events.Select(e => e.Name).ToList()
        };
    }

    private Response HandlePayOrder(Dictionary<string, object> payload)
    {
        var orderId = GetInt(payload, "orderId");
        var amount = GetDecimal(payload, "amount");
        var (payment, events) = _orderService.PayOrder(orderId, amount);

        // Публикация доменных событий через Pub/Sub.
        PublishDomainEvents(events, "Server");

        return new Response
        {
            Success = true,
            Message = $"Оплата заказа #{orderId} выполнена. Платеж #{payment!.Id} [COMMIT]",
            Data = payment,
            Events = events.Select(e => e.Name).ToList()
        };
    }

    private Response HandleGetState()
    {
        var state = _orderService.GetState();
        return new Response
        {
            Success = true,
            Message = $"Состояние БД: товаров={state.Products.Count}, " +
                      $"заказов={state.Orders.Count}, платежей={state.Payments.Count}",
            Data = state
        };
    }

    private Response HandleResetDatabase()
    {
        _orderService.ResetDatabase();
        return new Response
        {
            Success = true,
            Message = "Оба экземпляра (Primary и Replica) сброшены к начальному состоянию",
            Data = BuildStatus()
        };
    }

    // ---------------- Операции ЛР №5 ----------------

    private ReplicationStatus BuildStatus()
    {
        string? StockOf(DataNode node)
        {
            try
            {
                var product = node.ReadState().Products.FirstOrDefault(p => p.Id == 1);
                return product != null
                    ? $"{product.Name} = {product.StockQuantity}"
                    : "нет данных";
            }
            catch
            {
                return null;
            }
        }

        return new ReplicationStatus
        {
            PrimaryStatus = _replication.Primary.Status.ToString().ToUpperInvariant(),
            ReplicaStatus = _replication.Replica.Status.ToString().ToUpperInvariant(),
            Comparison = _replication.Primary.IsAvailable && _replication.Replica.IsAvailable
                ? _replication.CompareStates()
                : "сравнение невозможно (есть недоступный экземпляр)",
            PrimaryStock = StockOf(_replication.Primary),
            ReplicaStock = StockOf(_replication.Replica),
            LastLog = _replication.Log.TakeLast(10)
                .Select(e => $"[{e.Time:HH:mm:ss.fff}] {e.Event}: {e.Details}")
                .ToList()
        };
    }

    private Response HandleGetReplicationStatus()
    {
        var status = BuildStatus();
        return new Response
        {
            Success = true,
            Message = $"Primary → {status.PrimaryStatus}, Replica → {status.ReplicaStatus}. " +
                      $"Товар №1: [{status.PrimaryStock ?? "n/a"}] / [{status.ReplicaStock ?? "n/a"}]. " +
                      $"Сравнение: {status.Comparison}",
            Data = status
        };
    }

    private Response HandleFailPrimary()
    {
        try
        {
            _replication.Primary.TakeOffline();
            var status = BuildStatus();
            return new Response
            {
                Success = true,
                Message = $"Primary → UNAVAILABLE (моделирование отказа). " +
                          $"Replica → {status.ReplicaStatus}. Следующий запрос будет выполнен через Replica.",
                Data = status
            };
        }
        catch (InvalidOperationException ex)
        {
            return new Response { Success = false, Message = ex.Message };
        }
    }

    private Response HandleRestorePrimary()
    {
        try
        {
            _replication.Primary.BringOnline();
            var status = BuildStatus();
            bool diverged = status.Comparison != "Состояния идентичны";
            return new Response
            {
                Success = true,
                Message = $"Primary → AVAILABLE. " +
                          (diverged
                              ? $"Обнаружено расхождение копий: {status.Comparison}. " +
                                "Выполните синхронизацию (Synchronize), чтобы восстановить согласованность."
                              : "Копии согласованы."),
                Data = status
            };
        }
        catch (InvalidOperationException ex)
        {
            return new Response { Success = false, Message = ex.Message };
        }
    }

    private Response HandleSynchronize()
    {
        var ok = _replication.SynchronizeAfterRecovery();
        var status = BuildStatus();
        return new Response
        {
            Success = ok,
            Message = ok
                ? $"Синхронизация выполнена: Primary = Replica. Сравнение: {status.Comparison}"
                : "Синхронизация не выполнена",
            Data = status
        };
    }

    // ---------------- Операции ЛР №6: Pub/Sub ----------------

    private Response HandlePubSubStatus()
    {
        var map = _events.Publisher.Broker.GetSubscriptionMap();
        var subscriptions = map.ToDictionary(
            kv => kv.Key.ToString(),
            kv => kv.Value);
        var recentPublishes = _events.PublishLog.TakeLast(10)
            .Select(e => $"[{e.Time:HH:mm:ss.fff}] {e.Publisher} → {e.EventType} " +
                         $"(EntityId={e.EntityId}): {e.Result} — {e.Details}")
            .ToList();
        var recentDeliveries = _events.Publisher.Broker.DeliveryLog.TakeLast(10)
            .Select(d => $"[{d.Time:HH:mm:ss.fff}] {d.Broker} → {d.Subscriber} " +
                         $"({d.EventType}): {d.Result} — {d.Details}")
            .ToList();

        return new Response
        {
            Success = true,
            Message = $"Pub/Sub: {_events.Brokers.Count} Broker, {_events.Subscribers.Count} Subscriber",
            Data = new
            {
                Brokers = _events.Brokers.Select(b => b.Name).ToList(),
                Subscribers = _events.Subscribers.Select(s => s.Name).ToList(),
                Subscriptions = subscriptions,
                RecentPublishes = recentPublishes,
                RecentDeliveries = recentDeliveries
            }
        };
    }

    private Response HandlePublish(Dictionary<string, object> payload)
    {
        var type = GetEventType(payload, "eventType", required: true);
        var entityId = GetInt(payload, "entityId", required: false, defaultValue: 0);
        var eventObj = new Event(type, entityId, payload);

        var results = _events.Publish(eventObj, "Client");
        var allSuccess = results.All(r => r.Success);

        return new Response
        {
            Success = allSuccess,
            Message = allSuccess
                ? $"Событие {type} опубликовано через {results.Count} Broker"
                : $"Событие {type} опубликовано с ошибками: {string.Join("; ", results.Select(r => r.Message))}",
            Data = results.Select(r => new
            {
                r.Event.Type,
                r.Event.EntityId,
                r.Success,
                r.Message,
                Delivered = r.Delivery?.DeliveredCount,
                Failed = r.Delivery?.FailedCount
            }).ToList()
        };
    }

    private Response HandleFailService(Dictionary<string, object> payload)
    {
        var serviceName = payload.TryGetValue("service", out var value)
            ? value?.ToString() ?? string.Empty
            : string.Empty;

        var subscriber = _events.Subscribers.FirstOrDefault(s =>
            string.Equals(s.Name, serviceName, StringComparison.OrdinalIgnoreCase));

        if (subscriber == null)
            return new Response
            {
                Success = false,
                Message = $"Subscriber '{serviceName}' не найден. Доступны: " +
                          string.Join(", ", _events.Subscribers.Select(s => s.Name))
            };

        _events.FailSubscriber(subscriber);
        return new Response
        {
            Success = true,
            Message = $"Subscriber {subscriber.Name} → UNAVAILABLE (моделирование отказа)"
        };
    }

    private Response HandleRestoreService(Dictionary<string, object> payload)
    {
        var serviceName = payload.TryGetValue("service", out var value)
            ? value?.ToString() ?? string.Empty
            : string.Empty;

        var subscriber = _events.Subscribers.FirstOrDefault(s =>
            string.Equals(s.Name, serviceName, StringComparison.OrdinalIgnoreCase));

        if (subscriber == null)
            return new Response
            {
                Success = false,
                Message = $"Subscriber '{serviceName}' не найден"
            };

        _events.RestoreSubscriber(subscriber);
        return new Response
        {
            Success = true,
            Message = $"Subscriber {subscriber.Name} → AVAILABLE (восстановление)"
        };
    }

    private Response HandleAddSubscriber(Dictionary<string, object> payload)
    {
        var serviceName = payload.TryGetValue("service", out var value)
            ? value?.ToString() ?? string.Empty
            : string.Empty;

        var typeNames = payload.TryGetValue("eventTypes", out var typesValue)
            ? (typesValue as System.Text.Json.JsonElement?)?.EnumerateArray()
                .Select(e => e.GetString()!)
                .ToList()
            : new List<string>();

        var eventTypes = typeNames
            .Select(ParseEventType)
            .Where(t => t.HasValue)
            .Select(t => t!.Value)
            .ToArray();

        if (eventTypes.Length == 0)
            eventTypes = new[] { EventType.OrderCreated };

        ISubscriber newSubscriber = serviceName.ToLower() switch
        {
            "loggerservice" or "logger" => new LoggerSubscriber(),
            "stockservice" or "stock" => new StockServiceSubscriber(),
            "notificationservice" or "notification" => new NotificationServiceSubscriber(),
            "analyticsservice" or "analytics" => new AnalyticsServiceSubscriber(),
            _ => new NotificationServiceSubscriber()
        };

        _events.AddSubscriber(newSubscriber, eventTypes);
        return new Response
        {
            Success = true,
            Message = $"Добавлен Subscriber {newSubscriber.Name} " +
                      $"(подписки: {string.Join(", ", eventTypes)})",
            Data = new { newSubscriber.Name, EventTypes = eventTypes.Select(t => t.ToString()).ToList() }
        };
    }

    private Response HandleSecondBroker()
    {
        var broker = _events.AddBroker("Broker-2");
        return new Response
        {
            Success = true,
            Message = $"Добавлен Broker {broker.Name}. Всего Broker: {_events.Brokers.Count}"
        };
    }

    private Response HandleResetPubSub()
    {
        LoggerSubscriber.Journal.Clear();
        StockServiceSubscriber.Journal.Clear();
        NotificationServiceSubscriber.Journal.Clear();
        AnalyticsServiceSubscriber.Reset();
        _events.PublishLog.Clear();
        _events.Publisher.Broker.DeliveryLog.Clear();
        _events.PendingQueue.Clear();

        return new Response
        {
            Success = true,
            Message = "Журналы Pub/Sub сброшены"
        };
    }

    private static EventType? ParseEventType(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        return Enum.TryParse<EventType>(name, true, out var result) ? result : null;
    }

    private static EventType GetEventType(Dictionary<string, object> payload, string key, bool required = true)
    {
        if (!payload.TryGetValue(key, out var value))
        {
            if (required)
                throw new ArgumentException($"Отсутствует параметр: {key}");
            return EventType.OrderCreated;
        }

        var name = value?.ToString() ?? string.Empty;
        var parsed = ParseEventType(name);
        if (parsed == null)
            throw new ArgumentException($"Неизвестный тип события: '{name}'");
        return parsed.Value;
    }

    /// <summary>
    /// Публикует доменное событие через Pub/Sub (Publisher → Broker → Subscriber).
    /// </summary>
    private void PublishDomainEvent(EventType type, int entityId, Dictionary<string, object> payload, string clientTag)
    {
        var @event = new Event(type, entityId, payload);
        _events.Publish(@event, clientTag);
    }

    /// <summary>
    /// Публикует доменное событие через Pub/Sub (Publisher → Broker → Subscriber).
    /// Используется бизнес-операциями: создание заказа, отмена, оплата, резервирование.
    /// </summary>
    private void PublishDomainEvent(EventType type, Dictionary<string, object> payload, string clientTag)
    {
        int entityId = payload.TryGetValue("OrderId", out var oid) && oid is int i ? i : 0;
        var @event = new Event(type, entityId, payload);
        _events.Publish(@event, clientTag);
    }

    /// <summary>Публикует все доменные события, сгенерированные бизнес-операцией.</summary>
    private void PublishDomainEvents(List<DomainEvent> events, string clientTag)
    {
        foreach (var de in events)
        {
            var type = de.Name switch
            {
                "OrderCreated" => EventType.OrderCreated,
                "OrderCancelled" => EventType.OrderCancelled,
                "PaymentCompleted" => EventType.PaymentCompleted,
                "StockUpdated" => EventType.StockUpdated,
                _ => (EventType?)null
            };

            if (type.HasValue)
                PublishDomainEvent(type.Value, de.Payload, clientTag);
        }
    }

    private static List<OrderItem> GetItems(Dictionary<string, object> payload)
    {
        if (!payload.TryGetValue("items", out var value))
            throw new ArgumentException("Отсутствует обязательный параметр: items");

        var itemsJson = JsonSerializer.Serialize(value);
        var items = JsonSerializer.Deserialize<List<OrderItem>>(
            itemsJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        if (items == null || items.Count == 0)
            throw new ArgumentException("Заказ должен содержать хотя бы один товар");

        return items;
    }

    private static int GetInt(
        Dictionary<string, object> payload,
        string key,
        bool required = true,
        int defaultValue = 0)
    {
        if (!payload.TryGetValue(key, out var value))
        {
            if (required)
                throw new ArgumentException($"Отсутствует обязательный параметр: {key}");
            return defaultValue;
        }

        return value switch
        {
            JsonElement json => json.ValueKind == JsonValueKind.Number
                ? json.GetInt32()
                : throw new ArgumentException($"Параметр {key} должен быть числом"),
            int i => i,
            long l => (int)l,
            _ => Convert.ToInt32(value)
        };
    }

    private static decimal GetDecimal(Dictionary<string, object> payload, string key)
    {
        if (!payload.TryGetValue(key, out var value))
            throw new ArgumentException($"Отсутствует обязательный параметр: {key}");

        return value switch
        {
            JsonElement json => json.GetDecimal(),
            decimal d => d,
            double dbl => (decimal)dbl,
            int i => i,
            _ => Convert.ToDecimal(value)
        };
    }

    private static bool GetBool(
        Dictionary<string, object> payload,
        string key,
        bool defaultValue)
    {
        if (!payload.TryGetValue(key, out var value))
            return defaultValue;

        return value switch
        {
            JsonElement json => json.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String => bool.Parse(json.GetString()!),
                _ => Convert.ToBoolean(json.ToString())
            },
            bool b => b,
            string s => bool.Parse(s),
            _ => Convert.ToBoolean(value)
        };
    }

    // ==================== Операции ЛР №7: кластер, лидер, консенсус ====================

    private Response HandleClusterStatus()
    {
        var summary = _cluster.GetStatusSummary();
        return new Response
        {
            Success = true,
            Message = summary,
            Data = new
            {
                Nodes = _cluster.Nodes.OrderBy(n => n.Id).Select(n => new
                {
                    n.Id,
                    Name = n.Name,
                    Status = n.Status.ToString().ToUpperInvariant(),
                    Role = n.Role.ToString().ToUpperInvariant(),
                    IsAvailable = n.IsAvailable
                }).ToList(),
                Leader = _cluster.Leader?.Name ?? "нет",
                AvailableCount = _cluster.AvailableCount,
                MajorityNeeded = _cluster.MajorityNeeded()
            }
        };
    }

    private Response HandleElectLeader()
    {
        try
        {
            _cluster.ElectLeader();
            return new Response
            {
                Success = true,
                Message = $"Лидер выбран: {_cluster.Leader?.Name ?? "нет"}",
                Data = BuildClusterData()
            };
        }
        catch (Exception ex)
        {
            return new Response { Success = false, Message = $"Ошибка выбора лидера: {ex.Message}" };
        }
    }

    private Response HandleHeartbeat()
    {
        try
        {
            // Все доступные узлы "отвечают" на heartbeat перед проверкой.
            foreach (var node in _cluster.Nodes.Where(n => n.IsAvailable))
                _cluster.RespondToHeartbeat(node.Id);

            _cluster.CheckHeartbeats();
            return new Response
            {
                Success = true,
                Message = "Проверка heartbeat выполнена",
                Data = BuildClusterData()
            };
        }
        catch (Exception ex)
        {
            return new Response { Success = false, Message = $"Ошибка проверки heartbeat: {ex.Message}" };
        }
    }

    private Response HandleFailNode(Dictionary<string, object> payload)
    {
        var nodeId = GetInt(payload, "nodeId");
        try
        {
            _cluster.FailNode(nodeId);
            return new Response
            {
                Success = true,
                Message = $"Node {nodeId} → FAILED",
                Data = BuildClusterData()
            };
        }
        catch (Exception ex)
        {
            return new Response { Success = false, Message = $"Ошибка отказа узла: {ex.Message}" };
        }
    }

    private Response HandleRestoreNode(Dictionary<string, object> payload)
    {
        var nodeId = GetInt(payload, "nodeId");
        try
        {
            _cluster.RestoreNode(nodeId);
            return new Response
            {
                Success = true,
                Message = $"Node {nodeId} → AVAILABLE",
                Data = BuildClusterData()
            };
        }
        catch (Exception ex)
        {
            return new Response { Success = false, Message = $"Ошибка восстановления узла: {ex.Message}" };
        }
    }

    private Response HandlePropose(Dictionary<string, object> payload)
    {
        var key = GetString(payload, "key");
        var value = GetStringOrNull(payload, "value");
        int leaderId;
        if (payload.TryGetValue("leaderId", out var lid))
            leaderId = Convert.ToInt32(lid);
        else if (payload.TryGetValue("nodeId", out var nid))
            leaderId = Convert.ToInt32(nid);
        else
            leaderId = _cluster.Leader?.Id ?? 0;

        try
        {
            var result = _cluster.ProposeAndVote(key, value, leaderId);
            return new Response
            {
                Success = result.Achieved,
                Message = result.Message,
                Data = new
                {
                    result.ProposalId,
                    Key = key,
                    Value = value,
                    result.YesVotes,
                    result.NoVotes,
                    result.MajorityNeeded,
                    result.Achieved,
                    Votes = _cluster.Votes.Select(v => new
                    {
                        v.NodeName,
                        v.Yes,
                        v.Reason,
                        v.Time
                    }).ToList()
                }
            };
        }
        catch (Exception ex)
        {
            return new Response { Success = false, Message = $"Ошибка консенсуса: {ex.Message}" };
        }
    }

    private Response HandleClusterLog()
    {
        return new Response
        {
            Success = true,
            Message = $"Записей в журнале: {_cluster.GetLogLines().Count}",
            Data = new { Log = _cluster.GetLogLines() }
        };
    }

    private Response HandleExperiments()
    {
        // Запускает серию из 4 экспериментов из задания ЛР №7.
        var results = new List<object>();

        // Сброс к начальному состоянию: все узлы AVAILABLE, выбор лидера.
        lock (typeof(ClusterService)) { }
        ResetClusterForExperiments();

        // Эксперимент 1: все 5 узлов доступны.
        _cluster.ElectLeader();
        var exp1 = _cluster.ProposeAndVote("ConfigurationVersion", "10", _cluster.Leader?.Id ?? 0);
        results.Add(new { Experiment = 1, Result = exp1.Achieved ? "CONSENSUS ACHIEVED" : "CONSENSUS NOT ACHIEVED", Details = $"5/5 узлов, лидера {_cluster.Leader?.Name}" });

        // Эксперимент 2: отказ одного узла (Node 5).
        _cluster.FailNode(5);
        // При отказе лидера произойдет ре-выбор автоматически.
        var exp2 = _cluster.ProposeAndVote("ConfigurationVersion", "11", _cluster.Leader?.Id ?? 0);
        results.Add(new { Experiment = 2, Result = exp2.Achieved ? "CONSENSUS ACHIEVED" : "CONSENSUS NOT ACHIEVED", Details = $"4/5 узлов, лидера {_cluster.Leader?.Name}" });

        // Эксперимент 3: отказ двух узлов (Node 4, Node 5).
        _cluster.FailNode(4);
        var exp3 = _cluster.ProposeAndVote("ConfigurationVersion", "12", _cluster.Leader?.Id ?? 0);
        results.Add(new { Experiment = 3, Result = exp3.Achieved ? "CONSENSUS ACHIEVED" : "CONSENSUS NOT ACHIEVED", Details = $"3/5 узлов, лидера {_cluster.Leader?.Name}" });

        // Эксперимент 4: отказ трех узлов (Node 3, Node 4, Node 5) -> majority невозможен.
        _cluster.FailNode(3);
        var exp4 = _cluster.ProposeAndVote("ConfigurationVersion", "13", _cluster.Leader?.Id ?? 0);
        results.Add(new { Experiment = 4, Result = exp4.Achieved ? "CONSENSUS ACHIEVED" : "CONSENSUS NOT ACHIEVED", Details = $"2/5 узлов, консенсус невозможен" });

        // Восстанавливаем узлы для дальнейшей работы.
        for (int i = 3; i <= 5; i++)
            _cluster.RestoreNode(i);
        _cluster.ElectLeader();

        return new Response
        {
            Success = true,
            Message = "Эксперименты завершены",
            Data = new
            {
                Results = results,
                Log = _cluster.GetLogLines().TakeLast(60)
            }
        };
    }

    private void ResetClusterForExperiments()
    {
        // Восстановить все узлы (AVAILABLE) и сбросить роли к FOLLOWER.
        foreach (var node in _cluster.Nodes)
        {
            node.Status = NodeStatus.Available;
            node.Role = NodeRole.Follower;
        }
        _cluster.ElectLeader();
    }

    private object BuildClusterData()
    {
        return new
        {
            Nodes = _cluster.Nodes.OrderBy(n => n.Id).Select(n => new
            {
                n.Id,
                Name = n.Name,
                Status = n.Status.ToString().ToUpperInvariant(),
                Role = n.Role.ToString().ToUpperInvariant(),
                IsAvailable = n.IsAvailable
            }).ToList(),
            Leader = _cluster.Leader?.Name ?? "нет",
            AvailableCount = _cluster.AvailableCount,
            MajorityNeeded = _cluster.MajorityNeeded()
        };
    }

    private static string GetString(Dictionary<string, object> payload, string key)
    {
        if (!payload.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value?.ToString()))
            throw new ArgumentException($"Отсутствует обязательный параметр: {key}");
        return value.ToString()!;
    }

    private static string? GetStringOrNull(Dictionary<string, object> payload, string key)
    {
        if (!payload.TryGetValue(key, out var value) || value == null)
            return null;
        return value.ToString();
    }
}
