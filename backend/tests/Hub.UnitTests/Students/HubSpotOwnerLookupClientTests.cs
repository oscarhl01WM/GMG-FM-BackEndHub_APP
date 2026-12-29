using System.Net;
using Hub.Api.Students;
using Hub.Models.Students;
using Xunit;

namespace Hub.UnitTests.Students;

public sealed class HubSpotOwnerLookupClientTests
{
    [Fact]
    public async Task CacheLookupDistinguishesMissingAndAmbiguousOwners()
    {
        var absent = CreateClient(new FakeHandler(_ => Json("{\"results\":[]}")));
        var ambiguous = CreateClient(new FakeHandler(_ => Json("{\"results\":[{\"id\":\"one\",\"email\":\"coord@example.test\"},{\"id\":\"two\",\"email\":\"coord@example.test\"}]}")));
        Assert.Equal(OwnerLookupOutcome.NotFound, (await absent.FindCacheOwnerByEmailAsync("coord@example.test", default)).Outcome);
        Assert.Equal(OwnerLookupOutcome.Ambiguous, (await ambiguous.FindCacheOwnerByEmailAsync("coord@example.test", default)).Outcome);
    }

    [Fact]
    public async Task CacheLookupDoesNotTreatIncompletePaginationAsUnique()
    {
        var client = CreateClient(new FakeHandler(_ => Json("{\"results\":[{\"id\":\"one\",\"email\":\"coord@example.test\"}],\"paging\":{\"next\":{\"after\":\"more\"}}}")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.FindCacheOwnerByEmailAsync("coord@example.test", default));
    }

    [Fact]
    public async Task CacheLookupChecksAdditionalPagesBeforeDeclaringUnique()
    {
        var page = 0;
        var client = CreateClient(new FakeHandler(_ => page++ == 0
            ? Json("{\"results\":[{\"id\":\"one\",\"email\":\"coord@example.test\"}],\"paging\":{\"next\":{\"after\":\"next\"}}}")
            : Json("{\"results\":[{\"id\":\"two\",\"email\":\"coord@example.test\"}]}")));
        var result = await client.FindCacheOwnerByEmailAsync("coord@example.test", default);
        Assert.Equal(OwnerLookupOutcome.Ambiguous, result.Outcome);
        Assert.Null(result.Owner);
        Assert.Equal(2, page);
    }

    [Fact]
    public async Task CacheOwnerByIdDistinguishesActiveAndMissing()
    {
        var active = CreateClient(new FakeHandler(_ => Json("{\"id\":\"owner-a\",\"email\":\"coord@example.test\",\"archived\":false,\"userId\":42}")));
        var missing = CreateClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var owner = await active.FindCacheOwnerByIdAsync("owner-a", default);
        Assert.True(owner?.Active);
        Assert.Null(await missing.FindCacheOwnerByIdAsync("owner-a", default));
    }

    [Theory]
    [InlineData("{\"id\":\"owner-a\",\"archived\":true}", false)]
    [InlineData("{\"id\":\"owner-a\",\"archived\":false}", null)]
    public async Task CacheOwnerByIdPreservesInactiveAndUnknown(string json, bool? expected)
    {
        var client = CreateClient(new FakeHandler(_ => Json(json)));
        Assert.Equal(expected, (await client.FindCacheOwnerByIdAsync("owner-a", default))!.Active);
    }

    [Fact]
    public async Task CacheOwnerRetriesRateLimitAndDoesNotTreatFailureAsMissing()
    {
        var calls = 0;
        var waits = new List<TimeSpan>();
        var handler = new FakeHandler(_ =>
        {
            calls++;
            if (calls == 1)
            {
                var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
                return limited;
            }
            return Json("{\"results\":[]}");
        });
        var client = new HubSpotOwnerLookupClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.hubapi.com/") },
            (duration, _) => { waits.Add(duration); return Task.CompletedTask; });
        Assert.Equal(OwnerLookupOutcome.NotFound, (await client.FindCacheOwnerByEmailAsync("coord@example.test", default)).Outcome);
        Assert.Equal(2, calls);
        Assert.Equal(TimeSpan.FromSeconds(1), Assert.Single(waits));
        var failed = CreateClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => failed.FindCacheOwnerByEmailAsync("coord@example.test", default));
        Assert.Equal("unavailable", Hub.Business.Students.StudentCrmFailure.Category(error));
    }
    [Fact]
    public async Task FindsOwnerByEmailAndUsesOwnerIdInsteadOfUserId()
    {
        var handler = new FakeHandler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Contains("email=coord%40example.test", request.RequestUri!.Query, StringComparison.OrdinalIgnoreCase);
            return Json("{\"results\":[{\"id\":\"owner-a\",\"userId\":54321,\"email\":\"coord@example.test\",\"firstName\":\"Persona\",\"lastName\":\"Coordinadora\"}]}");
        });
        var client = CreateClient(handler);

        var owner = await client.FindByEmailAsync("coord@example.test", default);

        Assert.NotNull(owner);
        Assert.Equal("owner-a", owner.Id);
        Assert.Equal("Persona Coordinadora", owner.Name);
        Assert.Equal("coord@example.test", owner.Email);
    }

    [Fact]
    public async Task ReturnsNullWhenNoOwnerMatchesTheEmail()
    {
        var client = CreateClient(new FakeHandler(_ => Json("{\"results\":[]}")));

        Assert.Null(await client.FindByEmailAsync("coord@example.test", default));
    }

    [Fact]
    public async Task RejectsAmbiguousOwnerLookup()
    {
        var client = CreateClient(new FakeHandler(_ => Json("{\"results\":[{\"id\":\"owner-a\",\"email\":\"coord@example.test\"},{\"id\":\"owner-b\",\"email\":\"coord@example.test\"}]}")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.FindByEmailAsync("coord@example.test", default));
    }

    [Fact]
    public async Task RejectsOwnerWithDifferentEmail()
    {
        var client = CreateClient(new FakeHandler(_ => Json("{\"results\":[{\"id\":\"owner-a\",\"email\":\"other@example.test\"}]}")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.FindByEmailAsync("coord@example.test", default));
    }

    [Fact]
    public async Task HttpFailureDoesNotExposeResponseBody()
    {
        var client = CreateClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)
        { Content = new StringContent("detalle interno simulado") }));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.FindByEmailAsync("coord@example.test", default));

        Assert.DoesNotContain("detalle interno", error.Message);
    }

    private static HubSpotOwnerLookupClient CreateClient(FakeHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://api.hubapi.com/") });

    private static HttpResponseMessage Json(string content) => new(HttpStatusCode.OK)
    { Content = new StringContent(content, System.Text.Encoding.UTF8, "application/json") };

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
