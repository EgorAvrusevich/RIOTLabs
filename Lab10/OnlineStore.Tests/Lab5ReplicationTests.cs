using OnlineStore.Server.Replication;
using OnlineStore.Server.Services;
using Xunit;
using Xunit.Abstractions;

namespace OnlineStore.Tests;

/// <summary>
/// Unit-тесты ЛР №5: репликация, отказ, failover, восстановление, синхронизация.
/// Полный цикл: NORMAL → FAILURE → FAILOVER → RECOVERY → SYNCHRONIZATION.
/// </summary>
[Collection("Database")]
public class Lab5ReplicationTests
{
    private readonly ServerFixture _fixture;
    private readonly ReplicationService _replication;
    private readonly ITestOutputHelper _output;

    public Lab5ReplicationTests(ServerFixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
        _replication = ServerFixture.Replication;
        _fixture.Reset();
    }

    private OrderService CreateService() => new(_replication);

    private static List<OnlineStore.Shared.Models.OrderItem> Item(int productId, int quantity) =>
        new() { new OnlineStore.Shared.Models.OrderItem { ProductId = productId, Quantity = quantity } };

    private void PrintNodeStates(string title)
    {
        var primary = _replication.Primary.ReadState();
        var replica = _replication.Replica.ReadState();
        _output.WriteLine(title);
        foreach (var p in primary.Products)
        {
            var r = replica.Products.First(x => x.Id == p.Id);
            _output.WriteLine($"  {p.Name}: Primary={p.StockQuantity}, Replica={r.StockQuantity}");
        }
        _output.WriteLine($"  Заказов: Primary={primary.Orders.Count}, Replica={replica.Orders.Count}");
    }

    // 1. Корректное создание начального состояния Primary и Replica.

    [Fact]
    public void Test1_InitialSeeded_PrimaryEqualsReplica()
    {
        PrintNodeStates("Начальное состояние:");
        Assert.Equal(
            _replication.Primary.StateFingerprint(),
            _replication.Replica.StateFingerprint());
        Assert.Equal(DBStateHelper.StockOf(1), DBStateHelper.ReplicaStockOf(1));
        Assert.Equal(3, _replication.Primary.ReadState().Products.Count);
        Assert.Equal(3, _replication.Replica.ReadState().Products.Count);
    }

    // 2. Совпадение данных после успешной репликации.

    [Fact]
    public void Test2_Replication_AfterUpdate_CopiesMatch()
    {
        var service = CreateService();

        var (success, _, _) = service.ReserveProduct(1, 3, delayMs: 0, clientTag: "Client 1");
        Assert.True(success);

        PrintNodeStates("После ReserveProduct(1, 3):");
        Assert.Equal(DBStateHelper.StockOf(1), DBStateHelper.ReplicaStockOf(1));
        Assert.Equal(7, DBStateHelper.StockOf(1));
        Assert.Equal(_replication.Primary.StateFingerprint(), _replication.Replica.StateFingerprint());
    }

    // 3. Корректная обработка изменения данных (несколько последовательных).

    [Fact]
    public void Test3_SequentialUpdates_CopiesStayConsistent()
    {
        var service = CreateService();

        int[] steps = { 2, 1, 4 };
        var expected = DBStateHelper.StockOf(2);

        foreach (var step in steps)
        {
            var (success, _, _) = service.ReserveProduct(2, step, delayMs: 0, clientTag: "Client 1");
            Assert.True(success);
            expected -= step;
            Assert.Equal(expected, DBStateHelper.StockOf(2));
            Assert.Equal(expected, DBStateHelper.ReplicaStockOf(2));
        }

        PrintNodeStates("После трех последовательных изменений:");
        Assert.Equal(_replication.Primary.StateFingerprint(), _replication.Replica.StateFingerprint());
    }

    // 4. Определение недоступного Primary.

    [Fact]
    public void Test4_PrimaryFailure_Detected()
    {
        Assert.True(_replication.Primary.IsAvailable);
        _replication.Primary.TakeOffline();

        Assert.Equal(DataNodeStatus.Unavailable, _replication.Primary.Status);
        Assert.Equal(DataNodeStatus.Available, _replication.Replica.Status);
        Assert.False(_replication.Primary.CheckHealth());
        Assert.True(_replication.Replica.CheckHealth());

        _output.WriteLine("Primary → UNAVAILABLE, Replica → AVAILABLE (отказ обнаружен)");
    }

    // 5. Выбор доступной Replica.

    [Fact]
    public void Test5_Failover_SelectsAvailableReplica()
    {
        _replication.Primary.TakeOffline();

        var node = _replication.GetAvailableNode("Client 1", "Read");
        Assert.NotNull(node);
        Assert.Equal(DataNodeRole.Replica, node!.Role);

        _output.WriteLine($"Failover: запрос направлен в {node.Name}");
    }

    // 6. Успешное выполнение запроса после Failover.

    [Fact]
    public void Test6_AfterFailover_RequestsSucceedViaReplica()
    {
        var service = CreateService();
        _replication.Primary.TakeOffline();

        // Чтение через Replica.
        var products = service.GetProducts();
        Assert.Equal(3, products.Count);

        // Изменение через Replica.
        var before = DBStateHelper.ReplicaStockOf(1);
        var (success, remaining, _) = service.ReserveProduct(1, 2, delayMs: 0, clientTag: "Client 1");
        Assert.True(success);
        Assert.Equal(before - 2, remaining);
        Assert.Equal(before - 2, DBStateHelper.ReplicaStockOf(1));

        _output.WriteLine("Read и Update успешно выполнены через Replica");
    }

    // 7. Восстановление Primary.

    [Fact]
    public void Test7_PrimaryRecovery_NodeBackOnline()
    {
        _replication.Primary.TakeOffline();
        _replication.Primary.BringOnline();

        Assert.Equal(DataNodeStatus.Available, _replication.Primary.Status);
        Assert.True(_replication.Primary.CheckHealth());
        _output.WriteLine("Primary восстановлен → AVAILABLE");
    }

    // 8. Синхронизация данных после восстановления (устранение расхождений).

    [Fact]
    public void Test8_Synchronization_RemovesDivergence()
    {
        var service = CreateService();
        _replication.Primary.TakeOffline();

        // Во время отказа изменения выполняются только в Replica.
        service.ReserveProduct(1, 3, delayMs: 0, clientTag: "Client 1");
        service.ReserveProduct(2, 5, delayMs: 0, clientTag: "Client 2");

        int replicaStock1 = DBStateHelper.ReplicaStockOf(1);
        Assert.NotEqual(DBStateHelper.StockOf(1), replicaStock1);
        _output.WriteLine($"Расхождение: Primary={DBStateHelper.StockOf(1)}, Replica={replicaStock1}");

        // Восстановление Primary + синхронизация.
        _replication.Primary.BringOnline();
        var synced = _replication.SynchronizeAfterRecovery();
        Assert.True(synced);

        PrintNodeStates("После синхронизации:");
        Assert.Equal(DBStateHelper.ReplicaStockOf(1), DBStateHelper.StockOf(1));
        Assert.Equal(DBStateHelper.ReplicaStockOf(2), DBStateHelper.StockOf(2));
    }

    // 9. Совпадение данных после синхронизации + контрольная операция.

    [Fact]
    public void Test9_FullCycle_FinalStateConsistent()
    {
        var service = CreateService();

        // Штатный режим: изменение и репликация.
        service.ReserveProduct(1, 2, delayMs: 0, clientTag: "Client 1");
        Assert.Equal(DBStateHelper.StockOf(1), DBStateHelper.ReplicaStockOf(1));

        // Отказ и работа через Replica.
        _replication.Primary.TakeOffline();
        service.ReserveProduct(1, 3, delayMs: 0, clientTag: "Client 2");
        Assert.NotEqual(DBStateHelper.StockOf(1), DBStateHelper.ReplicaStockOf(1));

        // Восстановление и синхронизация.
        _replication.Primary.BringOnline();
        Assert.True(_replication.SynchronizeAfterRecovery());

        // Контрольная операция после восстановления: Primary → Update, Replica → Replication.
        service.ReserveProduct(1, 1, delayMs: 0, clientTag: "Client 1");

        PrintNodeStates("Полный цикл, финальное состояние:");
        Assert.Equal(DBStateHelper.StockOf(1), DBStateHelper.ReplicaStockOf(1));
        Assert.Equal(_replication.Primary.StateFingerprint(), _replication.Replica.StateFingerprint());
    }

    // Обработка ошибок.

    [Fact]
    public void Test10_BothNodesDown_ThrowsClearError()
    {
        var service = CreateService();
        _replication.Primary.TakeOffline();
        _replication.Replica.TakeOffline();

        var ex = Assert.Throws<InvalidOperationException>(() => service.GetProducts());
        Assert.Contains("Оба экземпляра данных недоступны", ex.Message);
        _output.WriteLine($"Ошибка клиенту: {ex.Message}");
    }

    [Fact]
    public void Test11_ReplicaDown_NormalOperationContinues()
    {
        var service = CreateService();
        _replication.Replica.TakeOffline();

        // Работа через Primary продолжается, репликация не выполняется.
        var (success, remaining, _) = service.ReserveProduct(1, 2, delayMs: 0, clientTag: "Client 1");
        Assert.True(success);
        Assert.Equal(8, remaining);
        Assert.Equal(8, DBStateHelper.StockOf(1));

        var logCount = _replication.Log.Count(e => e.Event == "FAIL" && e.Details.Contains("Replica"));
        Assert.True(logCount > 0);
        _output.WriteLine("Primary продолжает работать при недоступной Replica");
    }

    [Fact]
    public void Test12_Synchronize_FailsIfNodeUnavailable()
    {
        _replication.Primary.TakeOffline();
        var synced = _replication.SynchronizeAfterRecovery();
        Assert.False(synced);
        _output.WriteLine("Синхронизация корректно отклонена: Primary недоступен");
    }
}
