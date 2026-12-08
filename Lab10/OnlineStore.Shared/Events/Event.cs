using System.Text.Json;

namespace OnlineStore.Shared.Events;

/// <summary>
/// Типы событий, используемые в Pub/Sub-модели ЛР №6.
/// Вариант 1 — интернет-магазин: заказы, отмены, оплаты, изменение остатков.
/// </summary>
public enum EventType
{
    OrderCreated,
    OrderCancelled,
    PaymentCompleted,
    StockUpdated
}

/// <summary>
/// Событие — сообщение, описывающее факт произошедшего действия.
/// Содержит тип, идентификатор объекта предметной области, время создания
/// и дополнительные данные, необходимые Subscriber.
/// </summary>
public class Event
{
    public EventType Type { get; }
    public int EntityId { get; }
    public DateTime Timestamp { get; }
    public Dictionary<string, object> Payload { get; }

    public Event(EventType type, int entityId, Dictionary<string, object>? payload = null)
    {
        Type = type;
        EntityId = entityId;
        Timestamp = DateTime.Now;
        Payload = payload ?? new Dictionary<string, object>();
    }

    public override string ToString()
    {
        var payloadJson = Payload.Count == 0
            ? "{}"
            : JsonSerializer.Serialize(Payload);
        return $"{Type} (EntityId={EntityId}, Timestamp={Timestamp:HH:mm:ss.fff}, Payload={payloadJson})";
    }
}