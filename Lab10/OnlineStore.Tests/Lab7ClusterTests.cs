using OnlineStore.Server.Cluster;
using OnlineStore.Shared.Cluster;
using Xunit;
using Xunit.Abstractions;

namespace OnlineStore.Tests;

/// <summary>
/// Unit-тесты ЛР №7: выбор лидера, обнаружение отказа, повторный выбор,
/// голосование и достижение консенсуса в распределенной системе из 5 узлов.
/// </summary>
public class Lab7ClusterTests
{
    private readonly ITestOutputHelper _output;
    private readonly ClusterService _cluster;

    public Lab7ClusterTests(ITestOutputHelper output)
    {
        _output = output;
        _cluster = new ClusterService();
    }

    private void PrintLog(string title)
    {
        _output.WriteLine($"=== {title} ===");
        foreach (var line in _cluster.GetLogLines().TakeLast(10))
            _output.WriteLine(line);
    }

    // ---------------- Часть 1: создание узлов ----------------

    [Fact]
    public void Test1_CreateFiveNodes()
    {
        Assert.Equal(5, _cluster.Nodes.Count);
        Assert.Equal(1, _cluster.Nodes[0].Id);
        Assert.Equal(5, _cluster.Nodes[4].Id);
        _output.WriteLine("Создано 5 узлов: Node 1 .. Node 5");
    }

    [Fact]
    public void Test2_UniqueIds()
    {
        var ids = _cluster.Nodes.Select(n => n.Id).ToList();
        Assert.Equal(5, ids.Distinct().Count());
        _output.WriteLine($"ID узлов: {string.Join(", ", ids)} — все уникальны");
    }

    [Fact]
    public void Test3_InitialStatusAllAvailable()
    {
        foreach (var node in _cluster.Nodes)
            Assert.Equal(NodeStatus.Available, node.Status);
        _output.WriteLine("Все узлы в начале AVAILABLE");
    }

    [Fact]
    public void Test4_InitialRolesAllFollowers()
    {
        foreach (var node in _cluster.Nodes)
            Assert.Equal(NodeRole.Follower, node.Role);
        _output.WriteLine("Все узлы в начале FOLLOWER");
    }

    // ---------------- Часть 2: выбор лидера ----------------

    [Fact]
    public void Test5_ElectLeader_HighestAvailableIdWins()
    {
        _cluster.ElectLeader();

        var leader = _cluster.Leader;
        Assert.NotNull(leader);
        Assert.Equal(5, leader!.Id);
        Assert.Equal(NodeRole.Leader, leader.Role);
        Assert.Equal(NodeStatus.Available, leader.Status);
        _output.WriteLine($"Лидер: {leader.Name} (доступный узел с наибольшим ID)");
    }

    [Fact]
    public void Test6_ElectLeader_OnlyOneLeader()
    {
        _cluster.ElectLeader();
        var leaders = _cluster.Nodes.Count(n => n.Role == NodeRole.Leader && n.IsAvailable);
        Assert.Equal(1, leaders);
        _output.WriteLine("Одновременно существует ровно один Leader");
    }

    [Fact]
    public void Test7_ElectLeader_LogsResult()
    {
        _cluster.ElectLeader();
        var log = _cluster.GetLogLines();
        Assert.Contains(log, l => l.Contains("elected as LEADER"));
        _output.WriteLine("Результат выборов записан в журнал");
    }

    [Fact]
    public void Test8_CannotElectFailedNode_AsLeader()
    {
        // Делаем Node 5 недоступным, затем выбираем лидера.
        _cluster.FailNode(5);
        _cluster.ElectLeader();

        var leader = _cluster.Leader;
        Assert.NotNull(leader);
        Assert.NotEqual(5, leader!.Id);
        Assert.False(_cluster.Nodes.First(n => n.Id == 5).IsAvailable);
        _output.WriteLine($"Недоступный Node 5 не может быть лидером. Лидер: {leader.Name}");
    }

    [Fact]
    public void Test9_NoAvailableNodes_NoLeader()
    {
        // Все узлы FAILED.
        for (int i = 1; i <= 5; i++)
            _cluster.FailNode(i);

        _cluster.ElectLeader();
        Assert.Null(_cluster.Leader);
        _output.WriteLine("При отсутствии доступных узлов лидер не выбирается");
    }

    // ---------------- Часть 3: обнаружение отказа лидера ----------------

    [Fact]
    public void Test10_DetectLeaderFailure()
    {
        _cluster.ElectLeader();
        var leaderId = _cluster.Leader!.Id;

        // Моделируем отказ лидера.
        _cluster.FailNode(leaderId);

        var failedNode = _cluster.Nodes.First(n => n.Id == leaderId);
        Assert.Equal(NodeStatus.Failed, failedNode.Status);
        _output.WriteLine($"Обнаружен отказ лидера Node {leaderId} → FAILED");
    }

    [Fact]
    public void Test11_LeaderFailureDoesNotCrashSystem()
    {
        _cluster.ElectLeader();
        var leaderId = _cluster.Leader!.Id;

        _cluster.FailNode(leaderId);

        // Система продолжает работать: есть статус кластера, доступные узлы.
        Assert.True(_cluster.AvailableCount > 0);
        _output.WriteLine($"Система не упала после отказа лидера. Доступно узлов: {_cluster.AvailableCount}");
    }

    // ---------------- Часть 4: повторный выбор лидера ----------------

    [Fact]
    public void Test12_ReElectionAfterLeaderFailure()
    {
        _cluster.ElectLeader();
        var oldLeaderId = _cluster.Leader!.Id;

        _cluster.FailNode(oldLeaderId);

        // Повторный выбор: новым лидером становится доступный узел с наибольшим ID.
        _cluster.ElectLeader();

        var newLeader = _cluster.Leader;
        Assert.NotNull(newLeader);
        Assert.NotEqual(oldLeaderId, newLeader!.Id);
        Assert.True(newLeader.IsAvailable);
        Assert.Equal(NodeRole.Leader, newLeader.Role);
        _output.WriteLine($"После отказа Node {oldLeaderId} nouveau лидер: {newLeader.Name}");
    }

    [Fact]
    public void Test13_ReElection_OnlyOneLeaderAfterFailure()
    {
        _cluster.ElectLeader();
        var oldLeaderId = _cluster.Leader!.Id;
        _cluster.FailNode(oldLeaderId);
        _cluster.ElectLeader();

        var leaders = _cluster.Nodes.Count(n => n.Role == NodeRole.Leader && n.IsAvailable);
        Assert.Equal(1, leaders);
        Assert.Equal(0, _cluster.Nodes.Count(n => n.Id == oldLeaderId && n.Role == NodeRole.Leader));
        _output.WriteLine("После повторного выбора одновременно ровно один Leader, старый больше не лидер");
    }

    // ---------------- Голосование и консенсус ----------------

    [Fact]
    public void Test14_MajorityNeeded_ForFiveNodesIsThree()
    {
        Assert.Equal(3, _cluster.MajorityNeeded());
        _output.WriteLine("Для 5 узлов необходимое большинство = 3");
    }

    [Fact]
    public void Test15_PositiveVoting_ConsensusAchieved()
    {
        _cluster.ElectLeader();
        var leaderId = _cluster.Leader!.Id;

        var result = _cluster.ProposeAndVote("ConfigurationVersion", "10", leaderId);

        Assert.True(result.Achieved);
        Assert.Equal(5, result.YesVotes);
        Assert.Equal(0, result.NoVotes);
        Assert.Equal(3, result.MajorityNeeded);
        Assert.Contains("Консенсус достигнут", result.Message);
        _output.WriteLine($"Голосование: YES={result.YesVotes}, Majority={result.MajorityNeeded} → {result.Message}");
    }

    [Fact]
    public void Test16_NegativeVoting_ConsensusNotAchieved()
    {
        // В учебной модели доступные узлы всегда голосуют YES, поэтому
        // "недостаточно голосов" симулируем через недоступность узлов:
        // отказываем узлы так, чтобы осталось fewer than majority (3).
        _cluster.ElectLeader();

        // Отказываем Node 3, 4, 5 — остается 2 доступных, majority = 3.
        _cluster.FailNode(3);
        _cluster.FailNode(4);
        _cluster.FailNode(5);  // это приводит к ре-выбору лидера (Node 2)

        var newLeaderId = _cluster.Leader!.Id;
        var result = _cluster.ProposeAndVote("ConfigurationVersion", "10", newLeaderId);

        Assert.False(result.Achieved);
        Assert.True(result.YesVotes < result.MajorityNeeded);
        Assert.Contains("не достигнут", result.Message);
        _output.WriteLine($"Недостаточно голосов: YES={result.YesVotes} < Majority={result.MajorityNeeded} → {result.Message}");
    }

    [Fact]
    public void Test17_ConsensusWithoutMajority_NotAchieved()
    {
        _cluster.ElectLeader();

        // Отказываем 3 узла — остается 2 доступных, majority = 3.
        _cluster.FailNode(3);
        _cluster.FailNode(4);
        _cluster.FailNode(5);  // ре-выбор лидера → Node 2

        var newLeaderId = _cluster.Leader!.Id;
        var result = _cluster.ProposeAndVote("ConfigurationVersion", "13", newLeaderId);

        Assert.False(result.Achieved);
        Assert.True(result.YesVotes < result.MajorityNeeded);
        _output.WriteLine($"При 2/5 доступных узлов консенсус невозможен (Majority=3): {result.Message}");
    }

    [Fact]
    public void Test18_VoteWithoutLeader_Fails()
    {
        // Убедимся, что нет лидера (все FOLLOWER).
        foreach (var node in _cluster.Nodes)
            node.Role = NodeRole.Follower;

        var result = _cluster.VoteWithoutLeader();

        Assert.False(result.Achieved);
        Assert.Contains("Лидер не выбран", result.Message);
        _output.WriteLine("Голосование без лидера невозможно");
    }

    [Fact]
    public void Test19_NodeFailureHandling()
    {
        _cluster.ElectLeader();
        var leaderId = _cluster.Leader!.Id;

        // Отказ нелидера.
        var nonLeaderId = leaderId == 5 ? 4 : 5;
        _cluster.FailNode(nonLeaderId);

        var node = _cluster.Nodes.First(n => n.Id == nonLeaderId);
        Assert.Equal(NodeStatus.Failed, node.Status);
        // Лидер должен остаться на месте (не является отказом лидера).
        Assert.Equal(leaderId, _cluster.Leader!.Id);
        _output.WriteLine($"Отказ нелидера Node {nonLeaderId} обработан корректно, лидер Node {leaderId} сохранил роль");
    }

    [Fact]
    public void Test20_CorrectWorkAfterLeaderChange()
    {
        // Лидер Node 5 → отказ → новый лидер Node 4 → консенсус через нового лидера.
        _cluster.ElectLeader();
        Assert.Equal(5, _cluster.Leader!.Id);

        _cluster.FailNode(5);
        _cluster.ElectLeader();
        Assert.Equal(4, _cluster.Leader!.Id);

        // Консенсус через нового лидера.
        var result = _cluster.ProposeAndVote("ConfigurationVersion", "11", _cluster.Leader.Id);
        Assert.True(result.Achieved);
        Assert.Contains("Консенсус достигнут", result.Message);
        _output.WriteLine($"После смены лидера на Node {_cluster.Leader?.Id} консенсус достигнут: {result.Message}");
    }

    [Fact]
    public void Test21_ExperimentsSequence()
    {
        // Эксперимент 1: все 5 узлов доступны.
        _cluster.ElectLeader();
        var e1 = _cluster.ProposeAndVote("ConfigurationVersion", "10", _cluster.Leader!.Id);
        Assert.True(e1.Achieved);
        _output.WriteLine("Эксперимент 1 (5/5): CONSENSUS ACHIEVED");

        // Эксперимент 2: отказ одного узла.
        _cluster.FailNode(5);
        _cluster.ElectLeader();
        var e2 = _cluster.ProposeAndVote("ConfigurationVersion", "11", _cluster.Leader!.Id);
        Assert.True(e2.Achieved);
        _output.WriteLine($"Эксперимент 2 (4/5, лидер {_cluster.Leader?.Name}): CONSENSUS ACHIEVED");

        // Эксперимент 3: отказ двух узлов.
        _cluster.FailNode(4);
        _cluster.ElectLeader();
        var e3 = _cluster.ProposeAndVote("ConfigurationVersion", "12", _cluster.Leader!.Id);
        Assert.True(e3.Achieved);
        _output.WriteLine($"Эксперимент 3 (3/5, лидер {_cluster.Leader?.Name}): CONSENSUS ACHIEVED");

        // Эксперимент 4: отказ трех узлов.
        _cluster.FailNode(3);
        var e4 = _cluster.ProposeAndVote("ConfigurationVersion", "13", _cluster.Leader!.Id);
        Assert.False(e4.Achieved);
        _output.WriteLine("Эксперимент 4 (2/5): CONSENSUS NOT ACHIEVED");
    }
}
