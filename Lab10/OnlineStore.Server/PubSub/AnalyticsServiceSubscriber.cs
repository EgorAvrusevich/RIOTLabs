using OnlineStore.Shared.Events;

namespace OnlineStore.Server.PubSub;

/// <summary>
/// Subscriber "AnalyticsService" — компонент аналитики (Часть 5 ЛР №6).
/// Не изменяет данные предметной области, а собирает статистику по событиям.
/// Подписывается на все типы событий.
/// </summary>
public class AnalyticsServiceSubscriber : SubscriberBase
{
    private static readonly object _sync = new();
    private static int _totalProcessed = 0;
    private static readonly Dictionary<EventType, int> _byType = new();

    public override string Name => "AnalyticsService";

    public override EventType[] SubscribedTypes => Enum.GetValues<EventType>();

    public override int DelayMs { get; set; } = 0;

    public static (int total, Dictionary<EventType, int> byType) Snapshot()
    {
        lock (_sync)
        {
            return (_totalProcessed, new Dictionary<EventType, int>(_byType));
        }
    }

    public static void Reset()
    {
        lock (_sync)
        {
            _totalProcessed = 0;
            _byType.Clear();
        }
    }

    protected override (bool success, string message) ProcessEvent(Event @event)
    {
        lock (_sync)
        {
            _totalProcessed++;
            _byType[@event.Type] = _byType.GetValueOrDefault(@event.Type) + 1;
        }
        return (true, "STATS_RECORDED");
    }
}