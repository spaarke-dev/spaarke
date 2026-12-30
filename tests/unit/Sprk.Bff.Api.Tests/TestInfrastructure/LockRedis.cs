using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using FluentAssertions;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Jobs;
using StackExchange.Redis;

namespace Sprk.Bff.Api.Tests.TestInfrastructure;

/// <summary>
/// One Redis, in memory, for the processing lock (#4300): the commands <see cref="RedisProcessingLockStore"/> sends, each atomic on its own and
/// asynchronous, so two callers interleave between commands exactly as two BFF instances do. The production store and
/// <see cref="IdempotencyService"/> run unchanged on top of it; every <see cref="NewInstance"/> is another BFF instance on the same Redis.
/// </summary>
/// <remarks>
/// A test makes the store give no answer in the ways that differ: <see cref="Down"/> (nothing is carried out), <see cref="LoseAnswerOf"/> (the
/// command is carried out, but its answer times out) and <see cref="Refuse"/> (one kind of command fails). Known limit: a transaction's
/// condition is evaluated by StackExchange.Redis against a real server (WATCH, GET, EXEC); here it is read from the condition the store sent.
/// </remarks>
internal sealed class LockRedis
{
    public const string Take = "take", Read = "read", Replace = "replace", Remove = "remove";
    public const string InstanceName = "spaarke:";

    private readonly object _gate = new();
    private readonly Dictionary<string, (string Value, DateTimeOffset ExpiresAt)> _strings = new(StringComparer.Ordinal);
    private readonly TimeProvider _time;
    private readonly IConnectionMultiplexer _multiplexer;

    public LockRedis(TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        var database = new Mock<IDatabase>(MockBehavior.Strict);
        database.Setup(d => d.StringGetAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>()))
            .Returns((RedisKey key, CommandFlags _) => RunAsync(Read, key!, () => (RedisValue)Live(key!)));
        database.Setup(d => d.LockTakeAsync(It.IsAny<RedisKey>(), It.IsAny<RedisValue>(), It.IsAny<TimeSpan>(), It.IsAny<CommandFlags>()))
            .Returns((RedisKey key, RedisValue value, TimeSpan expiry, CommandFlags _) => RunAsync(Take, key!, () => Live(key!) is null && Write(key!, value!, expiry)));
        database.Setup(d => d.LockReleaseAsync(It.IsAny<RedisKey>(), It.IsAny<RedisValue>(), It.IsAny<CommandFlags>()))
            .Returns((RedisKey key, RedisValue value, CommandFlags _) => RunAsync(Remove, key!, () => Live(key!) == value && _strings.Remove(key!)));
        database.Setup(d => d.CreateTransaction(It.IsAny<object>())).Returns(NewTransaction);

        var multiplexer = new Mock<IConnectionMultiplexer>(MockBehavior.Strict);
        multiplexer.SetupGet(m => m.IsConnected).Returns(() => Connected);
        multiplexer.Setup(m => m.GetDatabase(It.IsAny<int>(), It.IsAny<object>())).Returns(database.Object);
        _multiplexer = multiplexer.Object;
    }

    /// <summary>False: the client has no connection.</summary>
    public bool Connected { get; set; } = true;

    /// <summary>True: every command times out without being carried out.</summary>
    public bool Down { get; set; }

    /// <summary>The wire keys whose commands time out without being carried out; null = none.</summary>
    public Func<string, bool>? DownFor { get; set; }

    /// <summary>One kind of command (<see cref="Take"/>, <see cref="Remove"/>, …) that fails without being carried out.</summary>
    public string? Refuse { get; set; }

    /// <summary>The next command of this kind is carried out, but its answer never comes back.</summary>
    public string? LoseAnswerOf { get; set; }

    /// <summary>What a failing command throws.</summary>
    public Func<Exception> Fault { get; set; } = () => new RedisTimeoutException("timed out", CommandStatus.Sent);

    /// <summary>Awaited before every command is carried out: a test holds callers here to interleave them.</summary>
    public Func<string, Task>? BeforeCommand { get; set; }

    /// <summary>Every command sent, in order.</summary>
    public List<string> Commands { get; } = [];

    /// <summary>How many commands of a kind were sent.</summary>
    public int Sent(string command)
    {
        lock (_gate)
        {
            return Commands.Count(c => c == command);
        }
    }

    /// <summary>The value of an event's lock as it is on the wire, or null when none is held.</summary>
    public string? LockOf(string eventId)
    {
        lock (_gate)
        {
            return Live(WireKey(eventId));
        }
    }

    /// <summary>How long an event's lock still lasts; null when none is held.</summary>
    public TimeSpan? TimeLeftOf(string eventId)
    {
        lock (_gate)
        {
            return Live(WireKey(eventId)) is null ? null : _strings[WireKey(eventId)].ExpiresAt - _time.GetUtcNow();
        }
    }

    /// <summary>The key of an event's lock on the wire.</summary>
    public static string WireKey(string eventId) => $"{InstanceName}idempotency:processing-lock:{eventId}";

    /// <summary>The production lock store of one more BFF instance on this Redis.</summary>
    public IProcessingLockStore NewStore() =>
        new RedisProcessingLockStore(_multiplexer, Options.Create(new RedisOptions { Enabled = true, InstanceName = InstanceName }));

    /// <summary>The production idempotency service of one more BFF instance on this Redis. <paramref name="cache"/> holds the processed
    /// markers; instances that must share them pass the same one.</summary>
    public IdempotencyService NewInstance(IDistributedCache? cache = null) => new(
        cache ?? new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())), NewStore(),
        NullLogger<IdempotencyService>.Instance, _time);

    private string? Live(string key) =>
        _strings.TryGetValue(key, out var entry) && entry.ExpiresAt > _time.GetUtcNow() ? entry.Value : null;

    private bool Write(string key, string value, TimeSpan expiry)
    {
        _strings[key] = (value, _time.GetUtcNow() + expiry);
        return true;
    }

    private async Task<T> RunAsync<T>(string command, string key, Func<T> carryOut)
    {
        await Task.Yield();
        if (BeforeCommand is { } before)
        {
            await before(command);
        }

        lock (_gate)
        {
            Commands.Add(command);
            if (Down || Refuse == command || DownFor?.Invoke(key) == true)
            {
                throw Fault();
            }

            var answer = carryOut();
            if (LoseAnswerOf == command)
            {
                LoseAnswerOf = null;
                throw Fault();
            }

            return answer;
        }
    }

    private ITransaction NewTransaction()
    {
        string? key = null, expected = null, value = null;
        var expiry = TimeSpan.Zero;
        var transaction = new Mock<ITransaction>(MockBehavior.Strict);
        transaction.Setup(t => t.AddCondition(It.IsAny<Condition>()))
            .Callback((Condition condition) =>
            {
                // StackExchange.Redis prints a condition on a whole string value as "{key} == {value}"; one on a member of a hash or a set
                // names that member too, and then the write below is not on this key.
                var parts = condition.ToString()!.Split(" == ", 2);
                parts.Should().HaveCount(2, "a replace compares the exact value");
                (key, expected) = (parts[0], parts[1]);
            })
            .Returns((ConditionResult)null!);
        transaction.Setup(t => t.StringSetAsync(
                It.IsAny<RedisKey>(), It.IsAny<RedisValue>(), It.IsAny<TimeSpan?>(), It.IsAny<bool>(), It.IsAny<When>(), It.IsAny<CommandFlags>()))
            .Returns((RedisKey k, RedisValue v, TimeSpan? e, bool _, When _, CommandFlags _) =>
            {
                ((string)k!).Should().Be(key, "the write is on the key the condition names");
                (value, expiry) = (v!, e ?? TimeSpan.MaxValue);
                return Task.FromResult(true);
            });
        transaction.Setup(t => t.ExecuteAsync(It.IsAny<CommandFlags>()))
            .Returns((CommandFlags _) => RunAsync(Replace, key!, () => Live(key!) == expected && Write(key!, value!, expiry)));
        return transaction.Object;
    }
}
