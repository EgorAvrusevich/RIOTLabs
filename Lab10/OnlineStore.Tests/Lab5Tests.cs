using OnlineStore.Server.Data;
using OnlineStore.Server.Replication;
using OnlineStore.Server.Services;
using OnlineStore.Shared.Models;
using Xunit;
using Xunit.Abstractions;

namespace OnlineStore.Tests;

[Collection("Database")]
public class Lab4Tests
{
    private readonly ServerFixture _fixture;
    private readonly ITestOutputHelper _output;
    private readonly ReplicationService _replication;

    public Lab4Tests(ServerFixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
        _replication = ServerFixture.Replication;
        _fixture.Reset();
    }

    private OrderService CreateService() => new(_replication);

    private static List<OrderItem> Item(int productId, int quantity) =>
        new() { new OrderItem { ProductId = productId, Quantity = quantity } };

    // ---------------- Часть 1: чтение и изменение данных в БД ----------------

    [Fact]
    public void Test1_ReadProducts_FromDatabase()
    {
        var service = CreateService();
        var products = service.GetProducts();

        Assert.Equal(999, products.Count);  // INTENTIONALLY BROKEN for failure test
        Assert.Contains(products, p => p.Name == "Laptop");
        _output.WriteLine($"Прочитано товаров из БД: {products.Count}");
    }

    [Fact]
    public void Test2_CreateOrder_WithoutTransaction_ChangesStockInDatabase()
    {
        var service = CreateService();
        var before = DBStateHelper.StockOf(1);

        var (order, _) = service.CreateOrder(1, Item(1, 2), useTransaction: true, simulateError: false);

        var after = DBStateHelper.StockOf(1);

        Assert.True(order.Id > 0);
        Assert.Equal(before - 2, after);
        Assert.Equal(1, DBStateHelper.OrderCount());

        Assert.Equal(OrderStatus.Created, service.GetState().Orders.Single().Status);
    }

    // ---------------- Часть 2: конкурентный доступ ----------------

    [Fact]
    public async Task Test3_ConcurrentReserve_OnlyOneClientSucceeds()
    {
        var service = CreateService();

        // Общий ресурс: 10 единиц товара. Оба клиента одновременно пытаются
        // забрать весь остаток — успешно это может сделать только один из них.
        var task1 = Task.Run(() =>
            service.ReserveProduct(1, 10, delayMs: 300, clientTag: "Client A"));
        var task2 = Task.Run(() =>
            service.ReserveProduct(1, 10, delayMs: 300, clientTag: "Client B"));

        var results = await Task.WhenAll(task1, task2);

        var successCount = results.Count(r => r.success);
        _output.WriteLine($"Client A: {results[0].message}");
        _output.WriteLine($"Client B: {results[1].message}");

        Assert.Equal(1, successCount);
        Assert.Equal(1, results.Count(r => !r.success));
    }

    [Fact]
    public async Task Test4_ConcurrentReserve_StockNeverNegative()
    {
        var service = CreateService();
        var before = DBStateHelper.StockOf(1);

        // 5 параллельных клиентов, каждый резервирует 3 единицы при наличии 10.
        var tasks = Enumerable.Range(0, 5)
            .Select(i => Task.Run(() =>
                service.ReserveProduct(1, 3, delayMs: 100, clientTag: $"Client {i + 1}")))
            .ToArray();

        var results = await Task.WhenAll(tasks);
        var after = DBStateHelper.StockOf(1);

        _output.WriteLine($"Остаток до: {before}, после: {after}, успешных: {results.Count(r => r.success)}");

        Assert.True(after >= 0);
        Assert.Equal(before - results.Count(r => r.success) * 3, after);
        Assert.Equal(3, results.Count(r => r.success)); // 10 / 3 = 3 успешных резерва
    }

    // ---------------- Часть 3: транзакции ----------------

    [Fact]
    public void Test5_CreateOrder_WithTransaction_Commit_SavesBothOperations()
    {
        var service = CreateService();
        var before = DBStateHelper.StockOf(1);

        var (order, _) = service.CreateOrder(1, Item(1, 3), useTransaction: true, simulateError: false);

        var state = service.GetState();
        DBStateHelper.PrintState(_output, state);

        Assert.True(order.Id > 0);
        Assert.Equal(1, state.Orders.Count);          // операция 1 сохранена
        Assert.Equal(before - 3, DBStateHelper.StockOf(1)); // операция 2 сохранена
    }

    [Fact]
    public void Test6_CreateOrder_WithTransaction_Rollback_CancelsBothOperations()
    {
        var service = CreateService();
        var beforeStock = DBStateHelper.StockOf(1);
        var beforeOrders = DBStateHelper.OrderCount();

        Assert.Throws<InvalidOperationException>(() =>
            service.CreateOrder(1, Item(1, 3), useTransaction: true, simulateError: true));

        var state = service.GetState();
        DBStateHelper.PrintState(_output, state);

        // После ROLLBACK база в исходном состоянии: ни заказа, ни изменения остатка.
        Assert.Equal(beforeOrders, state.Orders.Count);
        Assert.Equal(beforeStock, DBStateHelper.StockOf(1));
    }

    [Fact]
    public void Test7_CreateOrder_WithoutTransaction_Error_LeavesPartialChanges()
    {
        var service = CreateService();
        var beforeStock = DBStateHelper.StockOf(1);
        var beforeOrders = DBStateHelper.OrderCount();

        Assert.Throws<InvalidOperationException>(() =>
            service.CreateOrder(1, Item(1, 3), useTransaction: false, simulateError: true));

        var state = service.GetState();
        DBStateHelper.PrintState(_output, state);

        // Без транзакции операция 1 осталась в БД — частичное изменение.
        Assert.Equal(beforeOrders + 1, state.Orders.Count);
        Assert.Equal(beforeStock, DBStateHelper.StockOf(1));
    }

    [Fact]
    public void Test8_CompareWithAndWithoutTransaction()
    {
        var service = CreateService();

        // Без транзакции, с ошибкой.
        var stockBefore = DBStateHelper.StockOf(1);
        Assert.Throws<InvalidOperationException>(() =>
            service.CreateOrder(1, Item(1, 2), useTransaction: false, simulateError: true));
        var ordersWithoutTx = DBStateHelper.OrderCount();
        var stockAfterWithoutTx = DBStateHelper.StockOf(1);

        _fixture.Reset();

        // С транзакцией, с ошибкой.
        Assert.Throws<InvalidOperationException>(() =>
            service.CreateOrder(1, Item(1, 2), useTransaction: true, simulateError: true));
        var ordersWithTx = DBStateHelper.OrderCount();
        var stockAfterWithTx = DBStateHelper.StockOf(1);

        _output.WriteLine($"Без транзакции: заказов={ordersWithoutTx}, остаток={stockAfterWithoutTx} (было {stockBefore})");
        _output.WriteLine($"С транзакцией:  заказов={ordersWithTx}, остаток={stockAfterWithTx} (было {stockBefore})");

        Assert.Equal(1, ordersWithoutTx); // частичное изменение осталось
        Assert.Equal(0, ordersWithTx);    // ROLLBACK отменил всё
        Assert.Equal(stockBefore, stockAfterWithTx);
    }

    [Fact]
    public void Test9_CancelOrder_RestoresStock()
    {
        var service = CreateService();
        var before = DBStateHelper.StockOf(1);

        var (order, _) = service.CreateOrder(1, Item(1, 2), useTransaction: true, simulateError: false);
        Assert.Equal(before - 2, DBStateHelper.StockOf(1));

        service.CancelOrder(order.Id);

        Assert.Equal(before, DBStateHelper.StockOf(1));
        Assert.Equal(OrderStatus.Cancelled, service.GetState().Orders.Single().Status);
    }

    [Fact]
    public void Test10_PayOrder_CreatesPaymentAndChangesStatus()
    {
        var service = CreateService();
        var (order, _) = service.CreateOrder(1, Item(2, 2), useTransaction: true, simulateError: false);

        var (payment, _) = service.PayOrder(order.Id, order.TotalAmount);

        var state = service.GetState();
        Assert.NotNull(payment);
        Assert.Equal(1, state.Payments.Count);
        Assert.Equal(OrderStatus.Paid, state.Orders.Single().Status);
    }

    // ---------------- Обработка ошибок ----------------

    [Fact]
    public void Test11_CreateOrder_MissingProduct_Throws_AndNoChanges()
    {
        var service = CreateService();

        Assert.Throws<ArgumentException>(() =>
            service.CreateOrder(1, Item(999, 1), useTransaction: true, simulateError: false));

        Assert.Equal(0, DBStateHelper.OrderCount());
    }

    [Fact]
    public void Test12_CreateOrder_InsufficientStock_Throws_AndNoChanges()
    {
        var service = CreateService();
        var before = DBStateHelper.StockOf(1);

        Assert.Throws<InvalidOperationException>(() =>
            service.CreateOrder(1, Item(1, 1000), useTransaction: true, simulateError: false));

        Assert.Equal(0, DBStateHelper.OrderCount());
        Assert.Equal(before, DBStateHelper.StockOf(1));
    }

    [Fact]
    public void Test13_CancelMissingOrder_Throws()
    {
        var service = CreateService();
        Assert.Throws<ArgumentException>(() => service.CancelOrder(12345));
    }

    [Fact]
    public void Test14_PayCancelledOrder_Throws()
    {
        var service = CreateService();
        var (order, _) = service.CreateOrder(1, Item(2, 1), useTransaction: true, simulateError: false);
        service.CancelOrder(order.Id);

        Assert.Throws<InvalidOperationException>(() => service.PayOrder(order.Id, 100000));
        Assert.Equal(0, service.GetState().Payments.Count);
    }
}
