using OnlineStore.Server.Replication;

namespace OnlineStore.Server.Replication;

/// <summary>Снимок состояния репликации для ответа клиенту.</summary>
public class ReplicationStatus
{
    public string PrimaryStatus { get; set; } = string.Empty;
    public string ReplicaStatus { get; set; } = string.Empty;
    public string Comparison { get; set; } = string.Empty;
    public string? PrimaryStock { get; set; }
    public string? ReplicaStock { get; set; }
    public List<string> LastLog { get; set; } = new();
}
