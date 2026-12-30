using System.Net;
using System.Text.Json;
using Hub.Api.ActivityResults;
using Hub.Business.ActivityTypes;
using Hub.Models.ActivityTypes;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class HubSpotResultWriterTests
{
    private static JsonElement Value<T>(T value) => JsonSerializer.SerializeToElement(value);
    private static HttpResponseMessage Json(string value) => new(HttpStatusCode.OK) { Content = new StringContent(value) };
    private static HubSpotResultWriter Create(FakeHandler handler, IActivityTypePropertyReader? reader = null) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://example.test/") }, "soy", reader ?? new FakeProperties());
    private static HttpResponseMessage Deal(string id, string extra = "") =>
        Json("{\"id\":" + JsonSerializer.Serialize(id) + ",\"archived\":false,\"properties\":{\"estado\":\"Activo\",\"pipeline\":\"soy\"" + extra + "}}");

    [Fact]
    public async Task AppendsOnlyMissingOptionsAndReplacesScalarValues()
    {
        var handler = new FakeHandler(
            _ => Deal("123", ",\"actividades\":\"anterior;existente\""),
            _ => Json("{\"id\":\"123\",\"archived\":false,\"properties\":{\"actividades\":\"anterior;existente;nueva\",\"cantidad\":\"0\",\"nombre\":\"Actual\"}}"));
        var result = await Create(handler).WriteAsync("123", [
            new("actividades", "multiSelect", Value(new[] { "existente", "nueva" })),
            new("cantidad", "number", Value(0)), new("nombre", "text", Value("Actual"))], default);
        Assert.Equal(HubSpotWriteStatus.Confirmed, result.Status);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(HttpMethod.Patch, handler.Requests[1].Method);
        Assert.Equal("/crm/v3/objects/deals/123", handler.Requests[0].Path);
        Assert.Equal("/crm/v3/objects/deals/123", handler.Requests[1].Path);
        using var body = JsonDocument.Parse(handler.Requests[1].Body!);
        var properties = body.RootElement.GetProperty("properties");
        Assert.Equal(";nueva", properties.GetProperty("actividades").GetString());
        Assert.Equal("0", properties.GetProperty("cantidad").GetString());
        Assert.Equal("Actual", properties.GetProperty("nombre").GetString());
    }

    [Fact]
    public async Task ExistingOptionsDoNotCauseAnUnnecessaryWrite()
    {
        var handler = new FakeHandler(_ => Deal("123", ",\"actividades\":\"a;b\""));
        var result = await Create(handler).WriteAsync("123", [new("actividades", "multiSelect", Value(new[] { "b" }))], default);
        Assert.Equal(HubSpotWriteStatus.AlreadyPresent, result.Status);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task PermissionRejectionIsSafeAndDoesNotExposeResponse(HttpStatusCode status)
    {
        var handler = new FakeHandler(_ => Deal("123"),
            _ => new HttpResponseMessage(status) { Content = new StringContent("secreto simulado") });
        var result = await Create(handler).WriteAsync("123", [new("campo", "text", Value("privado"))], default);
        Assert.Equal(HubSpotWriteStatus.PermissionDenied, result.Status);
        Assert.DoesNotContain("secreto", result.ToString());
        Assert.DoesNotContain("privado", result.ToString());
    }

    [Fact]
    public async Task LostResponseAfterDispatchIsUnknownAndNeverRetried()
    {
        var handler = new FakeHandler(_ => Deal("123"), _ => throw new HttpRequestException("privado"));
        var result = await Create(handler).WriteAsync("123", [new("campo", "text", Value("valor"))], default);
        Assert.Equal(HubSpotWriteStatus.Unknown, result.Status);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task DifferentDestinationBeforeDispatchStopsTheWrite()
    {
        var handler = new FakeHandler(_ => Deal("otro"));
        var result = await Create(handler).WriteAsync("123", [new("campo", "text", Value("valor"))], default);
        Assert.Equal(HubSpotWriteStatus.NotApplied, result.Status);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task DifferentDestinationAfterDispatchIsUnknown()
    {
        var handler = new FakeHandler(_ => Deal("123"), _ => Json("{\"id\":\"otro\"}"));
        var result = await Create(handler).WriteAsync("123", [new("campo", "text", Value("valor"))], default);
        Assert.Equal(HubSpotWriteStatus.Unknown, result.Status);
    }

    [Theory]
    [InlineData("{\"id\":\"123\"}")]
    [InlineData("{\"id\":\"123\",\"archived\":false,\"properties\":{}}")]
    [InlineData("{\"id\":\"123\",\"archived\":false,\"properties\":{\"campo\":\"distinto\"}}")]
    public async Task SuccessResponseWithoutMatchingWrittenValueIsUnknown(string response)
    {
        var handler = new FakeHandler(_ => Deal("123"), _ => Json(response));
        var result = await Create(handler).WriteAsync("123", [new("campo", "text", Value("valor"))], default);
        Assert.Equal(HubSpotWriteStatus.Unknown, result.Status);
    }

    [Fact]
    public async Task MultiSelectResponseMustRetainEarlierOptions()
    {
        var handler = new FakeHandler(_ => Deal("123", ",\"actividades\":\"anterior\""),
            _ => Json("{\"id\":\"123\",\"archived\":false,\"properties\":{\"actividades\":\"nueva\"}}"));
        var result = await Create(handler).WriteAsync("123", [new("actividades", "multiSelect", Value(new[] { "nueva" }))], default);
        Assert.Equal(HubSpotWriteStatus.Unknown, result.Status);
    }

    [Fact]
    public async Task OmitsEmptyOptionalFieldsAndRetainsZero()
    {
        var handler = new FakeHandler(_ => Deal("123"), _ => Json("{\"id\":\"123\",\"archived\":false,\"properties\":{\"cantidad\":\"0\"}}"));
        var result = await Create(handler).WriteAsync("123", [new("vacio", "text", Value("  ")),
            new("sin_valor", "text", Value<string?>(null)), new("cantidad", "number", Value(0))], default);
        Assert.Equal(HubSpotWriteStatus.Confirmed, result.Status);
        using var body = JsonDocument.Parse(handler.Requests[1].Body!);
        var properties = body.RootElement.GetProperty("properties");
        Assert.False(properties.TryGetProperty("vacio", out _));
        Assert.False(properties.TryGetProperty("sin_valor", out _));
        Assert.Equal("0", properties.GetProperty("cantidad").GetString());
    }

    [Fact]
    public async Task MissingRemotePropertyNeverCausesAWrite()
    {
        var handler = new FakeHandler(_ => Deal("123"));
        var result = await Create(handler).WriteAsync("123", [new("opciones", "multiSelect", Value(new[] { "a" }))], default);
        Assert.Equal(HubSpotWriteStatus.PropertyChanged, result.Status);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("{\"id\":\"123\",\"archived\":true,\"properties\":{\"estado\":\"Activo\",\"pipeline\":\"soy\"}}")]
    [InlineData("{\"id\":\"123\",\"archived\":false,\"properties\":{\"estado\":\"Egresado\",\"pipeline\":\"soy\"}}")]
    [InlineData("{\"id\":\"123\",\"archived\":false,\"properties\":{\"estado\":\"Activo\",\"pipeline\":\"otro\"}}")]
    public async Task ArchivedInactiveOrDifferentPipelineNeverReceivesAWrite(string response)
    {
        var handler = new FakeHandler(_ => Json(response));
        var result = await Create(handler).WriteAsync("123", [new("campo", "text", Value("valor"))], default);
        Assert.Equal(HubSpotWriteStatus.NotApplied, result.Status);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task TimeoutAfterDispatchHasUnknownOutcome()
    {
        var handler = new FakeHandler(_ => Deal("123"), _ => throw new TaskCanceledException());
        var result = await Create(handler).WriteAsync("123", [new("campo", "text", Value("valor"))], default);
        Assert.Equal(HubSpotWriteStatus.Unknown, result.Status);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task ServerFailureAfterDispatchRemainsUnknown()
    {
        var handler = new FakeHandler(_ => Deal("123"), _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var result = await Create(handler).WriteAsync("123", [new("campo", "text", Value("valor"))], default);
        Assert.Equal(HubSpotWriteStatus.Unknown, result.Status);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Theory]
    [InlineData(PropertyLookupStatus.NotFound)]
    [InlineData(PropertyLookupStatus.Unsupported)]
    public async Task MissingOrUnsupportedPropertyFailsBeforePatch(PropertyLookupStatus status)
    {
        var handler = new FakeHandler(_ => Deal("123"));
        var reader = new FakeProperties(_ => new(status, null));
        var result = await Create(handler, reader).WriteAsync("123", [new("campo", "text", Value("valor"))], default);
        Assert.Equal(HubSpotWriteStatus.PropertyChanged, result.Status);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task ChangedPropertyTypeFailsBeforePatch()
    {
        var handler = new FakeHandler(_ => Deal("123"));
        var reader = new FakeProperties(name => new(PropertyLookupStatus.Found, new(name, name, "number", null)));
        var result = await Create(handler, reader).WriteAsync("123", [new("campo", "text", Value("valor"))], default);
        Assert.Equal(HubSpotWriteStatus.PropertyChanged, result.Status);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task RemovedSelectionOptionFailsBeforePatch()
    {
        var handler = new FakeHandler(_ => Deal("123", ",\"actividades\":\"anterior\""));
        var reader = new FakeProperties(name => new(PropertyLookupStatus.Found,
            new(name, name, "multiSelect", [new("nueva", "Nueva", true)])));
        var result = await Create(handler, reader).WriteAsync("123", [new("actividades", "multiSelect", Value(new[] { "nueva" }))], default);
        Assert.Equal(HubSpotWriteStatus.PropertyChanged, result.Status);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task ExistingHiddenOptionIsPreservedWithoutAnotherWrite()
    {
        var handler = new FakeHandler(_ => Deal("123", ",\"actividades\":\"anterior\""));
        var reader = new FakeProperties(name => new(PropertyLookupStatus.Found,
            new(name, name, "multiSelect", [new("anterior", "Anterior", true)])));
        var result = await Create(handler, reader).WriteAsync("123", [new("actividades", "multiSelect", Value(new[] { "anterior" }))], default);
        Assert.Equal(HubSpotWriteStatus.AlreadyPresent, result.Status);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task UnavailablePropertyMetadataNeverWrites()
    {
        var handler = new FakeHandler(_ => Deal("123"));
        var reader = new FakeProperties(_ => new(PropertyLookupStatus.Unavailable, null));
        var result = await Create(handler, reader).WriteAsync("123", [new("campo", "text", Value("valor"))], default);
        Assert.Equal(HubSpotWriteStatus.NotApplied, result.Status);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task RejectedValuesAreReportedWithoutMarkingAnUnknownOutcome()
    {
        var handler = new FakeHandler(_ => Deal("123"), _ => new HttpResponseMessage(HttpStatusCode.BadRequest));
        var result = await Create(handler).WriteAsync("123", [new("campo", "text", Value("valor"))], default);
        Assert.Equal(HubSpotWriteStatus.PropertyChanged, result.Status);
    }

    private sealed class FakeProperties(Func<string, PropertyLookupResult>? lookup = null) : IActivityTypePropertyReader
    {
        public Task<PropertyLookupResult> FindAsync(string name, CancellationToken token)
        {
            var type = name == "actividades" ? "multiSelect" : name == "cantidad" ? "number" : "text";
            ActivityOption[] options = [new("a", "a", false), new("b", "b", false), new("nueva", "nueva", false), new("existente", "existente", false)];
            return Task.FromResult(lookup?.Invoke(name) ?? new(PropertyLookupStatus.Found, new(name, name, type, options)));
        }
    }

    private sealed class FakeHandler(params Func<HttpRequestMessage, HttpResponseMessage>[] responses) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string? Body, string? Path)> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var index = Requests.Count;
            Requests.Add((request.Method, request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken), request.RequestUri?.AbsolutePath));
            return responses[index](request);
        }
    }
}
