using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OnlineStore.Server.Data;
using OnlineStore.Server.Services;
using OnlineStore.Shared.Models;

namespace OnlineStore.Server.Replication;

/// <summary>Журнальная запись о событии репликации/отказоустойчивости.</summary>
public class ReplicationLogEntry
{
    public DateTime Time { get; init; } = DateTime.Now;
    public string Event { get; init; } = string.Empty;
    public string Details { get; init; } = string.Empty;
}

/// <summary>
/// Управление двумя экземплярами данных (Primary и Replica):
/// репликация изменений Primary → Replica, failover, recovery, синхронизация.
/// </summary>
public class ReplicationService
{
    private readonly object _sync = new();

    public DataNode Primary { get; }
    public DataNode Replica { get; }

    public List<ReplicationLogEntry> Log { get; } = new();

    public ReplicationService(string primaryDbPath, string replicaDbPath)
    {
        Primary = new DataNode(DataNodeRole.Primary, primaryDbPath);
        Replica = new DataNode(DataNodeRole.Replica, replicaDbPath);
    }

    private void LogEvent(string @event, string details)
    {
        var entry = new ReplicationLogEntry { Event = @event, Details = details };
        lock (_sync)
        {
            Log.Add(entry);
            if (Log.Count > 200)
                Log.RemoveAt(0);
        }
        Console.WriteLine(
            $"[{entry.Time:HH:mm:ss.fff}] REPLICATION → {@event}: {details}");
    }

    // ---------------- Инициализация ----------------

    /// <summary>
    /// Создает оба экземпляра и обеспечивает одинаковое начальное состояние.
    /// Если Replica отсутствует — полная копия данных из Primary.
    /// </summary>
    public void EnsureInitialized()
    {
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Primary DB: {Primary.DbPath}");
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Replica DB: {Replica.DbPath}");

        Primary.CreateContext().Database.EnsureCreated();

        if (!File.Exists(Replica.DbPath))
        {
            LogEvent("INIT", "Replica отсутствует — полная копия из Primary");
            Replica.CreateContext().Database.EnsureCreated();
            FullCopyPrimaryToReplicaLocked("INIT");
        }
        else
        {
            Replica.CreateContext().Database.EnsureCreated();
            LogEvent("INIT", "Replica существует");
        }
    }

    // ---------------- Репликация ----------------

    public bool ReplicateToReplica(string clientTag, string operation)
    {
        lock (_sync)
        {
            LogEvent("START", $"{clientTag} → {operation}");

            if (!Replica.IsAvailable)
            {
                LogEvent("FAIL", "Replica недоступна (изменения остаются в Primary)");
                return false;
            }

            try
            {
                FullCopyPrimaryToReplicaLocked("REPLICATION");
                LogEvent("SUCCESS", "Primary = Replica");
                return true;
            }
            catch (Exception ex)
            {
                LogEvent("FAIL", $"Ошибка репликации: {ex.Message}");
                return false;
            }
        }
    }

    /// <summary>Полная синхронизация Replica из Primary (snapshot).</summary>
    private void FullCopyPrimaryToReplicaLocked(string tag)
    {
        using var replica = Replica.CreateContext();
        using var transaction = replica.Database.BeginTransaction();

        replica.Payments.RemoveRange(replica.Payments);
        replica.Orders.RemoveRange(replica.Orders);
        replica.Customers.RemoveRange(replica.Customers);
        replica.Products.RemoveRange(replica.Products);
        replica.SaveChanges();

        using var primary = Primary.CreateContext();
        replica.Customers.AddRange(primary.Customers.ToList());
        replica.Products.AddRange(primary.Products.ToList());
        replica.Orders.AddRange(primary.Orders.Include(o => o.Items).ToList());
        replica.SaveChanges();

        transaction.Commit();
        LogEvent(tag, "Snapshot Primary → Replica выполнен");
    }

    /// <summary>
    /// Синхронизация после восстановления Primary: актуальная копия (Replica,
    /// если во время отказа изменения шли туда) переносится в Primary.
    /// </summary>
    public bool SynchronizeAfterRecovery()
    {
        lock (_sync)
        {
            LogEvent("SYNC START", "Восстановление согласованности после отказа");

            if (!Primary.IsAvailable || !Replica.IsAvailable)
            {
                LogEvent("SYNC FAIL", "Оба экземпляра должны быть доступны");
                return false;
            }

            var diff = CompareStates();
            if (diff == "Состояния идентичны")
            {
                LogEvent("SYNC", "Расхождений нет — синхронизация не требуется");
                return true;
            }

            LogEvent("SYNC", $"Обнаружено расхождение: {diff}");

            try
            {
                // Актуальное состояние — у того узла, который пережил отказ
                // и принимал изменения (в данной модели это Replica).
                using var primary = Primary.CreateContext();
                using var pTransaction = primary.Database.BeginTransaction();

                primary.Payments.RemoveRange(primary.Payments);
                primary.Orders.RemoveRange(primary.Orders);
                primary.Customers.RemoveRange(primary.Customers);
                primary.Products.RemoveRange(primary.Products);

                using var replica = Replica.CreateContext();
                primary.Customers.AddRange(replica.Customers.ToList());
                primary.Products.AddRange(replica.Products.ToList());
                primary.Orders.AddRange(replica.Orders.Include(o => o.Items).ToList());
                primary.SaveChanges();

                pTransaction.Commit();
                LogEvent("SYNC SUCCESS", "Replica → Primary, Primary = Replica");
                return true;
            }
            catch (Exception ex)
            {
                LogEvent("SYNC FAIL", $"Ошибка синхронизации: {ex.Message}");
                return false;
            }
        }
    }

    // ---------------- Сравнение копий ----------------

    /// <summary>Текстовое описание расхождений между Primary и Replica.</summary>
    public string CompareStates()
    {
        var primaryState = Primary.ReadState();
        var replicaState = Replica.ReadState();

        var diffs = new List<string>();

        var pIds = primaryState.Products.Select(p => p.Id).ToHashSet();
        var rIds = replicaState.Products.Select(p => p.Id).ToHashSet();

        foreach (var p in primaryState.Products.Where(p => !rIds.Contains(p.Id)))
            diffs.Add($"товар {p.Id} '{p.Name}' только в Primary (остаток {p.StockQuantity})");

        foreach (var p in replicaState.Products.Where(p => !pIds.Contains(p.Id)))
            diffs.Add($"товар {p.Id} '{p.Name}' только в Replica (остаток {p.StockQuantity})");

        foreach (var rp in replicaState.Products)
        {
            var pp = primaryState.Products.FirstOrDefault(x => x.Id == rp.Id);
            if (pp != null && pp.StockQuantity != rp.StockQuantity)
                diffs.Add($"товар {rp.Id} '{rp.Name}': Primary={pp.StockQuantity}, Replica={rp.StockQuantity}");
        }

        if (primaryState.Orders.Count != replicaState.Orders.Count)
            diffs.Add($"заказов: Primary={primaryState.Orders.Count}, Replica={replicaState.Orders.Count}");

        if (primaryState.Payments.Count != replicaState.Payments.Count)
            diffs.Add($"платежей: Primary={primaryState.Payments.Count}, Replica={replicaState.Payments.Count}");

        return diffs.Count == 0 ? "Состояния идентичны" : string.Join("; ", diffs);
    }

    // ---------------- Failover ----------------

    /// <summary>
    /// Возвращает узел, доступный для обработки запроса:
    /// сначала Primary, при его отказе — Replica (failover).
    /// </summary>
    public DataNode? GetAvailableNode(string clientTag, string operation)
    {
        var node = Primary;
        LogEvent("CHECK", $"{clientTag} → {operation}: Primary CHECK");
        if (node.CheckHealth())
        {
            LogEvent("CHECK", "Primary AVAILABLE — запрос в Primary");
            return node;
        }

        LogEvent("FAILOVER START", $"Primary UNAVAILABLE ({clientTag} → {operation})");

        node = Replica;
        LogEvent("CHECK", "Replica CHECK");
        if (node.CheckHealth())
        {
            LogEvent("FAILOVER SUCCESS", "Replica AVAILABLE — запрос перенаправлен в Replica");
            return node;
        }

        LogEvent("FAILOVER FAIL", "Оба экземпляра недоступны");
        return null;
    }
}
