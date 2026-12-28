using Hub.Business.Activities;
using Hub.Business.ActivityTypes;
using Hub.Models.ActivityTypes;
using Xunit;

namespace Hub.UnitTests.Activities;

public sealed class ActivitySourceTests
{
    [Fact]
    public async Task SelectionPreservesOptionsAndValidEmptyList()
    {
        var reader = new StubReader(new(PropertyLookupStatus.Found,
            new("course", "Cursos", "select", [new("a", "Curso", true)])));
        var source = new ActivitySourceReader(reader);

        var result = await source.ReadAsync("course", "select", CancellationToken.None);

        Assert.Equal(ActivitySourceReadStatus.Available, result.Status);
        var option = Assert.Single(result.Options!);
        Assert.Equal("a", option.Value);
        Assert.Equal("Curso", option.Label);
        Assert.True(option.Hidden);

        reader.Result = new(PropertyLookupStatus.Found, new("course", "Cursos", "select", []));
        result = await source.ReadAsync("course", "select", CancellationToken.None);
        Assert.Equal(ActivitySourceReadStatus.Available, result.Status);
        Assert.Empty(result.Options!);
    }

    [Theory]
    [InlineData("text")]
    [InlineData("textarea")]
    [InlineData("phoneNumber")]
    public async Task NonSelectionPropertyDoesNotInventOptions(string propertyType)
    {
        var reader = new StubReader(new(PropertyLookupStatus.Found,
            new("property", "Propiedad", propertyType, null)));
        var result = await new ActivitySourceReader(reader).ReadAsync("property", propertyType, CancellationToken.None);

        Assert.Equal(ActivitySourceReadStatus.NoOptions, result.Status);
        Assert.Null(result.Options);
    }

    [Fact]
    public async Task MissingSelectionOptionsAreInvalidNotEmpty()
    {
        var reader = new StubReader(new(PropertyLookupStatus.Found,
            new("course", "Cursos", "select", null)));
        var result = await new ActivitySourceReader(reader).ReadAsync("course", "select", CancellationToken.None);

        Assert.Equal(ActivitySourceReadStatus.InvalidResponse, result.Status);
        Assert.Null(result.Options);
    }

    [Fact]
    public async Task RemoteTypeChangeDoesNotBecomeEmptyOptions()
    {
        var reader = new StubReader(new(PropertyLookupStatus.Found,
            new("course", "Cursos", "text", null)));
        var result = await new ActivitySourceReader(reader).ReadAsync("course", "select", CancellationToken.None);

        Assert.Equal(ActivitySourceReadStatus.TypeChanged, result.Status);
        Assert.Null(result.Options);
    }

    [Theory]
    [InlineData(PropertyLookupStatus.NotFound, ActivitySourceReadStatus.NotFound)]
    [InlineData(PropertyLookupStatus.Unsupported, ActivitySourceReadStatus.Unsupported)]
    [InlineData(PropertyLookupStatus.InvalidResponse, ActivitySourceReadStatus.InvalidResponse)]
    [InlineData(PropertyLookupStatus.Unavailable, ActivitySourceReadStatus.Unavailable)]
    [InlineData(PropertyLookupStatus.InvalidInput, ActivitySourceReadStatus.InvalidInput)]
    public async Task SourceErrorsRemainDistinct(PropertyLookupStatus status, ActivitySourceReadStatus expected)
    {
        var reader = new StubReader(new(status, null));
        var result = await new ActivitySourceReader(reader).ReadAsync("course", "select", CancellationToken.None);

        Assert.Equal(expected, result.Status);
        Assert.Null(result.Options);
    }

    [Fact]
    public async Task DuplicateOptionsAreInvalidInsteadOfAnEmptyList()
    {
        var reader = new StubReader(new(PropertyLookupStatus.Found,
            new("course", "Cursos", "select", [new("a", "Uno", false), new("a", "Dos", true)])));

        var result = await new ActivitySourceReader(reader).ReadAsync("course", "select", CancellationToken.None);

        Assert.Equal(ActivitySourceReadStatus.InvalidResponse, result.Status);
        Assert.Null(result.Options);
    }

    [Fact]
    public async Task DifferentPropertyIdentityIsInvalid()
    {
        var reader = new StubReader(new(PropertyLookupStatus.Found,
            new("other", "Cursos", "select", [])));

        var result = await new ActivitySourceReader(reader).ReadAsync("course", "select", CancellationToken.None);

        Assert.Equal(ActivitySourceReadStatus.InvalidResponse, result.Status);
        Assert.Null(result.Options);
    }

    [Fact]
    public async Task InvalidInputDoesNotCallProvider()
    {
        var reader = new StubReader(new(PropertyLookupStatus.Unavailable, null));
        var result = await new ActivitySourceReader(reader).ReadAsync("  ", "select", CancellationToken.None);

        Assert.Equal(ActivitySourceReadStatus.InvalidInput, result.Status);
        Assert.Equal(0, reader.Calls);
    }

    [Fact]
    public async Task FoundWithoutMetadataIsInvalid()
    {
        var reader = new StubReader(new(PropertyLookupStatus.Found, null));
        var result = await new ActivitySourceReader(reader).ReadAsync("course", "select", CancellationToken.None);

        Assert.Equal(ActivitySourceReadStatus.InvalidResponse, result.Status);
    }

    [Fact]
    public async Task PassesCancellationToUnderlyingReader()
    {
        using var cancellation = new CancellationTokenSource();
        var reader = new StubReader(new(PropertyLookupStatus.Unavailable, null));
        var source = new ActivitySourceReader(reader);

        await source.ReadAsync("course", "select", cancellation.Token);
        Assert.Equal(cancellation.Token, reader.ReceivedToken);

        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            source.ReadAsync("course", "select", cancellation.Token));
    }

    private sealed class StubReader(PropertyLookupResult result) : IActivityTypePropertyReader
    {
        public PropertyLookupResult Result { get; set; } = result;
        public CancellationToken ReceivedToken { get; private set; }
        public int Calls { get; private set; }

        public Task<PropertyLookupResult> FindAsync(string internalName, CancellationToken cancellationToken)
        {
            Calls++;
            ReceivedToken = cancellationToken;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Result);
        }
    }
}
