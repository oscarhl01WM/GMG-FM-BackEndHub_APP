using Hub.Business.Authorization;
using Hub.Business.ActivityTracking;
using Hub.Business.Reports;
using Hub.Business.Students;
using Hub.Models.Enums;
using Hub.Models.Students;
using Hub.UnitTests.Authorization;
using Hub.UnitTests.Students;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class ActivityTrackingReportServiceTests
{
    [Fact]
    public async Task ReadsOnlyAuthorizedActiveBusinessesBeforeQueryingAssignments()
    {
        var fixture = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = fixture.AddAccount(UserRole.Coordination);
        var active = new StudentReference(Guid.NewGuid(), "active", "contact");
        var historical = new StudentReference(Guid.NewGuid(), "old", "contact");
        var store = new StudentCacheServiceTests.Store();
        StudentCrmCacheRecord Profile(StudentReference student, string state) => new(student.Id, 0, "contact")
        { State = state, Archived = false, Pipeline = "pipeline", DealState = StudentCacheComponentState.Available,
          DealFetchedAtUtc = DateTimeOffset.UtcNow, PeriodRead = true, PeriodFetchedAtUtc = DateTimeOffset.UtcNow };
        store.Profiles[active.Id] = Profile(active, "Activo");
        store.Profiles[historical.Id] = Profile(historical, "Egresado");
        var query = new Query();
        var service = new ActivityTrackingReportService(new Directory([active, historical]),
            new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 100),
            new ReportAuthorization(fixture.Service, new BusinessBatchAuthorizationService(fixture.Service)), query, new References());
        var result = await service.ListAsync(actor.Id, new(), default);
        Assert.Equal(new[] { active.Id }, query.Ids);
        Assert.Empty(result.Items);
        Assert.Equal(0, result.TotalPages);
    }

    [Fact]
    public async Task MissingSessionIsRejectedBeforeDirectoryOrCacheRead()
    {
        var fixture = new CoordinationBusinessAuthorizationTests.Fixture();
        var directory = new Directory([]);
        var store = new StudentCacheServiceTests.Store();
        var query = new Query();
        var service = new ActivityTrackingReportService(directory,
            new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 100),
            new ReportAuthorization(fixture.Service, new BusinessBatchAuthorizationService(fixture.Service)), query, new References());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ListAsync(Guid.Empty, new(), default));
        Assert.False(directory.Called);
        Assert.Equal(0, store.ProfileReadCalls);
        Assert.Null(query.Ids);
    }

    [Fact]
    public async Task ActorDeactivatedDuringPerBusinessAuthorizationCannotReadCache()
    {
        var fixture = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = fixture.AddAccount(UserRole.Coordination);
        fixture.OnAccountLookup = count => { if (count == 3) actor.Status = UserAccountStatus.Deactivated; };
        var reference = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var store = new StudentCacheServiceTests.Store();
        var query = new Query();
        var service = new ActivityTrackingReportService(new Directory([reference]),
            new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 100),
            new ReportAuthorization(fixture.Service, new BusinessBatchAuthorizationService(fixture.Service)), query, new References());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ListAsync(actor.Id, new(), default));
        Assert.Equal(0, store.ProfileReadCalls);
        Assert.Null(query.Ids);
        Assert.Single(fixture.Events);
    }

    [Fact]
    public void PublicResponseDoesNotContainStudentOrAssignmentFields()
    {
        var page = new ReportPage([new(null, "Sin ruta", Guid.NewGuid(), "Actividad", Guid.NewGuid(), "Tipo", 1, 1, 0)],
            1, 25, 1, 1, new([], [], [], []), new(false, false, null));
        var json = System.Text.Json.JsonSerializer.Serialize(page, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        Assert.DoesNotContain("student", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("businessId", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("assignmentId", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("grade", json, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class Directory(IReadOnlyList<StudentReference> references) : IStudentDirectoryRepository
    {
        public bool Called { get; private set; }
        public Task<IReadOnlyList<StudentReference>> ListAsync(CancellationToken token) { Called = true; return Task.FromResult(references); }
        public Task<StudentReference?> FindAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class Query : IActivityTrackingReportQuery
    {
        public Guid[]? Ids { get; private set; }
        public Task<ActivityTrackingReportSnapshot> ReadAsync(IReadOnlyList<Guid> ids, CancellationToken token)
        { Ids = ids.ToArray(); return Task.FromResult(new ActivityTrackingReportSnapshot([], [], [])); }
    }
    private sealed class References : ICoordinationReferenceService
    {
        public string Protect(Guid actor, string owner) => "token-" + owner;
        public string? Unprotect(Guid actor, string token) => token.StartsWith("token-", StringComparison.Ordinal) ? token[6..] : null;
    }
}
