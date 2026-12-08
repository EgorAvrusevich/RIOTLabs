using OnlineStore.Shared.Events;

namespace OnlineStore.Server.PubSub;

/// <summary>
/// Subscriber "NotificationService" — формирует уведомления клиенту.
/// Подписывается на OrderCreated, OrderCancelled и PaymentCompleted.
/// </summary>
public class NotificationServiceSubscriber : SubscriberBase
{
    public static List<string> Journal { get; } = new();
    private static readonly object _journalSync = new();

    public override string Name => "NotificationService";

    public override EventType[] SubscribedTypes =>
        new[] { EventType.OrderCreated, EventType.OrderCancelled, EventType.PaymentCompleted };

    public override int DelayMs { get; set; } = 2000; // искусственная задержка 2 сек

    protected override (bool success, string message) ProcessEvent(Event @event)
    {
        var line = $"[{DateTime.Now:HH:mm:ss.fff}] NotificationService: уведомление по " +
                   $"{@event.Type} (EntityId={@event.EntityId})";
        lock (_journalSync)
        {
            Journal.Add(line);
        }
        Console.WriteLine(line);
        return (true, "SUCCESS");
    }
}