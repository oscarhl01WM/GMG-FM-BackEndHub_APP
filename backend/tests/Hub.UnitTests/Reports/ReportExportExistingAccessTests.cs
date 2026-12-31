using System.Text.Json;
using Hub.Business.ActivityResults;
using Hub.Business.Authorization;
using Hub.Business.Reports;
using Hub.Business.Students;
using Hub.Models.Enums;
using Hub.UnitTests.Authorization;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class ReportExportExistingAccessTests
{
    [Fact]
    public async Task UsesExistingAccessToExportAllRowsAndSelectedColumns()
    {
        var f = new Fixture();
        f.Source.Rows = Enumerable.Range(1, 27).Select(i =>
            (IReadOnlyList<ReportCell>)new[] { ReportCell.Available("Ruta " + i) }).ToArray();
        var bytes = await f.Service.ExportAsync(f.ActorId, "activity-tracking",
            new Dictionary<string, JsonElement>(), ["route"], false, default);
        Assert.Equal(new byte[] { 1, 2, 3 }, bytes);
        Assert.Equal(27, f.Writer.Rows);
        Assert.Equal(f.Ids, f.Source.AuthorizedBusinesses);
        Assert.Equal(new[] { "route" }, f.Writer.Columns);
    }

    [Fact]
    public async Task DeniedActorIsAuditedWithoutReadingDirectoryOrGeneratingWorkbook()
    {
        var f = new Fixture(UserAccountStatus.Deactivated);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Service.ExportAsync(f.ActorId,
            "activity-tracking", new Dictionary<string, JsonElement>(), ["route"], false, default));
        Assert.False(f.Directory.Called);
        Assert.Equal(0, f.Writer.Calls);
        Assert.Single(f.Accounts.Events);
    }

    [Fact]
    public async Task RevokedColumnAfterGenerationPreventsDownload()
    {
        var f = new Fixture();
        f.Source.Rows = [new[] { ReportCell.Available("Ruta") }];
        f.Writer.AfterWrite = () => f.Columns.Allowed.Clear();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Service.ExportAsync(f.ActorId,
            "activity-tracking", new Dictionary<string, JsonElement>(), ["route"], false, default));
        Assert.Equal(new byte[] { 0, 0, 0 }, f.Writer.LastBytes);
    }

    private sealed class Fixture
    {
        public CoordinationBusinessAuthorizationTests.Fixture Accounts { get; } = new();
        public Guid ActorId { get; }
        public Guid[] Ids { get; } = [Guid.NewGuid(), Guid.NewGuid()];
        public Directory Directory { get; }
        public Source Source { get; } = new();
        public Writer Writer { get; } = new();
        public Columns Columns { get; } = new();
        public ReportExportService Service { get; }
        public Fixture(UserAccountStatus status = UserAccountStatus.Active)
        {
            ActorId = Accounts.AddAccount(UserRole.SuperAdmin, status).Id;
            Directory = new Directory(Ids);
            var auth = new ReportAuthorization(Accounts.Service, new BusinessBatchAuthorizationService(Accounts.Service));
            Service = new ReportExportService(Directory, auth, Source, Writer, Columns,
                new ReportExportAuthorization(auth, new Session(), Columns));
        }
    }
    private sealed class Directory(IReadOnlyList<Guid> ids) : IStudentDirectoryRepository
    {
        public bool Called { get; private set; }
        public Task<IReadOnlyList<StudentReference>> ListAsync(CancellationToken token)
        { Called = true; return Task.FromResult<IReadOnlyList<StudentReference>>(ids.Select(id => new StudentReference(id, id.ToString(), id.ToString())).ToArray()); }
        public Task<StudentReference?> FindAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class Source : IReportExportDataSource
    {
        public IReadOnlyList<IReadOnlyList<ReportCell>> Rows { get; set; } = [];
        public IReadOnlyList<Guid> AuthorizedBusinesses { get; private set; } = [];
        public Task<ReportExportData> ReadAsync(Guid actor, ReportExportSelection selection,
            IReadOnlyDictionary<string, JsonElement> filters, IReadOnlyList<Guid> authorized, CancellationToken token)
        { AuthorizedBusinesses = authorized; return Task.FromResult(new ReportExportData(Rows, authorized, false)); }
    }
    private sealed class Writer : IReportWorkbookWriter
    {
        public int Calls { get; private set; }
        public int Rows { get; private set; }
        public string[] Columns { get; private set; } = [];
        public Action? AfterWrite { get; set; }
        public byte[] LastBytes { get; private set; } = [];
        public byte[] Write(IReadOnlyList<ReportColumn> columns, IReadOnlyList<IReadOnlyList<ReportCell>> rows, string missingText = "Sin dato")
        { Calls++; Rows = rows.Count; Columns = columns.Select(column => column.Id).ToArray(); LastBytes = [1, 2, 3]; AfterWrite?.Invoke(); return LastBytes; }
    }
    private sealed class Columns : IReportExportColumnAuthorization
    {
        public HashSet<string> Allowed { get; } = ["route"];
        public Task<IReadOnlySet<string>> GetAllowedAsync(Guid actor, string report, CancellationToken token) =>
            Task.FromResult<IReadOnlySet<string>>(Allowed.ToHashSet(StringComparer.Ordinal));
    }
    private sealed class Session : IReportSessionValidator
    { public Task<bool> IsValidAsync(Guid actor, CancellationToken token) => Task.FromResult(true); }
}
