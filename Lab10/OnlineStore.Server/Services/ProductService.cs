using Microsoft.EntityFrameworkCore;
using OnlineStore.Server.Replication;

namespace OnlineStore.Server.Services;

public class ProductService : IProductService
{
    private readonly ReplicationService _replication;

    public ProductService(ReplicationService replication)
    {
        _replication = replication;
    }

    public List<Shared.Models.Product> GetProducts()
    {
        var node = _replication.GetAvailableNode("Server", "GetProducts")
            ?? throw new InvalidOperationException("Оба экземпляра данных недоступны");
        using var db = node.CreateContext();
        return db.Products.AsNoTracking().ToList();
    }
}
