using OnlineStore.Shared.Events;

namespace OnlineStore.Server.PubSub;

/// <summary>
/// Базовый класс Subscriber. Инкапсулирует:
/// - имя и подписки;
/// - состояние AVAILABLE/UNAVAILABLE (для моделирования отказа);
/// - искусственную задержку обработки (для демонстрации асинхронности).
/// </summary>
public abstract class SubscriberBase : ISubscriber
{
    private readonly object _sync = new();
    private bool _available = true;

    public abstract string Name { get; }
    public abstract EventType[] SubscribedTypes { get; }

    /// <summary>Искусственная задержка перед обработкой события (мс).</summary>
    public virtual int DelayMs { get; set; } = 0;

    public bool IsAvailable
    {
        get { lock (_sync) return _available; }
    }

    /// <summary>Моделирование отказа Subscriber.</summary>
    public void TakeOffline() { lock (_sync) _available = false; }

    /// <summary>Восстановление Subscriber.</summary>
    public void BringOnline() { lock (_sync) _available = true; }

    public (bool success, string message) HandleEvent(Event @event)
    {
        if (!IsAvailable)
            return (false, "UNAVAILABLE");

        if (DelayMs > 0)
            Thread.Sleep(DelayMs);

        return ProcessEvent(@event);
    }

    /// <summary>Конкретная бизнес-логика обработки события.</summary>
    protected abstract (bool success, string message) ProcessEvent(Event @event);
}