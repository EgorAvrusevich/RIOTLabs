using OnlineStore.Shared.Events;

namespace OnlineStore.Server.PubSub;

/// <summary>
/// Subscriber "Logger". Подписывается на все типы событий и записывает
/// их в журнал (консоль + внутренний список). Демонстрирует,
/// что один Subscriber может получать несколько типов событий.
/// </summary>
public class LoggerSubscriber : SubscriberBase
{
    public static List<string> Journal { get; } = new();
    private static readonly object _journalSync = new();

    public override string Name => "Logger";

    public override EventType[] SubscribedTypes => Enum.GetValues<EventType>();

    public override int DelayMs { get; set; } = 1000; // искусственная задержка 1 сек

    protected override (bool success, string message) ProcessEvent(Event @event)
    {
        var line = $"[{DateTime.Now:HH:mm:ss.fff}] Logger: получено {@event.Type} " +
                   $"(EntityId={@event.EntityId})";
        lock (_journalSync)
        {
            Journal.Add(line);
        }
        Console.WriteLine(line);
        return (true, "SUCCESS");
    }
}