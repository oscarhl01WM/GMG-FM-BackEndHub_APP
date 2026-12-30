using Hub.Api.ActivityTypes;
using Hub.Api.Controllers;
using Hub.Business.ActivityTypes;
using Hub.Business.RouteAssignments;
using Hub.Business.Students;
using Hub.Models.Students;
using Microsoft.AspNetCore.Authorization;
using Xunit;

namespace Hub.UnitTests.Students;

public sealed class StudentCacheScopeTests
{
    [Fact]
    public void OrdinaryDirectoryUsesCacheAndDoesNotInjectCrmReaders()
    {
        var parameters = Assert.Single(typeof(CachedStudentDirectoryService).GetConstructors()).GetParameters().Select(x => x.ParameterType).ToArray();
        Assert.Contains(typeof(StudentCacheService), parameters);
        Assert.DoesNotContain(typeof(IStudentCrmBatchReader), parameters);
        Assert.DoesNotContain(typeof(IStudentCrmOwnerReader), parameters);
        var program = File.ReadAllText(FindProgram());
        Assert.Contains("AddScoped<IStudentDirectoryService, CachedStudentDirectoryService>", program);
        Assert.DoesNotContain("AddScoped<IStudentProfileReader>", program);
        Assert.DoesNotContain("AddScoped<IStudentStateReader>", program);
        Assert.DoesNotContain("AddScoped<IStudentOwnerLookup>", program);
    }

    [Fact]
    public void ReportCacheReaderDoesNotDependOnDirectCrmReaders()
    {
        var parameters = Assert.Single(typeof(StudentCacheService).GetConstructors()).GetParameters()
            .Select(parameter => parameter.ParameterType).ToArray();
        Assert.DoesNotContain(typeof(IStudentCrmBatchReader), parameters);
        Assert.DoesNotContain(typeof(IStudentCrmOwnerReader), parameters);
        Assert.DoesNotContain(typeof(IStudentProfileReader), parameters);
        Assert.DoesNotContain(typeof(IStudentStateReader), parameters);
    }

    [Fact]
    public void MetadataClientDoesNotUseStudentCacheAndDirectReadRequiresSuperAdmin()
    {
        Assert.True(typeof(IActivityTypePropertyReader).IsAssignableFrom(typeof(HubSpotPropertyClient)));
        Assert.False(typeof(IStudentCrmBatchReader).IsAssignableFrom(typeof(HubSpotPropertyClient)));
        var method = typeof(StudentsController).GetMethod(nameof(StudentsController.ReadDirectly))!;
        var authorization = Assert.Single(method.GetCustomAttributes(typeof(AuthorizeAttribute), false).Cast<AuthorizeAttribute>());
        Assert.Equal("SuperAdmin", authorization.Roles);
    }

    [Fact]
    public void AssignmentReadersUseCacheWithoutDirectStudentCrmReaders()
    {
        foreach (var type in new[] { typeof(RouteSelectionSource), typeof(AssignmentBusinessContextSource), typeof(RouteAssignmentReviewService) })
        {
            var parameters = Assert.Single(type.GetConstructors()).GetParameters().Select(parameter => parameter.ParameterType).ToArray();
            Assert.Contains(typeof(StudentCacheService), parameters);
            Assert.DoesNotContain(typeof(IStudentStateReader), parameters);
            Assert.DoesNotContain(typeof(IStudentProfileReader), parameters);
            Assert.DoesNotContain(typeof(IStudentCrmBatchReader), parameters);
            Assert.DoesNotContain(typeof(IStudentCrmOwnerReader), parameters);
        }
    }

    [Theory]
    [InlineData("Activo")]
    [InlineData("Egresado")]
    [InlineData("Excluido")]
    [InlineData("Retiro voluntario")]
    public async Task IndividualResultsRequiresPeriodAndContactForEveryListedState(string state)
    {
        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var store = new StudentCacheServiceTests.Store();
        store.Profiles[id] = new StudentCrmCacheRecord(id, 0, "contact")
        {
            State = state, Pipeline = "pipeline", Archived = false,
            DealState = StudentCacheComponentState.Available, DealFetchedAtUtc = now,
            ContactState = StudentCacheComponentState.Available, ContactFetchedAtUtc = now
        };
        var service = new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 100);
        var scope = Enum.Parse<StudentCacheReadScope>("IndividualResults");
        var missingPeriod = await service.ReadAsync([id], default, scope);
        Assert.True(missingPeriod.Pending);
        Assert.Empty(missingPeriod.Profiles);
        store.Profiles[id].PeriodRead = true;
        store.Profiles[id].PeriodFetchedAtUtc = now;
        var confirmedEmpty = await service.ReadAsync([id], default, scope);
        Assert.False(confirmedEmpty.Pending);
        Assert.Single(confirmedEmpty.Profiles);
        store.Profiles[id].ContactFetchedAtUtc = null;
        var missingContact = await service.ReadAsync([id], default, scope);
        Assert.True(missingContact.Pending);
        Assert.Empty(missingContact.Profiles);
    }

    [Fact]
    public async Task IndividualResultsRequiresHistoricalOwnerAndWarnsOnStalePeriod()
    {
        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var store = new StudentCacheServiceTests.Store();
        store.Profiles[id] = new StudentCrmCacheRecord(id, 0, "contact")
        {
            State = "Egresado", Pipeline = "pipeline", Archived = false,
            DealState = StudentCacheComponentState.Available, DealFetchedAtUtc = now,
            ContactState = StudentCacheComponentState.Available, ContactFetchedAtUtc = now,
            CoordinatorId = "owner", PeriodRead = true, PeriodFetchedAtUtc = now.AddHours(-25),
            PeriodLastFailureAtUtc = now.AddMinutes(-1), PeriodFailureCategory = "unavailable"
        };
        var service = new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 100);
        var scope = Enum.Parse<StudentCacheReadScope>("IndividualResults");
        Assert.True((await service.ReadAsync([id], default, scope)).Pending);
        store.Owners["owner"] = new StudentCrmOwnerCacheRecord
        { OwnerId = "owner", Name = "Coordinación", State = StudentCacheComponentState.Available, FetchedAtUtc = now };
        var result = await service.ReadAsync([id], default, scope);
        Assert.Single(result.Profiles);
        Assert.Equal(store.Profiles[id].PeriodFetchedAtUtc, result.OldestAffectedAtUtc);
    }

    [Fact]
    public async Task IndividualResultsDoesNotChangeAggregateReportScope()
    {
        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var store = new StudentCacheServiceTests.Store();
        store.Profiles[id] = new StudentCrmCacheRecord(id, 0, "contact")
        { State = "Egresado", Pipeline = "pipeline", Archived = false,
          DealState = StudentCacheComponentState.Available, DealFetchedAtUtc = now };
        var service = new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 100);
        var aggregate = await service.ReadAsync([id], default, StudentCacheReadScope.Report);
        Assert.False(aggregate.Pending);
        Assert.Single(aggregate.Profiles);
        var individual = await service.ReadAsync([id], default, Enum.Parse<StudentCacheReadScope>("IndividualResults"));
        Assert.True(individual.Pending);
        Assert.Empty(individual.Profiles);
    }

    private static string FindProgram()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "src", "Hub.Api", "Program.cs");
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException("No se encontró el código de composición de la API.");
    }
}
