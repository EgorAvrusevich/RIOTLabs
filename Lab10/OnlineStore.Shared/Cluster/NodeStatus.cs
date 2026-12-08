namespace OnlineStore.Shared.Cluster;

/// <summary>Доступность узла кластера.</summary>
public enum NodeStatus
{
    Available,
    Failed
}

/// <summary>Роль узла в кластере.</summary>
public enum NodeRole
{
    Leader,
    Follower
}

/// <summary>Информация об узле кластера.</summary>
public class ClusterNode
{
    public int Id { get; set; }
    public string Name => $"Node {Id}";
    public NodeStatus Status { get; set; } = NodeStatus.Available;
    public NodeRole Role { get; set; } = NodeRole.Follower;
    public DateTime LastHeartbeat { get; set; } = DateTime.MinValue;

    public bool IsAvailable => Status == NodeStatus.Available;
}

/// <summary>Результат голосования одного узла.</summary>
public class ClusterVote
{
    public int NodeId { get; set; }
    public string NodeName => $"Node {NodeId}";
    public bool Yes { get; set; }
    public string Reason { get; set; } = string.Empty;
    public DateTime Time { get; set; } = DateTime.Now;
}

/// <summary>Предложение лидера для консенсуса.</summary>
public class ClusterProposal
{
    public int ProposalId { get; set; }
    public string Key { get; set; } = string.Empty;          // например "ConfigurationVersion"
    public string? Value { get; set; }                      // значение, связанное с предметной областью
    public int LeaderId { get; set; }
    public DateTime ProposedAt { get; set; } = DateTime.Now;
}

/// <summary>Результат достижения консенсуса.</summary>
public class ClusterConsensusResult
{
    public int ProposalId { get; set; }
    public int YesVotes { get; set; }
    public int NoVotes { get; set; }
    public int MajorityNeeded { get; set; }
    public bool Achieved { get; set; }
    public string Message { get; set; } = string.Empty;
}

/// <summary>Запись журнала работы узлов.</summary>
public class ClusterLogEntry
{
    public DateTime Time { get; init; } = DateTime.Now;
    public string Message { get; init; } = string.Empty;
}

/// <summary>Запрос клиента к кластеру.</summary>
public class ClusterRequest
{
    public string Operation { get; set; } = string.Empty;   // Elect, Status, Fail, Restore, Propose, Vote, Experiments
    public int? NodeId { get; set; }
    public string? Key { get; set; }
    public string? Value { get; set; }
    public bool? Yes { get; set; }
}

/// <summary>Ответ кластера клиенту.</summary>
public class ClusterResponse
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public List<ClusterLogEntry> Log { get; set; } = new();
    public object? Data { get; set; }
}
