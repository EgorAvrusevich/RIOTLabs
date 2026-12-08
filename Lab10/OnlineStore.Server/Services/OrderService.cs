using Microsoft.EntityFrameworkCore;
using OnlineStore.Server.Data;
using OnlineStore.Server.Replication;
using OnlineStore.Shared.Events;
using OnlineStore.Shared.Models;

namespace OnlineStore.Server.Services;

/// <summary>
/// Сервис заказов ЛР №5. Все операции выполняются через доступный экземпляр
/// данных (Primary, при его отказе — Replica с использованием failover).
/// После каждого успешного изменения выполняется репликация в Replica.
/// </summary>
public class OrderService : IOrderService
{
    private static readonly object _syncObject = new();

    private readonly ReplicationService _replication;

    public OrderService(ReplicationService replication)
    {
        _replication = replication;
    }

    private static void Log(string clientTag, string message) =>
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {clientTag} → {message}");

    // ------- Чтение (направляется в доступный экземпляр) -------

    public List<Product> GetProducts()
    {
        var node = _replication.GetAvailableNode("Server", "GetProducts")
            ?? throw new InvalidOperationException("Оба экземпляра данных недоступны");
        using var db = node.CreateContext();
        return db.Products.AsNoTracking().ToList();
    }

    public Product? GetProduct(int productId)
    {
        var node = _replication.GetAvailableNode("Server", "GetProduct")
            ?? throw new InvalidOperationException("Оба экземпляра данных недоступны");
        using var db = node.CreateContext();
        return db.Products.AsNoTracking().FirstOrDefault(p => p.Id == productId);
    }

    public DatabaseState GetState()
    {
        var node = _replication.GetAvailableNode("Server", "GetState")
            ?? throw new InvalidOperationException("Оба экземпляра данных недоступны");
        using var db = node.CreateContext();
        return new DatabaseState
        {
            Products = db.Products.AsNoTracking().ToList(),
            Orders = db.Orders.AsNoTracking().Include(o => o.Items).ToList(),
            Payments = db.Payments.AsNoTracking().ToList()
        };
    }

    // ------- ReserveProduct: изменение + репликация -------

    public (bool success, int remainingStock, string message) ReserveProduct(
        int productId,
        int quantity,
        int delayMs,
        string clientTag)
    {
        Log(clientTag, "START Reserve");

        lock (_syncObject)
        {
            Log(clientTag, "LOCK");

            try
            {
                var node = _replication.GetAvailableNode(clientTag, "ReserveProduct")
                    ?? throw new InvalidOperationException("Оба экземпляра данных недоступны");

                Log(clientTag, $"Using {node.Name}");

                using var db = node.CreateContext();
                var product = db.Products.FirstOrDefault(p => p.Id == productId);
                if (product == null)
                {
                    Log(clientTag, "FAIL — товар не найден");
                    return (false, 0, $"Товар с ID={productId} не найден");
                }

                Log(clientTag, $"CHECK — Available = {product.StockQuantity}");

                if (delayMs > 0)
                    Thread.Sleep(delayMs);

                if (product.StockQuantity < quantity)
                {
                    Log(clientTag, $"FAIL — недостаточно товара (Available = {product.StockQuantity})");
                    return (false, product.StockQuantity,
                        $"FAIL. Товара нет в наличии (доступно: {product.StockQuantity}, требуется: {quantity})");
                }

                product.StockQuantity -= quantity;
                db.SaveChanges();

                Log(clientTag, $"SUCCESS — New Available = {product.StockQuantity} ({node.Name})");

                // Репликация изменения Primary → Replica.
                if (node == _replication.Primary)
                {
                    var replicated = _replication.ReplicateToReplica(clientTag, "ReserveProduct");
                    if (!replicated)
                        Log(clientTag, "Replication → FAIL (Replica недоступна)");
                }
                else
                {
                    // Изменение выполнено в Replica (режим failover):
                    // Primary получает данные при синхронизации после восстановления.
                    Log(clientTag, $"Изменение выполнено в Replica (failover) — Primary получит данные при Recovery");
                }

                return (true, product.StockQuantity,
                    $"SUCCESS. Остаток после резервирования: {product.StockQuantity}");
            }
            finally
            {
                Log(clientTag, "UNLOCK");
            }
        }
    }

    // ------- CreateOrder: изменение + репликация -------

    public (Order order, List<DomainEvent> events) CreateOrder(
        int customerId,
        List<OrderItem> items,
        bool useTransaction,
        bool simulateError,
        int delayMs = 0,
        string clientTag = "Server")
    {
        if (items == null || items.Count == 0)
            throw new ArgumentException("Заказ должен содержать хотя бы один товар");

        Log(clientTag, $"START CreateOrder (transaction={useTransaction}, error={simulateError})");

        lock (_syncObject)
        {
            Log(clientTag, "LOCK");

            var node = _replication.GetAvailableNode(clientTag, "CreateOrder")
                ?? throw new InvalidOperationException("Оба экземпляра данных недоступны");
            Log(clientTag, $"Using {node.Name}");

            using var db = node.CreateContext();

            var exists = db.Customers.Any(c => c.Id == customerId);
            if (!exists)
                throw new ArgumentException($"Клиент с ID={customerId} не найден");

            using var transaction = useTransaction ? db.Database.BeginTransaction() : null;
            Log(clientTag, useTransaction ? "BEGIN TRANSACTION" : "WITHOUT TRANSACTION");

            try
            {
                // ОПЕРАЦИЯ 1: создание заказа
                var order = new Order
                {
                    CustomerId = customerId,
                    Status = OrderStatus.Created,
                    CreatedAt = DateTime.UtcNow
                };

                foreach (var item in items)
                {
                    var product = db.Products.FirstOrDefault(p => p.Id == item.ProductId);
                    if (product == null)
                        throw new ArgumentException($"Товар с ID={item.ProductId} не найден");
                    if (product.StockQuantity < item.Quantity)
                        throw new InvalidOperationException(
                            $"Недостаточно товара '{product.Name}' на складе " +
                            $"(доступно: {product.StockQuantity}, требуется: {item.Quantity})");

                    order.Items.Add(new OrderItem
                    {
                        ProductId = item.ProductId,
                        Quantity = item.Quantity,
                        UnitPrice = product.Price
                    });
                }

                db.Orders.Add(order);
                db.SaveChanges();
                Log(clientTag, $"Operation 1 (CreateOrder #{order.Id}) → SUCCESS");

                if (delayMs > 0)
                    Thread.Sleep(delayMs);

                // ТОЧКА ИСКУССТВЕННОЙ ОШИБКИ
                if (simulateError)
                {
                    Log(clientTag, "Operation 2 (UpdateStock) → ERROR (искусственная ошибка)");
                    throw new InvalidOperationException("Искусственная ошибка между операциями");
                }

                // ОПЕРАЦИЯ 2: уменьшение остатка
                foreach (var item in order.Items)
                {
                    var product = db.Products.First(p => p.Id == item.ProductId);
                    if (product.StockQuantity < item.Quantity)
                        throw new InvalidOperationException(
                            $"Недостаточно товара '{product.Name}' на складе");

                    product.StockQuantity -= item.Quantity;
                }
                db.SaveChanges();
                Log(clientTag, "Operation 2 (UpdateStock) → SUCCESS");

                if (transaction != null)
                {
                    transaction.Commit();
                    Log(clientTag, "COMMIT");
                }

                var events = new List<DomainEvent>
                {
                    new("OrderCreated", new Dictionary<string, object>
                    {
                        ["OrderId"] = order.Id,
                        ["CustomerId"] = customerId,
                        ["TotalAmount"] = order.TotalAmount
                    }),
                    new("StockUpdated", new Dictionary<string, object>
                    {
                        ["Products"] = order.Items
                            .Select(i => new { i.ProductId, i.Quantity })
                            .ToList()
                    })
                };

                // Репликация изменения Primary → Replica (после успешного commit).
                if (node == _replication.Primary)
                {
                    var replicated = _replication.ReplicateToReplica(clientTag, "CreateOrder");
                    if (!replicated)
                        Log(clientTag, "Replication → FAIL (Replica недоступна)");
                }
                else
                {
                    Log(clientTag, "Изменение выполнено в Replica (failover) — Primary получит данные при Recovery");
                }

                return (order, events);
            }
            catch
            {
                if (transaction != null)
                {
                    transaction.Rollback();
                    Log(clientTag, "ROLLBACK");
                }
                else
                {
                    Log(clientTag, "ERROR — изменения операции 1 остались в БД (нет транзакции)");
                }
                throw;
            }
            finally
            {
                Log(clientTag, "UNLOCK");
            }
        }
    }

    // ------- CancelOrder: изменение + репликация -------

    public (Order? order, List<DomainEvent> events) CancelOrder(int orderId)
    {
        lock (_syncObject)
        {
            var node = _replication.GetAvailableNode("Server", "CancelOrder")
                ?? throw new InvalidOperationException("Оба экземпляра данных недоступны");

            using var db = node.CreateContext();
            using var transaction = db.Database.BeginTransaction();

            try
            {
                var order = db.Orders.Include(o => o.Items).FirstOrDefault(o => o.Id == orderId);
                if (order == null)
                    throw new ArgumentException($"Заказ с ID={orderId} не найден");

                if (order.Status == OrderStatus.Cancelled)
                    throw new InvalidOperationException("Заказ уже отменен");

                if (order.Status == OrderStatus.Paid)
                    throw new InvalidOperationException("Нельзя отменить оплаченный заказ");

                order.Status = OrderStatus.Cancelled;
                db.SaveChanges();

                foreach (var item in order.Items)
                {
                    var product = db.Products.FirstOrDefault(p => p.Id == item.ProductId);
                    if (product != null)
                        product.StockQuantity += item.Quantity;
                }
                db.SaveChanges();

                transaction.Commit();

                var events = new List<DomainEvent>
                {
                    new("OrderCancelled", new Dictionary<string, object>
                    {
                        ["OrderId"] = orderId,
                        ["Reason"] = "Отмена пользователем"
                    }),
                    new("StockUpdated", new Dictionary<string, object>
                    {
                        ["Products"] = order.Items
                            .Select(i => new { i.ProductId, i.Quantity })
                            .ToList()
                    })
                };

                if (node == _replication.Primary)
                    _replication.ReplicateToReplica("Server", "CancelOrder");

                return (order, events);
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }
    }

    // ------- PayOrder: изменение + репликация -------

    public (Payment? payment, List<DomainEvent> events) PayOrder(int orderId, decimal amount)
    {
        lock (_syncObject)
        {
            var node = _replication.GetAvailableNode("Server", "PayOrder")
                ?? throw new InvalidOperationException("Оба экземпляра данных недоступны");

            using var db = node.CreateContext();
            using var transaction = db.Database.BeginTransaction();

            try
            {
                var order = db.Orders.Include(o => o.Items).FirstOrDefault(o => o.Id == orderId);
                if (order == null)
                    throw new ArgumentException($"Заказ с ID={orderId} не найден");

                if (order.Status == OrderStatus.Cancelled)
                    throw new InvalidOperationException("Нельзя оплатить отмененный заказ");

                if (order.Status == OrderStatus.Paid)
                    throw new InvalidOperationException("Заказ уже оплачен");

                if (amount < order.TotalAmount)
                    throw new InvalidOperationException(
                        $"Недостаточная сумма оплаты (требуется: {order.TotalAmount}, получено: {amount})");

                var payment = new Payment
                {
                    OrderId = orderId,
                    Amount = amount,
                    PaidAt = DateTime.UtcNow
                };
                db.Payments.Add(payment);
                db.SaveChanges();

                order.Status = OrderStatus.Paid;
                db.SaveChanges();

                transaction.Commit();

                var events = new List<DomainEvent>
                {
                    new("PaymentCompleted", new Dictionary<string, object>
                    {
                        ["PaymentId"] = payment.Id,
                        ["OrderId"] = orderId,
                        ["Amount"] = amount
                    })
                };

                if (node == _replication.Primary)
                    _replication.ReplicateToReplica("Server", "PayOrder");

                return (payment, events);
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }
    }

    /// <summary>Сброс обоих экземпляров к одинаковому начальному состоянию.</summary>
    public void ResetDatabase()
    {
        lock (_syncObject)
        {
            DbInitializer.ResetDatabase();
        }
    }
}
