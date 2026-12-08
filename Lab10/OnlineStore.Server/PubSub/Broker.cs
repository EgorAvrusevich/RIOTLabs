using System.Text.Json;
using OnlineStore.Shared.Events;

namespace OnlineStore.Server.PubSub;

/// <summary>
/// Результат доставки одного подписчику.
/// </summary>
public enum DeliveryResult
{
    Success,
    Failed,
    Skipped
}

/// <summary>
/// Запись о доставке события одному Subscriber.
/// </summary>
public class DeliveryLogEntry
{
    public DateTime Time { get; init; } = DateTime.Now;
    public string Broker { get; init; } = string.Empty;
    public string Subscriber { get; init; } = string.Empty;
    public EventType EventType { get; init; }
    public DeliveryResult Result { get; init; }
    public string Details { get; init; } = string.Empty;
}

/// <summary>
/// Broker — центральный компонент модели Publish/Subscribe.
/// Принимает события от Publisher, хранит подписки и доставляет события
/// подходящим Subscriber. Продолжает работать при отказе отдельного
/// Subscriber.
/// </summary>
public class Broker
{
    private readonly object _sync = new();
    private readonly Dictionary<EventType, List<ISubscriber>> _subscriptions = new();

    public string Name { get; }
    public List<DeliveryLogEntry> DeliveryLog { get; } = new();

    public Broker(string name)
    {
        Name = name;
    }

    /// <summary>Регистрация подписчика на указанные типы событий.</summary>
    public void Subscribe(ISubscriber subscriber, params EventType[] eventTypes)
    {
        lock (_sync)
        {
            foreach (var type in eventTypes)
            {
                if (!_subscriptions.ContainsKey(type))
                    _subscriptions[type] = new List<ISubscriber>();
                if (!_subscriptions[type].Contains(subscriber))
                    _subscriptions[type].Add(subscriber);
            }
        }
    }

    /// <summary>Отмена подписки.</summary>
    public void Unsubscribe(ISubscriber subscriber, params EventType[] eventTypes)
    {
        lock (_sync)
        {
            foreach (var type in eventTypes)
            {
                if (_subscriptions.TryGetValue(type, out var list))
                    list.Remove(subscriber);
            }
        }
    }

    /// <summary>Получить список подписчиков для типа события.</summary>
    public List<ISubscriber> GetSubscribers(EventType type)
    {
        lock (_sync)
        {
            return _subscriptions.TryGetValue(type, out var list)
                ? list.ToList()
                : new List<ISubscriber>();
        }
    }

    /// <summary>
    /// Принимает событие от Publisher и доставляет его всем подписчикам,
    /// заинтересованным в этом типе событий. Обработка каждого Subscriber
    /// независима — отказ одного не влияет на остальных.
    /// </summary>
    public BrokerDeliveryResult Publish(Event @event, string publisherTag)
    {
        var result = new BrokerDeliveryResult
        {
            Event = @event,
            BrokerName = Name,
            Publisher = publisherTag,
            Time = DateTime.Now
        };

        var subscribers = GetSubscribers(@event.Type);
        result.SubscribersNotified = subscribers.Count;

        if (subscribers.Count == 0)
        {
            result.Details = "Нет подписчиков на тип события";
            LogDelivery(@event, null, DeliveryResult.Skipped, result.Details);
            return result;
        }

        foreach (var subscriber in subscribers)
        {
            try
            {
                var (success, message) = subscriber.HandleEvent(@event);
                if (success)
                {
                    result.DeliveredCount++;
                    LogDelivery(@event, subscriber, DeliveryResult.Success, message);
                }
                else
                {
                    result.FailedCount++;
                    LogDelivery(@event, subscriber, DeliveryResult.Failed, message);
                }
            }
            catch (Exception ex)
            {
                // Отказ отдельного Subscriber не останавливает Broker.
                result.FailedCount++;
                LogDelivery(@event, subscriber, DeliveryResult.Failed,
                    $"Исключение: {ex.Message}");
            }
        }

        result.Details = $"Доставлено {result.DeliveredCount} из {subscribers.Count}, " +
                         $"ошибок {result.FailedCount}";
        return result;
    }

    private void LogDelivery(Event @event, ISubscriber? subscriber, DeliveryResult result, string details)
    {
        var entry = new DeliveryLogEntry
        {
            Broker = Name,
            Subscriber = subscriber?.Name ?? "(нет подписчиков)",
            EventType = @event.Type,
            Result = result,
            Details = details
        };
        lock (_sync)
        {
            DeliveryLog.Add(entry);
            if (DeliveryLog.Count > 500)
                DeliveryLog.RemoveAt(0);
        }
    }

    /// <summary>Снимок подписок для отладки/анализа.</summary>
    public Dictionary<EventType, List<string>> GetSubscriptionMap()
    {
        lock (_sync)
        {
            return _subscriptions.ToDictionary(
                kv => kv.Key,
                kv => kv.Value.Select(s => s.Name).ToList());
        }
    }
}

/// <summary>
/// Результат обработки одного события Broker: кто получил, кто не получил.
/// </summary>
public class BrokerDeliveryResult
{
    public Event Event { get; init; } = null!;
    public string BrokerName { get; init; } = string.Empty;
    public string Publisher { get; init; } = string.Empty;
    public DateTime Time { get; init; }
    public int SubscribersNotified { get; set; }
    public int DeliveredCount { get; set; }
    public int FailedCount { get; set; }
    public string Details { get; set; } = string.Empty;
}