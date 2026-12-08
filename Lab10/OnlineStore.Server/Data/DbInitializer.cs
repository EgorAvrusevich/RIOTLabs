using OnlineStore.Shared.Models;

namespace OnlineStore.Server.Data;

/// Заполнение базы данных начальными данными.
/// Выполняется один раз — при первом создании базы.
public static class DbInitializer
{
    public static void Seed(AppDbContext db)
    {
        if (db.Customers.Any())
            return; // база уже заполнена

        db.Customers.AddRange(
            new Customer { Id = 1, Name = "Иван Иванов", Email = "ivan@mail.ru" },
            new Customer { Id = 2, Name = "Петр Петров", Email = "petr@mail.ru" });

        db.Products.AddRange(
            new Product { Id = 1, Name = "Laptop", Price = 50000m, StockQuantity = 10 },
            new Product { Id = 2, Name = "Mouse", Price = 1500m, StockQuantity = 50 },
            new Product { Id = 3, Name = "Keyboard", Price = 3000m, StockQuantity = 30 });

        db.SaveChanges();
    }

    /// Заполнение Replica начальными данными, идентичными Primary.
    /// Идентификаторы заданы явно, поэтому обе базы получают одинаковый набор записей.
    public static void SeedReplica(ReplicaDbContext replica, AppDbContext primary)
    {
        if (replica.Customers.Any())
            return;

        replica.Customers.AddRange(primary.Customers.ToList());
        replica.Products.AddRange(primary.Products.ToList());
        replica.SaveChanges();
    }

    /// Полный сброс: удаляет оба файла БД (Primary и Replica) и создаёт заново
    /// с одинаковым начальным состоянием.
    public static void ResetDatabase()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        if (File.Exists(AppDbContext.DbPath))
            File.Delete(AppDbContext.DbPath);
        if (File.Exists(ReplicaDbContext.DbPath))
            File.Delete(ReplicaDbContext.DbPath);

        AppDbContext.EnsureCreatedAndSeeded();
        ReplicaDbContext.EnsureCreatedAndSeeded();
    }
}
