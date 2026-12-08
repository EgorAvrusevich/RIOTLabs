using OnlineStore.Shared.Events;

namespace OnlineStore.Server.PubSub;

/// <summary>
/// Результат публикации одного события Publisher.
/// </summary>
public class PublishResult
{
    public Event Event { get; init; } = null!;
    public bool Success { get; init; }
    public string Message { get; init; } = string.Empty;
    public BrokerDeliveryResult? Delivery { get; init; }
}

/// <summary>
/// Publisher — компонент, который публикует события.
/// Принимает событие от сервера, передает его Broker и фиксирует результат.
/// Publisher не обращается напрямую к Subscriber — только через Broker.
/// </summary>
public class Publisher
{
    private readonly Broker _broker;

    public string Name => "Publisher";
    public Broker Broker => _broker;

    public Publisher(Broker broker)
    {
        _broker = broker;
    }

    /// <summary>
    /// Публикует событие через Broker.
    /// </summary>
    public PublishResult Publish(Event @event, string clientTag)
    {
        if (@event == null)
            return new PublishResult
            {
                Event = new Event(EventType.OrderCreated, 0),
                Success = false,
                Message = "Publisher: некорректное событие (null)"
            };

        try
        {
            var delivery = _broker.Publish(@event, clientTag);
            var success = delivery.FailedCount == 0;
            return new PublishResult
            {
                Event = @event,
                Success = success,
                Message = success
                    ? $"Publisher: событие {@event.Type} опубликовано, доставлено {delivery.DeliveredCount} подписчикам"
                    : $"Publisher: событие {@event.Type} опубликовано, но {delivery.FailedCount} подписчиков не обработали",
                Delivery = delivery
            };
        }
        catch (Exception ex)
        {
            return new PublishResult
            {
                Event = @event,
                Success = false,
                Message = $"Publisher: ошибка публикации: {ex.Message}"
            };
        }
    }
}