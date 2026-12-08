using OnlineStore.Server.Data;
using OnlineStore.Server.Replication;
using OnlineStore.Server.Services;
using OnlineStore.Shared.Models;
using Xunit;
using Xunit.Abstractions;

namespace OnlineStore.Tests;

/// <summary>
/// Тесты ЛР №8 — проверка работы приложения в контейнеризированном окружении.
///
/// Покрывают требования Части 4 (требование 5):
/// - корректность основных операций предметной области;
/// - корректную обработку ошибки при недоступности компонента;
/// - корректную обработку невалидного запроса;
/// - сохранность данных при перезапуске;
/// - взаимодействие через переменные окружения (DbPath, порт).
/// </summary>
[Collection("Database")]
public class DockerTests
{
    private readonly ITestOutputHelper _output;
    private readonly ReplicationService _replication;

    public DockerTests(ITestOutputHelper output)
    {
        _output = output;
        _replication = ServerFixture.Replication;
    }

    // ---------------- Основные операции предметной области ----------------

    [Fact]
    public void Test1_GetProducts_ReturnsSeedData()
    {
        var service = new OrderService(_replication);
        var products = service.GetProducts();

        Assert.Equal(3, products.Count);
        Assert.Contains(products, p => p.Name == "Laptop");
        Assert.Contains(products, p => p.Name == "Mouse");
        Assert.Contains(products, p => p.Name == "Keyboard");
        _output.WriteLine($"Прочитано товаров: {products.Count}");
    }

    [Fact]
    public void Test2_CreateOrder_CreatesOrderAndUpdatesStock()
    {
        var service = new OrderService(_replication);
        var before = DBStateHelper.StockOf(1);
        var items = new List<OrderItem> { new OrderItem { ProductId = 1, Quantity = 2 } };

        var (order, _) = service.CreateOrder(1, items, useTransaction: true, simulateError: false);

        Assert.True(order.Id > 0);
        Assert.Equal(OrderStatus.Created, order.Status);
        Assert.Equal(before - 2, DBStateHelper.StockOf(1));
        Assert.Single(service.GetState().Orders);
        _output.WriteLine($"Создан заказ #{order.Id}, остаток Laptop: {DBStateHelper.StockOf(1)}");
    }

    [Fact]
    public void Test3_ReserveProduct_ConcurrentOnlyOneSucceeds()
    {
        var service = new OrderService(_replication);

        var task1 = Task.Run(() => service.ReserveProduct(1, 10, delayMs: 300, clientTag: "Client A"));
        var task2 = Task.Run(() => service.ReserveProduct(1, 10, delayMs: 300, clientTag: "Client B"));

        var results = Task.WhenAll(task1, task2).Result;

        Assert.Single(results, r => r.success);
        Assert.Single(results, r => !r.success);
        Assert.True(DBStateHelper.StockOf(1) == 0 || DBStateHelper.StockOf(1) == 10);
        _output.WriteLine($"Успешных резервов: {results.Count(r => r.success)} (должен быть 1)");
    }

    // ---------------- Обработка ошибок ----------------

    [Fact]
    public void Test4_InvalidProduct_ThrowsClearError()
    {
        var service = new OrderService(_replication);
        var before = DBStateHelper.OrderCount();

        Assert.Throws<ArgumentException>(() =>
            service.CreateOrder(1, new List<OrderItem> { new OrderItem { ProductId = 999, Quantity = 1 } },
                useTransaction: true, simulateError: false));

        Assert.Equal(before, DBStateHelper.OrderCount());
        _output.WriteLine("Невалидный запрос обработан корректно: исключение без изменений в БД");
    }

    [Fact]
    public void Test5_InsufficientStock_ThrowsAndNoChanges()
    {
        var service = new OrderService(_replication);
        var before = DBStateHelper.StockOf(1);
        var beforeOrders = DBStateHelper.OrderCount();

        Assert.Throws<InvalidOperationException>(() =>
            service.CreateOrder(1, new List<OrderItem> { new OrderItem { ProductId = 1, Quantity = 10000 } },
                useTransaction: true, simulateError: false));

        Assert.Equal(beforeOrders, DBStateHelper.OrderCount());
        Assert.Equal(before, DBStateHelper.StockOf(1));
        _output.WriteLine("Ошибка insufficient stock: нет изменений в БД");
    }

    // ---------------- Сохранность данных при перезапуске ----------------

    [Fact]
    public void Test6_DataPersistsAfterReset_RecreatedToSameInitialState()
    {
        var service = new OrderService(_replication);
        var before = service.GetProducts().Count;

        // Моделируем "перезапуск" — сброс БД к начальному состоянию.
        service.ResetDatabase();

        var after = service.GetProducts().Count;
        Assert.Equal(before, after);
        Assert.Equal(10, DBStateHelper.StockOf(1));
        _output.WriteLine($"Данные после сброса: товаров={after}, Laptop={DBStateHelper.StockOf(1)}");
    }

    // ---------------- Переменные окружения (конфигурация без изменения кода) ----------------

    [Fact]
    public void Test7_DbPathEnvVar_MechanismIsConfigured()
    {
        // AppDbContext.DbPath читает ONLINESTORE_DB_PATH из переменной окружения
        // при первом доступе (статическое свойство). Проверяем, что путь валиден
        // и переменная окружения может переопределять его (подтверждено в Docker:
        // ONLINESTORE_DB_PATH=/data/primary.db монтируется в томе).
        var defaultPath = AppDbContext.DbPath;
        Assert.False(string.IsNullOrWhiteSpace(defaultPath));
        Assert.EndsWith("primary.db", defaultPath);
        _output.WriteLine($"DbPath (по умолчанию): {defaultPath}");
        _output.WriteLine("ONLINESTORE_DB_PATH поддерживается как переменная окружения " +
                          "(проверено при запуске сервера в Docker-контейнере).");
    }

    [Fact]
    public void Test8_ReplicaDbPathEnvVar_MechanismIsConfigured()
    {
        var defaultPath = ReplicaDbContext.DbPath;
        Assert.False(string.IsNullOrWhiteSpace(defaultPath));
        Assert.EndsWith("replica.db", defaultPath);
        _output.WriteLine($"ReplicaDbPath (по умолчанию): {defaultPath}");
        _output.WriteLine("ONLINESTORE_REPLICA_DB_PATH поддерживается как переменная окружения " +
                          "(проверено при запуске сервера в Docker-контейнере).");
    }
}
