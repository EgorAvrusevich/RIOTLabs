using OnlineStore.Server.Data;
using OnlineStore.Server.Replication;
using OnlineStore.Server.Services;
using Xunit;

namespace OnlineStore.Tests;

public class ServerFixture : IDisposable
{
    /// <summary>
    /// Общий ReplicationService для всех тестов: первичная и репличная базы
    /// указывают на те же файлы, что использует сервер.
    /// </summary>
    public static ReplicationService Replication { get; } =
        new(AppDbContext.DbPath, ReplicaDbContext.DbPath);

    public ServerFixture()
    {
        Reset();
    }

    public void Reset()
    {
        // При отказе в предыдущем тесте восстановить узлы.
        Replication.Primary.BringOnlineIgnore();
        Replication.Replica.BringOnlineIgnore();
        DbInitializer.ResetDatabase();
    }

    public void Dispose()
    {
    }
}

[CollectionDefinition("Database")]
public class DatabaseCollection : ICollectionFixture<ServerFixture>
{
}

public static class DBStateHelper
{
    public static int StockOf(int productId)
    {
        using var db = new AppDbContext();
        return db.Products.First(p => p.Id == productId).StockQuantity;
    }

    public static int ReplicaStockOf(int productId)
    {
        using var db = new ReplicaDbContext();
        return db.Products.First(p => p.Id == productId).StockQuantity;
    }

    public static int OrderCount()
    {
        using var db = new AppDbContext();
        return db.Orders.Count();
    }

    public static void PrintState(Xunit.Abstractions.ITestOutputHelper output, DatabaseState state)
    {
        output.WriteLine("Состояние БД:");
        foreach (var p in state.Products)
            output.WriteLine($"  Товар {p.Id} '{p.Name}': остаток {p.StockQuantity}");
        output.WriteLine($"  Заказов: {state.Orders.Count}");
        foreach (var o in state.Orders)
            output.WriteLine($"    Заказ #{o.Id}: статус {o.Status}, позиций {o.Items.Count}");
    }
}
