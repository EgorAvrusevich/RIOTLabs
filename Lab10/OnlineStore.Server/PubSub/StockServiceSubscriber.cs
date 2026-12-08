using OnlineStore.Shared.Events;

namespace OnlineStore.Server.PubSub;

/// <summary>
/// Subscriber "StockService" — компонент предметной области.
/// Подписывается на OrderCreated и StockUpdated: при создании заказа
/// проверяет/обновляет остатки, при отмене — возвращает товар.
/// </summary>
public class StockServiceSubscriber : SubscriberBase
{
    public static List<string> Journal { get; } = new();
    private static readonly object _journalSync = new();

    public override string Name => "StockService";

    public override EventType[] SubscribedTypes =>
        new[] { EventType.OrderCreated, EventType.StockUpdated };

    public override int DelayMs { get; set; } = 3000; // искусственная задержка 3 сек

    protected override (bool success, string message) ProcessEvent(Event @event)
    {
        var line = $"[{DateTime.Now:HH:mm:ss.fff}] StockService: обработка {@event.Type} " +
                   $"(EntityId={@event.EntityId})";
        lock (_journalSync)
        {
            Journal.Add(line);
        }
        Console.WriteLine(line);
        return (true, "SUCCESS");
    }
}