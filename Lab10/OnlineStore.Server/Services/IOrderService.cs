using OnlineStore.Shared.Models;

namespace OnlineStore.Server.Services;

/// <summary>Снимок состояния одного экземпляра данных.</summary>
public class DatabaseState
{
    public List<Product> Products { get; init; } = new();
    public List<Order> Orders { get; init; } = new();
    public List<Payment> Payments { get; init; } = new();
}

public interface IOrderService
{
    List<Product> GetProducts();

    Product? GetProduct(int productId);

    DatabaseState GetState();

    (Order order, List<OnlineStore.Shared.Events.DomainEvent> events) CreateOrder(
        int customerId,
        List<OrderItem> items,
        bool useTransaction,
        bool simulateError,
        int delayMs = 0,
        string clientTag = "Server");

    (bool success, int remainingStock, string message) ReserveProduct(
        int productId,
        int quantity,
        int delayMs,
        string clientTag);

    (Order? order, List<OnlineStore.Shared.Events.DomainEvent> events) CancelOrder(int orderId);

    (Payment? payment, List<OnlineStore.Shared.Events.DomainEvent> events) PayOrder(int orderId, decimal amount);

    void ResetDatabase();
}
