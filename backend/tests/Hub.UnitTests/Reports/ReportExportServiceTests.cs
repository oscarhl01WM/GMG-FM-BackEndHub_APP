using System.Text.Json;
using Hub.Business.ActivityResults;
using Hub.Business.Authorization;
using Hub.Business.Reports;
using Hub.Business.Students;
using Hub.Models.Enums;
using Hub.UnitTests.Authorization;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class ReportExportServiceTests
{
    [Fact]
    public async Task ExportsAllCapturedRowsAndSelectedColumnsWithoutPagination()
    {
        var fixture = new Fixture();
        fixture.Source.Rows = Enumerable.Range(1, 27)
            .Select(i => (IReadOnlyList<ReportCell>)new[] { ReportCell.Available("Ruta " + i) }).ToArray();
        var bytes = await fixture.Service.ExportAsync(fixture.ActorId, "activity-tracking",
            new Dictionary<string, JsonElement>(), ["route"], false, default);
        Assert.Equal(new byte[] { 1, 2, 3 }, bytes);
        Assert.Equal(27, fixture.Writer.Rows);
        Assert.Equal(new[] { "route" }, fixture.Writer.ColumnIds);
        Assert.Equal(fixture.Businesses, fixture.Source.AuthorizedBusinesses);
        Assert.Equal(2, fixture.Columns.Calls);
    }

    [Fact]
    public async Task PartialDataRequiresWarningBeforeAnyWorkbookIsGenerated()
    {
        var fixture = new Fixture();
        fixture.Source.Partial = true;
        await Assert.ThrowsAsync<ReportExportPartialException>(() =>
            fixture.Service.ExportAsync(fixture.ActorId, "activity-tracking",
                new Dictionary<string, JsonElement>(), ["route"], false, default));
        Assert.Equal(0, fixture.Writer.Calls);
        await fixture.Service.ExportAsync(fixture.ActorId, "activity-tracking",
            new Dictionary<string, JsonElement>(), ["route"], true, default);
        Assert.Equal(1, fixture.Writer.Calls);
        Assert.Equal(0, fixture.Writer.Rows);
    }

    [Fact]
    public async Task ContinuingPartialWarningReadsTheLatestRows()
    {
        var fixture = new Fixture();
        fixture.Source.Partial = true;
        fixture.Source.Rows = [new[] { ReportCell.Available("Antes") }];
        await Assert.ThrowsAsync<ReportExportPartialException>(() => fixture.Service.ExportAsync(
            fixture.ActorId, "activity-tracking", new Dictionary<string, JsonElement>(), ["route"], false, default));
        fixture.Source.Rows = [new[] { ReportCell.Available("Después 1") }, new[] { ReportCell.Available("Después 2") }];
        await fixture.Service.ExportAsync(fixture.ActorId, "activity-tracking", new Dictionary<string, JsonElement>(), ["route"], true, default);
        Assert.Equal(2, fixture.Writer.Rows);
        Assert.Equal(1, fixture.Writer.Calls);
    }

    [Fact]
    public async Task ConfirmedEmptyResultDoesNotGenerateWorkbook()
    {
        var fixture = new Fixture();
        await Assert.ThrowsAsync<ReportExportEmptyException>(() =>
            fixture.Service.ExportAsync(fixture.ActorId, "activity-tracking",
                new Dictionary<string, JsonElement>(), ["route"], false, default));
        Assert.Equal(0, fixture.Writer.Calls);
    }

    [Fact]
    public async Task RevokedColumnAfterGenerationPreventsRelease()
    {
        var fixture = new Fixture();
        fixture.Source.Rows = [new[] { ReportCell.Available("Ruta") }];
        fixture.Writer.AfterWrite = () => fixture.Columns.Allowed.Clear();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            fixture.Service.ExportAsync(fixture.ActorId, "activity-tracking",
                new Dictionary<string, JsonElement>(), ["route"], false, default));
        Assert.Equal(new byte[] { 0, 0, 0 }, fixture.Writer.LastBytes);
    }

    [Fact]
    public async Task SourceFailureDoesNotBecomePartialDownload()
    {
        var fixture = new Fixture();
        fixture.Source.Failure = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Service.ExportAsync(fixture.ActorId, "activity-tracking",
                new Dictionary<string, JsonElement>(), ["route"], true, default));
        Assert.Equal(0, fixture.Writer.Calls);
    }

    private sealed class Fixture
    {
        public Guid ActorId { get; }
        public Guid[] Businesses { get; } = [Guid.NewGuid(), Guid.NewGuid()];
        public Source Source { get; } = new();
        public Writer Writer { get; } = new();
        public Columns Columns { get; } = new();
        public ReportExportService Service { get; }
        public Fixture()
        {
            var fixture = new CoordinationBusinessAuthorizationTests.Fixture();
            ActorId = fixture.AddAccount(UserRole.SuperAdmin).Id;
            var authorization = new ReportAuthorization(fixture.Service, new BusinessBatchAuthorizationService(fixture.Service));
            var revalidation = new ReportExportAuthorization(authorization, new Session(), Columns);
            Service = new ReportExportService(new Directory(Businesses), authorization, Source, Writer, Columns, revalidation);
        }
    }
    private sealed class Directory(IReadOnlyList<Guid> ids) : IStudentDirectoryRepository
    {
        public Task<IReadOnlyList<StudentReference>> ListAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<StudentReference>>(ids.Select(id => new StudentReference(id, id.ToString(), id.ToString())).ToArray());
        public Task<StudentReference?> FindAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class Source : IReportExportDataSource
    {
        public IReadOnlyList<IReadOnlyList<ReportCell>> Rows { get; set; } = [];
        public bool Partial { get; set; }
        public bool Failure { get; set; }
        public IReadOnlyList<Guid> AuthorizedBusinesses { get; private set; } = [];
        public Task<ReportExportData> ReadAsync(Guid actorId, ReportExportSelection selection,
            IReadOnlyDictionary<string, JsonElement> filters, IReadOnlyList<Guid> authorizedBusinesses,
            CancellationToken cancellationToken)
        {
            if (Failure) throw new InvalidOperationException("Error sintético.");
            AuthorizedBusinesses = authorizedBusinesses;
            return Task.FromResult(new ReportExportData(Rows, authorizedBusinesses, Partial));
        }
    }
    private sealed class Writer : IReportWorkbookWriter
    {
        public int Calls { get; private set; }
        public int Rows { get; private set; }
        public string[] ColumnIds { get; private set; } = [];
        public Action? AfterWrite { get; set; }
        public byte[] LastBytes { get; private set; } = [];
        public byte[] Write(IReadOnlyList<ReportColumn> columns, IReadOnlyList<IReadOnlyList<ReportCell>> rows,
            string missingText = "Sin dato")
        {
            Calls++; Rows = rows.Count; ColumnIds = columns.Select(column => column.Id).ToArray();
            LastBytes = [1, 2, 3]; AfterWrite?.Invoke(); return LastBytes;
        }
    }
    private sealed class Columns : IReportExportColumnAuthorization
    {
        public HashSet<string> Allowed { get; } = ["route"];
        public int Calls { get; private set; }
        public Task<IReadOnlySet<string>> GetAllowedAsync(Guid actorId, string report, CancellationToken token)
        { Calls++; return Task.FromResult<IReadOnlySet<string>>(Allowed.ToHashSet(StringComparer.Ordinal)); }
    }
    private sealed class Session : IReportSessionValidator
    {
        public Task<bool> IsValidAsync(Guid actorId, CancellationToken token) => Task.FromResult(true);
    }
}
