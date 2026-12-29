// GitHub #4834: two sends from one account at the same moment counted as one in sprk_sendstoday.
//
// The count was read, raised by one and written back without a version check, so the second write replaced the first and the daily limit
// could be passed. The write is now conditional on the row version of the read. The double below is one row with Dataverse's rules: every
// write raises the version, and a conditional write of an old version is refused.

using System.Data;
using System.Globalization;
using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Communication;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue4834_ParallelSendsAreAllCountedTests
{
    private static readonly Guid Account = Guid.Parse("48340000-0000-4000-8000-000000000001");

    [Theory]
    [InlineData(2)]
    [InlineData(8)]
    public async Task IncrementSendCountAsync_CalledInParallel_CountsEverySend(int sends)
    {
        // Every first read is held until all have read, so all of them start from the same count.
        var row = new AccountRow { Count = 5, HoldFirstReads = sends };
        var sut = Service(row);

        await Task.WhenAll(Enumerable.Range(0, sends).Select(_ => sut.IncrementSendCountAsync(Account)));

        row.Count.Should().Be(5 + sends);
    }

    [Fact]
    public async Task IncrementSendCountAsync_WhenTheResetComesBetweenReadAndWrite_CountsFromZero()
    {
        var row = new AccountRow { Count = 90 };
        row.AfterRead = () => { row.AfterRead = null; row.Write(0); };

        await Service(row).IncrementSendCountAsync(Account);

        row.Count.Should().Be(1);
    }

    [Fact]
    public async Task IncrementSendCountAsync_WhenTheRowKeepsChanging_StopsAndThrows()
    {
        var row = new AccountRow { Count = 3 };
        row.AfterRead = () => row.Write(3);

        var act = () => Service(row).IncrementSendCountAsync(Account);

        await act.Should().ThrowAsync<DBConcurrencyException>();
        row.Count.Should().Be(3);
        row.Reads.Should().Be(10);
    }

    [Fact]
    public async Task IncrementSendCountAsync_WhenTheRowHasNoVersion_WritesNothing()
    {
        var row = new AccountRow { Count = 3, WithoutVersion = true };

        var act = () => Service(row).IncrementSendCountAsync(Account);

        await act.Should().ThrowAsync<InvalidOperationException>();
        row.Count.Should().Be(3);
    }

    private static CommunicationAccountService Service(AccountRow row)
    {
        // Strict: a write without a version check is a call that is not set up.
        var dataverse = new Mock<IDataverseService>(MockBehavior.Strict);
        dataverse.Setup(d => d.RetrieveAsync("sprk_communicationaccount", Account, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid _, string[] columns, CancellationToken _) => row.ReadAsync(columns));
        dataverse.Setup(d => d.UpdateIfRowVersionMatchesAsync(
                "sprk_communicationaccount", Account, It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid _, string version, Dictionary<string, object> fields, CancellationToken _) =>
            {
                row.WriteIfUnchanged(version, (int)fields["sprk_sendstoday"]);
                return Task.CompletedTask;
            });
        return new CommunicationAccountService(
            dataverse.Object, dataverse.Object, Mock.Of<IDistributedCache>(), NullLogger<CommunicationAccountService>.Instance);
    }

    private sealed class AccountRow
    {
        private readonly Lock _gate = new();
        private readonly TaskCompletionSource _allHaveRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private long _version = 700;

        public int Count { get; set; }
        public int HoldFirstReads { get; init; }
        public bool WithoutVersion { get; init; }
        public int Reads { get; private set; }
        public Action? AfterRead { get; set; }

        public async Task<Entity> ReadAsync(string[] columns)
        {
            Entity answer;
            bool hold;
            lock (_gate)
            {
                Reads++;
                hold = Reads <= HoldFirstReads;
                answer = new Entity("sprk_communicationaccount", Account) { ["sprk_sendstoday"] = Count };
                if (!WithoutVersion && columns.Contains("versionnumber"))
                {
                    answer["versionnumber"] = _version;
                }

                if (Reads == HoldFirstReads)
                {
                    _allHaveRead.SetResult();
                }
            }

            AfterRead?.Invoke();
            if (hold)
            {
                await _allHaveRead.Task;
            }

            return answer;
        }

        public void Write(int count)
        {
            lock (_gate)
            {
                Count = count;
                _version++;
            }
        }

        public void WriteIfUnchanged(string version, int count)
        {
            lock (_gate)
            {
                if (version != _version.ToString(CultureInfo.InvariantCulture))
                {
                    throw new DBConcurrencyException("The row changed since it was read.");
                }

                Count = count;
                _version++;
            }
        }
    }
}
