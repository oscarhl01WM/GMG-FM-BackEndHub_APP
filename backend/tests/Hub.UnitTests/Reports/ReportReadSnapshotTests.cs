using System.Data;
using System.Diagnostics.CodeAnalysis;
using System.Data.Common;
using Hub.Repositories.Persistence;
using Hub.Repositories.Reports;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class ReportReadSnapshotTests
{
    [Fact]
    public async Task UnsupportedTransactionFailsBeforeReadingAnyReportData()
    {
        var options = new DbContextOptionsBuilder<HubDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new HubDbContext(options);
        var invoked = false;
        var snapshot = new ReportReadSnapshot(db);

        await Assert.ThrowsAnyAsync<Exception>(() => snapshot.CaptureAsync(async ct =>
        {
            invoked = true;
            await Task.Yield();
            return 1;
        }, default));
        Assert.False(invoked);
    }

    [Fact]
    public async Task ProviderThatSilentlyIgnoresTransactionsStillFailsClosed()
    {
        var options = new DbContextOptionsBuilder<HubDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        await using var db = new HubDbContext(options);
        var invoked = false;
        var snapshot = new ReportReadSnapshot(db);
        await Assert.ThrowsAnyAsync<Exception>(() => snapshot.CaptureAsync(ct =>
        {
            invoked = true;
            return Task.FromResult(1);
        }, default));
        Assert.False(invoked);
    }

    [Fact]
    public async Task CancelledCaptureNeverReadsReportData()
    {
        var options = new DbContextOptionsBuilder<HubDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new HubDbContext(options);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var invoked = false;
        var snapshot = new ReportReadSnapshot(db);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => snapshot.CaptureAsync(ct =>
        {
            invoked = true;
            return Task.FromResult(1);
        }, cancellation.Token));
        Assert.False(invoked);
    }
    [Fact]
    public async Task CaptureStartsSerializableTransactionAndCommitsAfterRead()
    {
        var connection = new FakeConnection();
        var options = new DbContextOptionsBuilder<HubDbContext>().UseSqlServer(connection).Options;
        await using var db = new HubDbContext(options);
        var result = await new ReportReadSnapshot(db).CaptureAsync(ct =>
        {
            connection.Steps.Add("read");
            return Task.FromResult(42);
        }, default);
        Assert.Equal(42, result);
        Assert.Equal(IsolationLevel.Serializable, connection.Level);
        Assert.Equal(new[] { "begin", "read", "commit" }, connection.Steps);
    }

    [Fact]
    public async Task RevocationDuringReadDoesNotCommitCapture()
    {
        var connection = new FakeConnection();
        var options = new DbContextOptionsBuilder<HubDbContext>().UseSqlServer(connection).Options;
        await using var db = new HubDbContext(options);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new ReportReadSnapshot(db).CaptureAsync<int>(ct =>
            throw new UnauthorizedAccessException(), default));
        Assert.DoesNotContain("commit", connection.Steps);
    }

    [Fact]
    public async Task NestedCaptureIsRejectedBeforeAnotherRead()
    {
        var connection = new FakeConnection();
        var options = new DbContextOptionsBuilder<HubDbContext>().UseSqlServer(connection).Options;
        await using var db = new HubDbContext(options);
        var snapshot = new ReportReadSnapshot(db);
        await snapshot.CaptureAsync(async ct =>
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => snapshot.CaptureAsync(_ => Task.FromResult(1), ct));
            return 2;
        }, default);
        Assert.Single(connection.Steps, value => value == "begin");
    }

    [Fact]
    public async Task CaptureWaitsForGuardAndRejectsConcurrentNestedCapture()
    {
        var connection = new FakeConnection();
        var options = new DbContextOptionsBuilder<HubDbContext>().UseSqlServer(connection).Options;
        await using var db = new HubDbContext(options);
        var snapshot = new ReportReadSnapshot(db);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = snapshot.CaptureAsync(async ct =>
        {
            connection.Steps.Add("guard");
            entered.SetResult();
            await release.Task.WaitAsync(ct);
            connection.Steps.Add("read");
            return 7;
        }, default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            Assert.DoesNotContain("commit", connection.Steps);
            await Assert.ThrowsAsync<InvalidOperationException>(() => snapshot.CaptureAsync(_ => Task.FromResult(0), default));
        }
        finally { release.TrySetResult(); }
        Assert.Equal(7, await first);
        Assert.Equal(new[] { "begin", "guard", "read", "commit" }, connection.Steps);
    }

    [Fact]
    public async Task CancellationWhileReadingDoesNotCommit()
    {
        var connection = new FakeConnection();
        var options = new DbContextOptionsBuilder<HubDbContext>().UseSqlServer(connection).Options;
        await using var db = new HubDbContext(options);
        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ReportReadSnapshot(db).CaptureAsync<int>(ct =>
        {
            cancellation.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(1);
        }, cancellation.Token));
        Assert.DoesNotContain("commit", connection.Steps);
    }

    private sealed class FakeConnection : DbConnection
    {
        private ConnectionState state = ConnectionState.Closed;
        public List<string> Steps { get; } = [];
        public IsolationLevel Level { get; private set; }
        [AllowNull] public override string ConnectionString { get; set; } = "";
        public override string Database => "synthetic";
        public override string DataSource => "synthetic";
        public override string ServerVersion => "1.0";
        public override ConnectionState State => state;
        public override void ChangeDatabase(string databaseName) { }
        public override void Close() => state = ConnectionState.Closed;
        public override void Open() => state = ConnectionState.Open;
        public override Task OpenAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Open();
            return Task.CompletedTask;
        }
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
        {
            Level = isolationLevel;
            Steps.Add("begin");
            return new FakeTransaction(this, isolationLevel);
        }
        protected override DbCommand CreateDbCommand() => throw new NotSupportedException();
    }

    private sealed class FakeTransaction(FakeConnection connection, IsolationLevel level) : DbTransaction
    {
        public override IsolationLevel IsolationLevel => level;
        protected override DbConnection DbConnection => connection;
        public override void Commit() => connection.Steps.Add("commit");
        public override void Rollback() => connection.Steps.Add("rollback");
    }

}
