using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OnlineStore.Server.Data;
using OnlineStore.Server.Services;
using OnlineStore.Shared.Models;

namespace OnlineStore.Server.Replication;

/// <summary>
/// Обертка над экземпляром хранения данных (Primary или Replica).
/// Инкапсулирует DbContext нужного типа и текущее состояние узла.
/// </summary>
public class DataNode
{
    private readonly object _sync = new();
    private DataNodeStatus _status = DataNodeStatus.Available;

    public DataNodeRole Role { get; }
    public string Name { get; }
    public string DbPath { get; }

    public DataNode(DataNodeRole role, string dbPath)
    {
        Role = role;
        Name = role.ToString();
        DbPath = dbPath;
    }

    public DataNodeStatus Status
    {
        get { lock (_sync) return _status; }
    }

    public bool IsAvailable => Status == DataNodeStatus.Available;

    /// <summary>Искусственный отказ: узел перестает принимать запросы.</summary>
    public void TakeOffline()
    {
        lock (_sync)
        {
            if (_status == DataNodeStatus.Unavailable)
                throw new InvalidOperationException($"{Name} уже недоступен");
            _status = DataNodeStatus.Unavailable;
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {Name} → UNAVAILABLE");
        }
    }

    /// <summary>Восстановление узла после отказа.</summary>
    public void BringOnline()
    {
        lock (_sync)
        {
            if (_status == DataNodeStatus.Available)
                throw new InvalidOperationException($"{Name} уже доступен");
            _status = DataNodeStatus.Available;
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {Name} → AVAILABLE");
        }
    }

    /// <summary>Восстановление без исключения, если узел уже доступен (для тестов).</summary>
    public void BringOnlineIgnore()
    {
        if (Status == DataNodeStatus.Unavailable)
            BringOnline();
    }

    /// <summary>Создание контекста, привязанного к файлу этого узла.</summary>
    public AppDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={DbPath};Pooling=false")
            .Options;
        return new AppDbContext(options);
    }

    // ------- Проверка доступности (аналог подключения к экземпляру) -------

    /// <summary>
    /// Пытается открыть соединение и выполнить простой запрос.
    /// Возвращает true, только если узел действительно отвечает.
    /// </summary>
    public bool CheckHealth()
    {
        if (!IsAvailable)
            return false;

        try
        {
            using var db = CreateContext();
            // Простой запрос-проверка: соединение открывается, БД отвечает.
            _ = db.Products.Count();
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine(
                $"[{DateTime.Now:HH:mm:ss.fff}] {Name} → CHECK FAIL ({ex.Message})");
            return false;
        }
    }

    // ------- Снимок содержимого (для сравнения и синхронизации) -------

    public DatabaseState ReadState()
    {
        using var db = CreateContext();
        return new DatabaseState
        {
            Products = db.Products.AsNoTracking().ToList(),
            Orders = db.Orders.AsNoTracking().Include(o => o.Items).ToList(),
            Payments = db.Payments.AsNoTracking().ToList()
        };
    }

    public string StateFingerprint()
    {
        var state = ReadState();
        var json = JsonSerializer.Serialize(new
        {
            products = state.Products.Select(p => new { p.Id, p.Name, p.Price, p.StockQuantity }),
            orders = state.Orders.Select(o => new
            {
                o.Id,
                o.CustomerId,
                o.Status,
                items = o.Items.Select(i => new { i.ProductId, i.Quantity, i.UnitPrice })
            }),
            payments = state.Payments.Select(p => new { p.Id, p.OrderId, p.Amount })
        });
        return json;
    }
}
