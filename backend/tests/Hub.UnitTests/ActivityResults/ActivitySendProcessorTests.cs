using System.Text.Json;
using Hub.Api.ActivityResults;
using Hub.Business.ActivityResults;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class ActivitySendProcessorTests
{
    [Fact]
    public async Task ClaimsBeforeWritingAndRecordsTheConfirmedResult()
    {
        var store = new Store(); var writer = new Writer(store);
        await new ActivitySendProcessor(store, writer).ProcessAsync(store.Work.OperationId, default);
        Assert.True(writer.CalledAfterClaim);
        Assert.Equal(HubSpotWriteStatus.Confirmed, store.Result!.Status);
        Assert.Equal("deal-del-servidor", writer.DealId);
    }

    [Fact]
    public async Task WriterFailureAfterClaimIsUnknownAndDoesNotRetry()
    {
        var store = new Store(); var writer = new Writer(store) { Fail = true };
        await new ActivitySendProcessor(store, writer).ProcessAsync(store.Work.OperationId, default);
        Assert.Equal(HubSpotWriteStatus.Unknown, store.Result!.Status);
        Assert.Equal(1, writer.Calls);
    }

    [Fact]
    public async Task UnclaimedOperationNeverCallsHubSpot()
    {
        var store = new Store { Claim = false }; var writer = new Writer(store);
        await new ActivitySendProcessor(store, writer).ProcessAsync(store.Work.OperationId, default);
        Assert.Equal(0, writer.Calls);
        Assert.Null(store.Result);
    }

    [Fact]
    public async Task PersistenceFailureAfterRemoteResponseDoesNotRepeatTheWrite()
    {
        var store = new Store { FailCompletion = true }; var writer = new Writer(store);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new ActivitySendProcessor(store, writer).ProcessAsync(store.Work.OperationId, default));
        Assert.Equal(1, writer.Calls);
        Assert.Null(store.Result);
    }

    [Fact]
    public void FrozenFieldsMustStillMatchTheCurrentResult()
    {
        var id = Guid.NewGuid();
        var original = new PreparedSendField(id, "cantidad", "number", true, JsonSerializer.SerializeToElement(0));
        var changed = original with { Value = JsonSerializer.SerializeToElement(1) };
        Assert.True(SendFieldMapping.Equivalent([original], [original]));
        Assert.False(SendFieldMapping.Equivalent([original], [changed]));
        Assert.False(SendFieldMapping.Equivalent([original], [original with { InternalName = "otro" }]));
    }

    private sealed class Store : IActivitySendDispatchStore
    {
        public ActivitySendDispatchWork Work { get; } = new(Guid.NewGuid(), "deal-del-servidor",
            [new("cantidad", "number", JsonSerializer.SerializeToElement(0))]);
        public bool Claim { get; init; } = true;
        public bool FailCompletion { get; init; }
        public bool Begun { get; private set; }
        public HubSpotWriteResult? Result { get; private set; }
        public Task<ActivitySendDispatchWork?> BeginAsync(Guid operationId, CancellationToken token)
        { Begun = Claim; return Task.FromResult(Claim ? Work : null); }
        public Task CompleteAsync(Guid operationId, HubSpotWriteResult result, CancellationToken token)
        {
            if (FailCompletion) throw new InvalidOperationException("synthetic persistence failure");
            Result = result; return Task.CompletedTask;
        }
    }
    private sealed class Writer(Store store) : IHubSpotResultWriter
    {
        public bool Fail { get; init; }
        public int Calls { get; private set; }
        public bool CalledAfterClaim { get; private set; }
        public string? DealId { get; private set; }
        public Task<HubSpotWriteResult> WriteAsync(string dealId, IReadOnlyList<HubSpotWriteField> fields, CancellationToken token)
        {
            Calls++; CalledAfterClaim = store.Begun; DealId = dealId;
            if (Fail) throw new HttpRequestException("detalle sensible simulado");
            return Task.FromResult(new HubSpotWriteResult(HubSpotWriteStatus.Confirmed, ["cantidad"]));
        }
    }
}
