using OnlineStore.Shared.Cluster;

namespace OnlineStore.Server.Cluster;

/// <summary>
/// Сервис кластера: 5 узлов, выбор лидера, обнаружение отказа через heartbeat,
/// повторный выбор лидера, голосование и достижение консенсуса.
///
/// Правило wyborа: лидером становится доступный узел с наибольшим ID.
/// Большинство (Majority) для 5 узлов = 3.
/// </summary>
public class ClusterService
{
    private readonly object _sync = new();
    private readonly List<ClusterNode> _nodes = new();
    private readonly List<ClusterLogEntry> _log = new();
    private int _proposalCounter = 0;
    private ClusterProposal? _currentProposal;
    private readonly List<ClusterVote> _votes = new();

    // Таймаут отсутствия ответа на heartbeat, после которого узел считается Failed.
    private readonly TimeSpan _heartbeatTimeout = TimeSpan.FromSeconds(5);

    public IReadOnlyList<ClusterNode> Nodes => _nodes;
    public IReadOnlyList<ClusterLogEntry> Log => _log;
    public ClusterNode? Leader => _nodes.FirstOrDefault(n => n.Role == NodeRole.Leader && n.IsAvailable);
    public ClusterProposal? CurrentProposal => _currentProposal;
    public IReadOnlyList<ClusterVote> Votes => _votes;

    public ClusterService()
    {
        // Часть 1: создаем 5 узлов (Node 1 .. Node 5), все AVAILABLE, все FOLLOWER.
        for (int i = 1; i <= 5; i++)
        {
            _nodes.Add(new ClusterNode { Id = i, Status = NodeStatus.Available, Role = NodeRole.Follower });
        }

        LogEvent("Система инициализирована: создано 5 узлов (Node 1..5), все AVAILABLE / FOLLOWER");
    }

    // ==================== Журнал ====================

    private void LogEvent(string message)
    {
        var entry = new ClusterLogEntry { Time = DateTime.Now, Message = message };
        lock (_sync)
        {
            _log.Add(entry);
            if (_log.Count > 1000)
                _log.RemoveAt(0);
        }
        Console.WriteLine($"[{entry.Time:HH:mm:ss.fff}] {message}");
    }

    public List<string> GetLogLines() =>
        _log.Select(e => $"[{e.Time:HH:mm:ss.fff}] {e.Message}").ToList();

    // ==================== Часть 2: Выбор лидера ====================

    /// <summary>
    /// Запуск процедуры выбора лидера. Лидером становится доступный узел с максимальным ID.
    /// Если доступных узлов нет — выбор не может быть выполнен.
    /// </summary>
    public void ElectLeader()
    {
        lock (_sync)
        {
            LogEvent("Election started");

            var available = _nodes.Where(n => n.IsAvailable).OrderByDescending(n => n.Id).ToList();

            foreach (var node in _nodes.OrderBy(n => n.Id))
            {
                LogEvent($"{node.Name} {node.Status}");
            }

            if (available.Count == 0)
            {
                LogEvent("Нет доступных узлов — лидер не выбран");
                return;
            }

            var winner = available.First();

            // Сброс ролей: все становятся FOLLOWER.
            foreach (var node in _nodes)
                node.Role = NodeRole.Follower;

            winner.Role = NodeRole.Leader;
            LogEvent($"{winner.Name} elected as LEADER");
        }
    }

    /// <summary>Краткая информация о состояниях и ролях всех узлов.</summary>
    public string GetStatusSummary()
    {
        lock (_sync)
        {
            var lines = _nodes.OrderBy(n => n.Id)
                .Select(n => $"{n.Name} - {n.Status} / {n.Role}");
            var leader = Leader?.Name ?? "нет";
            return $"Лидер: {leader}\n" + string.Join("\n", lines);
        }
    }

    // ==================== Часть 3: Heartbeat и обнаружение отказа ====================

    /// <summary>
    /// Отправка heartbeat всем узлам и проверка их доступности.
    /// Узел, не отвечающий в течение таймаута, помечается FAILED.
    /// </summary>
    public void CheckHeartbeats()
    {
        lock (_sync)
        {
            var now = DateTime.Now;

            foreach (var node in _nodes.Where(n => n.IsAvailable))
            {
                LogEvent($"{node.Name} → HEARTBEAT?");

                // Искусственная проверка: если узел помечен как "не отвечающий"
                // (LastHeartbeat = MinValue означает, что никогда не отвечал),
                // считаем отсутствием ответа.
                bool responded = node.LastHeartbeat != DateTime.MinValue &&
                                 (now - node.LastHeartbeat) <= _heartbeatTimeout;

                if (!responded)
                {
                    LogEvent($"{node.Name} → NO RESPONSE");
                    MarkNodeFailed(node.Id, "heartbeat timeout");
                }
                else
                {
                    LogEvent($"{node.Name} → ALIVE");
                }
            }
        }
    }

    /// <summary>Узел отвечает на heartbeat (обновляет время последнего ответа).</summary>
    public void RespondToHeartbeat(int nodeId)
    {
        lock (_sync)
        {
            var node = _nodes.FirstOrDefault(n => n.Id == nodeId);
            if (node != null && node.IsAvailable)
                node.LastHeartbeat = DateTime.Now;
        }
    }

    /// <summary>Помечает узел как FAILED.</summary>
    private void MarkNodeFailed(int nodeId, string reason)
    {
        var node = _nodes.FirstOrDefault(n => n.Id == nodeId);
        if (node == null || !node.IsAvailable)
            return;

        var wasLeader = node.Role == NodeRole.Leader;

        node.Status = NodeStatus.Failed;
        node.Role = NodeRole.Follower;
        node.LastHeartbeat = DateTime.MinValue;

        LogEvent($"{node.Name} → FAILED ({reason})");

        // Если упал лидер — запускаем повторный выбор.
        if (wasLeader && _nodes.Count(n => n.IsAvailable) > 0)
        {
            LogEvent("Лидер недоступен — запуск повторного выбора лидера");
            ElectLeaderAfterFailure();
        }
    }

    private void ElectLeaderAfterFailure()
    {
        var available = _nodes.Where(n => n.IsAvailable).OrderByDescending(n => n.Id).FirstOrDefault();
        if (available == null)
        {
            LogEvent("Нет доступных узлов для выбора нового лидера");
            return;
        }

        foreach (var node in _nodes)
            node.Role = NodeRole.Follower;

        available.Role = NodeRole.Leader;
        LogEvent($"{available.Name} elected as LEADER (после отказа)");
    }

    // ==================== Часть 4: Моделирование отказа / восстановления ====================

    /// <summary>Моделирование отказа указанного узла.</summary>
    public void FailNode(int nodeId)
    {
        lock (_sync)
        {
            var node = _nodes.FirstOrDefault(n => n.Id == nodeId);
            if (node == null)
            {
                LogEvent($"Node {nodeId} не найден");
                return;
            }

            if (!node.IsAvailable)
            {
                LogEvent($"{node.Name} уже FAILED");
                return;
            }

            var wasLeader = node.Id == Leader?.Id;

            node.Status = NodeStatus.Failed;
            node.Role = NodeRole.Follower;
            node.LastHeartbeat = DateTime.MinValue;

            LogEvent($"{node.Name} → FAILED (моделирование отказа)");

            if (wasLeader)
            {
                LogEvent("Лидер вышедший из строя — запуск повторного выбора");
                ElectLeaderAfterFailure();
            }
        }
    }

    /// <summary>Восстановление указанного узла (ставит AVAILABLE, но не делает лидером).</summary>
    public void RestoreNode(int nodeId)
    {
        lock (_sync)
        {
            var node = _nodes.FirstOrDefault(n => n.Id == nodeId);
            if (node == null)
            {
                LogEvent($"Node {nodeId} не найден");
                return;
            }

            if (node.IsAvailable)
            {
                LogEvent($"{node.Name} уже AVAILABLE");
                return;
            }

            node.Status = NodeStatus.Available;
            node.Role = NodeRole.Follower;
            node.LastHeartbeat = DateTime.Now;

            LogEvent($"{node.Name} → AVAILABLE (восстановлен)");
        }
    }

    // ==================== Часть 5: Голосование и консенсус ====================

    /// <summary>
    /// Лидер предлагает значение. Рассылает предложение всем доступным узлам,
    /// каждый доступный узел голосует YES/NO. Подсчитывается большинство.
    /// </summary>
    public ClusterConsensusResult ProposeAndVote(string key, string? value, int leaderId)
    {
        lock (_sync)
        {
            var leader = _nodes.FirstOrDefault(n => n.Id == leaderId);
            if (leader == null || !leader.IsAvailable || leader.Role != NodeRole.Leader)
            {
                return new ClusterConsensusResult
                {
                    Message = $"Node {leaderId} не является доступным лидером",
                    Achieved = false,
                    MajorityNeeded = MajorityNeeded()
                };
            }

            _proposalCounter++;
            _currentProposal = new ClusterProposal
            {
                ProposalId = _proposalCounter,
                Key = key,
                Value = value,
                LeaderId = leaderId,
                ProposedAt = DateTime.Now
            };
            _votes.Clear();

            LogEvent($"Leader {leader.Name} → PROPOSE {key}={value}");

            // Голосование всех доступных узлов (включая самого лидера).
            var availableNodes = _nodes.Where(n => n.IsAvailable).OrderBy(n => n.Id).ToList();
            int yesVotes = 0;
            int noVotes = 0;

            foreach (var node in availableNodes)
            {
                bool vote = DecideVote(node, key, value);
                _votes.Add(new ClusterVote
                {
                    NodeId = node.Id,
                    Yes = vote,
                    Reason = vote ? "Согласен с предложением лидера" : "Не согласен"
                });

                if (vote)
                {
                    yesVotes++;
                    LogEvent($"{node.Name} → YES");
                }
                else
                {
                    noVotes++;
                    LogEvent($"{node.Name} → NO");
                }
            }

            int majority = MajorityNeeded();
            bool achieved = yesVotes >= majority;

            LogEvent($"YES = {yesVotes}");
            LogEvent($"Majority = {majority}");
            LogEvent(achieved ? "CONSENSUS ACHIEVED" : "CONSENSUS NOT ACHIEVED");

            return new ClusterConsensusResult
            {
                ProposalId = _proposalCounter,
                YesVotes = yesVotes,
                NoVotes = noVotes,
                MajorityNeeded = majority,
                Achieved = achieved,
                Message = achieved
                    ? $"Консенсус достигнут: {yesVotes} >= {majority}"
                    : $"Консенсус не достигнут: {yesVotes} < {majority}"
            };
        }
    }

    /// <summary>Узел отдает голос за предложение (моделируемая логика).</summary>
    private bool DecideVote(ClusterNode node, string key, string? value)
    {
        // В учебной модели доступный узел голосует YES за предложение лидера.
        // Можно расширить: узел голосует NO, если значение недопустимо.
        return true;
    }

    /// <summary>Необходимое большинство для консенсуса (для 5 узлов = 3).</summary>
    public int MajorityNeeded() => _nodes.Count / 2 + 1;

    public int AvailableCount => _nodes.Count(n => n.IsAvailable);

    /// <summary>Попытка голосования без лидера — должен быть отказ.</summary>
    public ClusterConsensusResult VoteWithoutLeader()
    {
        return new ClusterConsensusResult
        {
            Message = "Лидер не выбран — голосование невозможно",
            Achieved = false,
            MajorityNeeded = MajorityNeeded()
        };
    }
}
