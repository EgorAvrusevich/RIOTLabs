using Microsoft.EntityFrameworkCore;
using OnlineStore.Shared.Models;

namespace OnlineStore.Server.Data;

public class AppDbContext : DbContext
{
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<Payment> Payments => Set<Payment>();

    public static string DbPath { get; } = Environment.GetEnvironmentVariable("ONLINESTORE_DB_PATH")
        ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OnlineStore", "primary.db");

    public AppDbContext()
    {
    }

    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
    {
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        if (!optionsBuilder.IsConfigured)
        {
            var directory = Path.GetDirectoryName(DbPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                Directory.CreateDirectory(directory);

            // Pooling=false: каждое соединение действительно открывается и закрывается.
            // Это нужно, чтобы SQLite не держал монопольную блокировку файла между операциями
            // нескольких клиентов — доступ к данным синхронизируется на уровне сервера (lock).
            optionsBuilder.UseSqlite($"Data Source={DbPath};Pooling=false");
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Customer>(entity =>
        {
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Name).IsRequired().HasMaxLength(200);
            entity.Property(c => c.Email).IsRequired().HasMaxLength(200);
        });

        modelBuilder.Entity<Product>(entity =>
        {
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Name).IsRequired().HasMaxLength(200);
            // SQLite не имеет собственного типа для decimal — храним как double.
            entity.Property(p => p.Price).HasConversion<double>();
        });

        modelBuilder.Entity<Order>(entity =>
        {
            entity.HasKey(o => o.Id);
            entity.Property(o => o.Status).HasConversion<string>();
            entity.Property(o => o.CreatedAt).IsRequired();
            // Позиции заказа хранятся в отдельной таблице и удаляются вместе с заказом.
            entity.OwnsMany(o => o.Items, items =>
            {
                items.ToTable("OrderItems");
                // Суррогатный первичный ключ: в заказе может быть две позиции с одним товаром.
                items.Property<int>("Id");
                items.HasKey("Id");
                items.Property(i => i.UnitPrice).HasConversion<double>();
                items.WithOwner().HasForeignKey("OrderId");
            });
            // TotalAmount — вычисляемое свойство, в базе не хранится.
            entity.Ignore(o => o.TotalAmount);
        });

        modelBuilder.Entity<Payment>(entity =>
        {
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Amount).HasConversion<double>();
            entity.HasOne<Order>()
                  .WithMany()
                  .HasForeignKey(p => p.OrderId)
                  .OnDelete(DeleteBehavior.Cascade);
        });
    }

    public static void EnsureCreatedAndSeeded()
    {
        using var db = new AppDbContext();
        db.Database.EnsureCreated();
        DbInitializer.Seed(db);
    }
}
