using OnlineStore.Shared.Events;

namespace OnlineStore.Server.PubSub;

/// <summary>
/// Контракт Subscriber: компонент, который подписывается на типы событий,
/// получает их от Broker и возвращает результат обработки.
/// </summary>
public interface ISubscriber
{
    string Name { get; }

    /// <summary>Список типов событий, на которые подписан этот Subscriber.</summary>
    EventType[] SubscribedTypes { get; }

    /// <summary>Обработка события. Возвращает (успех, сообщение).</summary>
    (bool success, string message) HandleEvent(Event @event);
}