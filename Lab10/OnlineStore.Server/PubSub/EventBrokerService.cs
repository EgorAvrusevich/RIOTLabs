using System.Text.Json;
using OnlineStore.Shared.Events;

namespace OnlineStore.Server.PubSub;

/// <summary>
/// Журнальная запись о публикации события (Publisher/Broker).
/// </summary>
public class PublishLogEntry
{
    public DateTime Time { get; init; } = DateTime.Now;
    public string Publisher { get; init; } = string.Empty;
    public EventType EventType { get; init; }
    public int EntityId { get; init; }
    public string Result { get; init; } = string.Empty;
    public string Details { get; init; } = string.Empty;
}

/// <summary>
/// Координатор Pub/Sub-модели (ЛР №6).
/// - Создает Broker(-ов), Publisher и Subscriber;
/// - регистрирует подписчиков на типы событий;
/// - принимает события от сервера и публикует через Broker;
/// - поддерживает несколько Broker (Часть 5) и очередь с повторной доставкой.
/// </summary>
public class EventBrokerService
{
    private readonly object _sync = new();

    public Publisher Publisher { get; }
    public List<Broker> Brokers { get; } = new();
    public List<ISubscriber> Subscribers { get; } = new();

    public List<PublishLogEntry> PublishLog { get; } = new();

    /// <summary>Очередь событий для повторной доставки (Часть 5).</summary>
    public PendingEventQueue PendingQueue { get; } = new();

    public EventBrokerService()
    {
        var primaryBroker = new Broker("Broker-1");
        Brokers.Add(primaryBroker);
        Publisher = new Publisher(primaryBroker);
    }

    /// <summary>Добавляет второй Broker (Часть 5 — работа с несколькими Broker).</summary>
    public Broker AddBroker(string name)
    {
        var broker = new Broker(name);
        lock (_sync)
        {
            Brokers.Add(broker);
        }
        return broker;
    }

    /// <summary>Регистрирует Subscriber на указанные типы событий во всех Broker.</summary>
    public void RegisterSubscriber(ISubscriber subscriber, params EventType[] eventTypes)
    {
        lock (_sync)
        {
            if (!Subscribers.Contains(subscriber))
                Subscribers.Add(subscriber);
        }

        foreach (var broker in Brokers)
            broker.Subscribe(subscriber, eventTypes);
    }

    /// <summary>
    /// Добавляет нового Subscriber в runtime (Часть 4).
    /// Publisher не изменяется — новый Subscriber получает события автоматически.
    /// </summary>
    public void AddSubscriber(ISubscriber subscriber, params EventType[] eventTypes)
    {
        RegisterSubscriber(subscriber, eventTypes);
        var types = string.Join(", ", eventTypes);
        Console.WriteLine(
            $"[{DateTime.Now:HH:mm:ss.fff}] {subscriber.Name} → ЗАРЕГИСТРИРОВАН" +
            $" (подписки: {types})");
    }

    /// <summary>
    /// Публикует событие через все Broker.
    /// </summary>
    public List<PublishResult> Publish(Event @event, string clientTag)
    {
        var results = new List<PublishResult>();
        lock (_sync)
        {
            foreach (var broker in Brokers)
            {
                var result = PublisherWithBroker(broker, @event, clientTag);
                results.Add(result);

                var logEntry = new PublishLogEntry
                {
                    Publisher = Publisher.Name,
                    EventType = @event.Type,
                    EntityId = @event.EntityId,
                    Result = result.Success ? "PUBLISH" : "PUBLISH FAIL",
                    Details = result.Message
                };
                PublishLog.Add(logEntry);
                if (PublishLog.Count > 500)
                    PublishLog.RemoveAt(0);
            }
        }
        return results;
    }

    private PublishResult PublisherWithBroker(Broker broker, Event @event, string clientTag)
    {
        if (broker == Publisher.Broker)
            return Publisher.Publish(@event, clientTag);

        // Второй Broker: публикация через его же Publisher (для единообразия логики).
        var tempPublisher = new Publisher(broker);
        return tempPublisher.Publish(@event, clientTag);
    }

    public void ClearPendingQueue()
    {
        PendingQueue.Clear();
    }

    /// <summary>Моделирование отказа одного Subscriber.</summary>
    public void FailSubscriber(ISubscriber subscriber)
    {
        if (subscriber is SubscriberBase sb)
            sb.TakeOffline();
    }

    /// <summary>Восстановление Subscriber.</summary>
    public void RestoreSubscriber(ISubscriber subscriber)
    {
        if (subscriber is SubscriberBase sb)
            sb.BringOnline();
    }

    /// <summary>Проверить, что Subscriber получает только интересующие его события.</summary>
    public bool IsSubscribed(ISubscriber subscriber, EventType type)
    {
        lock (_sync)
        {
            return subscriber.SubscribedTypes.Contains(type);
        }
    }
}

/// <summary>
/// Очередь событий, которые не были доставлены (Subscriber был недоступен).
/// Фоновая доставка с повторными попытками (Часть 5).
/// </summary>
public class PendingEventQueue
{
    private readonly List<PendingEvent> _pending = new();
    private readonly object _sync = new();

    public void Enqueue(Event @event, string clientTag, int maxAttempts = 3)
    {
        lock (_sync)
        {
            _pending.Add(new PendingEvent
            {
                Event = @event,
                ClientTag = clientTag,
                Attempt = 0,
                MaxAttempts = maxAttempts
            });
        }
    }

    public List<PendingEvent> Snapshot()
    {
        lock (_sync)
        {
            return _pending.ToList();
        }
    }

    public int Count
    {
        get { lock (_sync) return _pending.Count; }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _pending.Clear();
        }
    }
}

public class PendingEvent
{
    public Event Event { get; init; } = null!;
    public string ClientTag { get; init; } = string.Empty;
    public int Attempt { get; set; }
    public int MaxAttempts { get; init; } = 3;
}