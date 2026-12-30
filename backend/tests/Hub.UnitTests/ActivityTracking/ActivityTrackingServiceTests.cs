using Hub.Business.ActivityTracking;
using Hub.Business.Activities;
using Hub.Business.ActivityResults;
using Hub.Business.Authorization;
using Hub.Business.Students;
using Hub.Models.Enums;
using Hub.Models.Students;
using Hub.UnitTests.Students;
using Hub.Api.ActivityTracking;
using Hub.Api.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Hub.Repositories.ActivityTracking;
using Hub.Repositories.Persistence;
using System.Security.Claims;
using System.Text.Json;
using Xunit;

namespace Hub.UnitTests.ActivityTracking;

public sealed class ActivityTrackingServiceTests
{
    [Fact]
    public async Task FiltersAssignmentsBeforePagingAndNeverReadsCrmDirectly()
    {
        var reference = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([reference]);
        var cache = CacheFor(reference, "María", "owner-a");
        var rows = Enumerable.Range(0, 23).Select(i => Assignment(reference.Id, $"Curso {i}")).ToArray();
        var query = new Query(rows);
        var service = Create(data, cache, query);
        var result = await service.ListAsync(data.ActorId(UserRole.SuperAdmin), UserRole.SuperAdmin,
            new ActivityTrackingRequest { Student = "MAR", Activity = "curso", Page = 2 }, default);
        Assert.Equal(23, result.TotalItems);
        Assert.Equal(2, result.TotalPages);
        Assert.Equal(3, result.Items.Count);
        Assert.All(result.Items, item => Assert.Equal("unavailable", item.Result.State));
        Assert.All(result.Items, item => Assert.Equal(reference.Id, item.StudentId));
        Assert.Equal(0, data.StateReads);
        Assert.Equal(0, data.ProfileReads);
        Assert.Equal(0, data.DirectoryReads);
    }

    [Fact]
    public async Task TextFiltersIgnoreAccentsAcrossDisplayedColumns()
    {
        var reference = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([reference]);
        var cache = CacheFor(reference, "María", "owner-a");
        cache.Profiles[reference.Id].Identification = "CÉDULA";
        var field = Guid.NewGuid();
        var template = $"{{\"schemaVersion\":1,\"specialProperties\":[],\"modules\":[],\"localFields\":[{{\"id\":\"{field}\",\"name\":\"Autorización\",\"propertyType\":\"text\",\"isRequiredForCompletion\":false}}]}}";
        var assignment = Assignment(reference.Id, "Formación") with { TemplateSnapshot = template };
        var source = new Source(new TrackingResults(new Dictionary<Guid, TrackingEvaluation>
        { [assignment.AssignmentId] = new(new("available", "approved"), new("available", "Asistió")) },
            new Dictionary<TrackingFieldKey, TrackingValue> { [new(assignment.AssignmentId, field)] = new("available", "Permiso") }));
        var service = Create(data, cache, new Query([assignment]), resultsSource: source);
        var result = await service.ListAsync(data.ActorId(UserRole.SuperAdmin), UserRole.SuperAdmin,
            new ActivityTrackingRequest { Student = "maria", Identification = "cedula", Activity = "formacion",
                Result = "asistio", SpecialFields = "autorizacion" }, default);
        Assert.Equal(assignment.AssignmentId, Assert.Single(result.Items).AssignmentId);
    }

    [Fact]
    public async Task RetiredAndReassignedRowsRemainSeparateAndUseCurrentBusinessRoute()
    {
        var reference = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([reference]);
        var cache = CacheFor(reference, "Ana", "owner-a");
        var routeId = Guid.NewGuid();
        var first = Assignment(reference.Id, "Gira") with { Retired = true, RouteVersionId = routeId, RouteName = "Ruta actual", RouteVersion = 2 };
        var second = Assignment(reference.Id, "Gira") with { RouteVersionId = routeId, RouteName = "Ruta actual", RouteVersion = 2 };
        var service = Create(data, cache, new Query([first, second]));
        var actor = data.ActorId(UserRole.SuperAdmin);
        var active = await service.ListAsync(actor, UserRole.SuperAdmin, new ActivityTrackingRequest(), default);
        Assert.Equal(second.AssignmentId, Assert.Single(active.Items).AssignmentId);
        var all = await service.ListAsync(actor, UserRole.SuperAdmin, new ActivityTrackingRequest { IncludeRetired = true }, default);
        Assert.Equal(2, all.Items.Count);
        Assert.Contains(all.Items, row => row.AssignmentId == first.AssignmentId && row.Retired);
        Assert.All(all.Items, row => Assert.Equal("Ruta actual", row.Route.Name));
    }

    [Fact]
    public async Task UnavailableResultsDoNotMatchResultOrStatusFilters()
    {
        var reference = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([reference]);
        var service = Create(data, CacheFor(reference, "Ana", "owner-a"), new Query([Assignment(reference.Id, "Curso")]));
        var actor = data.ActorId(UserRole.SuperAdmin);
        var byResult = await service.ListAsync(actor, UserRole.SuperAdmin, new ActivityTrackingRequest { Result = "70" }, default);
        var byState = await service.ListAsync(actor, UserRole.SuperAdmin, new ActivityTrackingRequest { ActivityState = "pending" }, default);
        Assert.Empty(byResult.Items);
        Assert.Empty(byState.Items);
    }

    [Fact]
    public async Task FailingResultsSourceDoesNotHideAuthorizedAssignments()
    {
        var reference = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([reference]);
        var service = Create(data, CacheFor(reference, "Ana", "owner-a"), new Query([Assignment(reference.Id, "Curso")]),
            resultsSource: new FailingSource());
        var result = await service.ListAsync(data.ActorId(UserRole.SuperAdmin), UserRole.SuperAdmin, new ActivityTrackingRequest(), default);
        var item = Assert.Single(result.Items);
        Assert.Equal("unavailable", item.Result.State);
        Assert.Equal("unavailable", item.ActivityState.State);
    }

    [Fact]
    public async Task CombinedFiltersApplyBeforePageAndInvalidPageIsAdjusted()
    {
        var reference = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([reference]);
        var cache = CacheFor(reference, "Ana", "owner-a");
        cache.Profiles[reference.Id].Identification = "12345";
        var rows = Enumerable.Range(0, 22).Select(i => Assignment(reference.Id, $"Gira {i}")).ToArray();
        var service = Create(data, cache, new Query(rows));
        var result = await service.ListAsync(data.ActorId(UserRole.SuperAdmin), UserRole.SuperAdmin,
            new ActivityTrackingRequest { Student = "an", Identification = "345", Activity = "gira", Page = 8 }, default);
        Assert.Equal(22, result.TotalItems);
        Assert.Equal(2, result.Page);
        Assert.True(result.PageAdjusted);
        Assert.Equal(2, result.Items.Count);
        var noMatch = await service.ListAsync(data.ActorId(UserRole.SuperAdmin), UserRole.SuperAdmin,
            new ActivityTrackingRequest { Student = "an", Identification = "999", Activity = "gira" }, default);
        Assert.Empty(noMatch.Items);
        Assert.Equal(0, noMatch.TotalPages);
    }

    [Fact]
    public async Task UnauthorizedAccountCannotReadCacheOrAssignments()
    {
        var reference = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([reference]);
        var cache = CacheFor(reference, "Ana", "owner-a");
        var query = new Query([Assignment(reference.Id, "Curso")]);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Create(data, cache, query)
            .ListAsync(Guid.NewGuid(), UserRole.SuperAdmin, new ActivityTrackingRequest(), default));
        Assert.Equal(0, cache.ProfileReadCalls);
        Assert.Equal(0, query.Calls);
    }

    [Fact]
    public async Task MissingCacheWaitsAndNeverQueriesAssignments()
    {
        var reference = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([reference]);
        var query = new Query([Assignment(reference.Id, "Curso")]);
        await Assert.ThrowsAsync<StudentCachePendingException>(() => Create(data, new StudentCacheServiceTests.Store(), query)
            .ListAsync(data.ActorId(UserRole.SuperAdmin), UserRole.SuperAdmin, new ActivityTrackingRequest(), default));
        Assert.Equal(0, query.Calls);
    }

    [Fact]
    public async Task ControllerReturnsLoadingWhileTheCacheIsBeingFilled()
    {
        var reference = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([reference]);
        var service = Create(data, new StudentCacheServiceTests.Store(), new Query([]));
        var controller = new ActivityTrackingController(service) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
        controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, data.ActorId(UserRole.SuperAdmin).ToString()),
            new Claim(ClaimTypes.Role, nameof(UserRole.SuperAdmin))], "test"));
        var response = Assert.IsType<ObjectResult>(await controller.List(new ActivityTrackingRequest(), default));
        Assert.Equal(StatusCodes.Status202Accepted, response.StatusCode);
        Assert.Equal("2", controller.Response.Headers.RetryAfter.ToString());
    }

    [Fact]
    public async Task ControllerDeniesRequestsWithoutAnIdentifiableActor()
    {
        var controller = new ActivityTrackingController(null!) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
        Assert.IsType<ForbidResult>(await controller.List(new ActivityTrackingRequest(), default));
    }

    [Fact]
    public async Task ControllerRejectsStaleCoordinationWithoutReadingAssignments()
    {
        var reference = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([reference]);
        var query = new Query([Assignment(reference.Id, "Curso")]);
        var controller = new ActivityTrackingController(Create(data, CacheFor(reference, "Ana", "owner-a"), query))
        { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
        controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, data.ActorId(UserRole.SuperAdmin).ToString()),
            new Claim(ClaimTypes.Role, nameof(UserRole.SuperAdmin))], "test"));
        var response = Assert.IsType<ConflictObjectResult>(await controller.List(new ActivityTrackingRequest { Coordination = "ref:invalid" }, default));
        Assert.Contains("coordination_reference_stale", System.Text.Json.JsonSerializer.Serialize(response.Value));
        Assert.Equal(0, query.Calls);
    }

    [Fact]
    public async Task FailedCacheForOneBusinessMarksRowsAndTotalsPartial()
    {
        var first = new StudentReference(Guid.NewGuid(), "deal-a", "contact-a");
        var missing = new StudentReference(Guid.NewGuid(), "deal-b", "contact-b");
        var data = new StudentDirectoryServiceTests.FakeData([first, missing]);
        var store = CacheFor(first, "Ana", "owner-a");
        var now = DateTimeOffset.UtcNow;
        var failed = new StudentCacheRefreshRequest(Guid.NewGuid(), "student", missing.Id.ToString("D"), now.AddMinutes(-1));
        failed.Finish(allTargetsProcessed: false, hadError: true, now);
        store.Work[("student", missing.Id.ToString("D"))] = failed;
        var result = await Create(data, store, new Query([Assignment(first.Id, "Curso"), Assignment(missing.Id, "Otro")]))
            .ListAsync(data.ActorId(UserRole.SuperAdmin), UserRole.SuperAdmin, new ActivityTrackingRequest(), default);
        Assert.True(result.Cache.Partial);
        Assert.Single(result.Items);
        Assert.Equal(1, result.TotalItems);
    }

    [Fact]
    public async Task PartialCacheDoesNotDeclareAnUnverifiableSelectionStale()
    {
        var first = new StudentReference(Guid.NewGuid(), "deal-a", "contact-a");
        var missing = new StudentReference(Guid.NewGuid(), "deal-b", "contact-b");
        var data = new StudentDirectoryServiceTests.FakeData([first, missing]);
        var store = CacheFor(first, "Ana", "owner-a");
        var now = DateTimeOffset.UtcNow;
        var failed = new StudentCacheRefreshRequest(Guid.NewGuid(), "student", missing.Id.ToString("D"), now.AddMinutes(-1));
        failed.Finish(allTargetsProcessed: false, hadError: true, now);
        store.Work[("student", missing.Id.ToString("D"))] = failed;
        var service = Create(data, store, new Query([Assignment(first.Id, "Curso")]));
        var actor = data.ActorId(UserRole.SuperAdmin);
        var otherOwner = new References().Protect(actor, "owner-b");
        await Assert.ThrowsAsync<StudentCacheUnavailableException>(() => service.ListAsync(actor, UserRole.SuperAdmin,
            new ActivityTrackingRequest { Coordination = "ref:" + otherOwner }, default));
        await Assert.ThrowsAsync<StudentCacheUnavailableException>(() => service.ListAsync(actor, UserRole.SuperAdmin,
            new ActivityTrackingRequest { Route = "ref:" + Guid.NewGuid() }, default));
    }

    [Fact]
    public async Task OldCacheAfterSourceFailureExposesFreshnessWarning()
    {
        var reference = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([reference]);
        var store = CacheFor(reference, "Ana", "owner-a");
        store.Profiles[reference.Id].ContactFetchedAtUtc = DateTimeOffset.UtcNow.AddHours(-25);
        store.Profiles[reference.Id].ContactLastFailureAtUtc = DateTimeOffset.UtcNow.AddSeconds(-10);
        store.Profiles[reference.Id].ContactFailureCategory = "unavailable";
        var result = await Create(data, store, new Query([Assignment(reference.Id, "Curso")]))
            .ListAsync(data.ActorId(UserRole.SuperAdmin), UserRole.SuperAdmin, new ActivityTrackingRequest(), default);
        Assert.True(result.Cache.Outdated);
        Assert.NotNull(result.Cache.OldestAffectedAtUtc);
        Assert.Single(result.Items);
    }

    [Fact]
    public async Task OwnCoordinationRemainsSelectedWhenPortfolioIsEmpty()
    {
        var data = new StudentDirectoryServiceTests.FakeData([]);
        var store = new StudentCacheServiceTests.Store();
        var actor = data.ActorId(UserRole.Coordination);
        var now = DateTimeOffset.UtcNow;
        store.Owners["own"] = new() { OwnerId = "own", Name = "Norte", Email = "coord@example.test", Active = true,
            State = StudentCacheComponentState.Available, FetchedAtUtc = now };
        var lookup = new StudentCrmOwnerLookupRecord(actor);
        lookup.RecordSuccess(OwnerLookupOutcome.Found, "own", now);
        store.Lookups[actor] = lookup;
        store.Targets[actor] = new(actor, "coord@example.test", 0);
        var result = await Create(data, store, new Query([])).ListAsync(actor, UserRole.Coordination, new ActivityTrackingRequest(), default);
        Assert.Empty(result.Items);
        Assert.Equal("ref:" + Assert.Single(result.CoordinationOptions).Ref, result.SelectedCoordination);
    }

    [Fact]
    public async Task RenewedCoordinationReferenceMatchesCurrentOptionAndKeepsTheSameOwner()
    {
        var first = new StudentReference(Guid.NewGuid(), "deal-a", "contact-a");
        var second = new StudentReference(Guid.NewGuid(), "deal-b", "contact-b");
        var data = new StudentDirectoryServiceTests.FakeData([first, second]);
        var store = CacheFor(first, "Ana", "owner-a");
        var now = DateTimeOffset.UtcNow;
        store.Profiles[second.Id] = new(second.Id, 0, second.HubspotContactId)
        { FirstName = "Beatriz", State = "Activo", CoordinatorId = "owner-b", ContactState = StudentCacheComponentState.Available,
          DealState = StudentCacheComponentState.Available, ContactFetchedAtUtc = now, DealFetchedAtUtc = now };
        store.Owners["owner-b"] = new() { OwnerId = "owner-b", Name = "Sur", State = StudentCacheComponentState.Available, FetchedAtUtc = now };
        var service = Create(data, store, new Query([Assignment(first.Id, "Curso A"), Assignment(second.Id, "Curso B")]),
            new CoordinationReferenceService(new EphemeralDataProtectionProvider()));
        var actor = data.ActorId(UserRole.SuperAdmin);
        var initial = await service.ListAsync(actor, UserRole.SuperAdmin, new ActivityTrackingRequest(), default);
        var selected = Assert.Single(initial.CoordinationOptions, option => option.Label == "Sur");
        var refreshed = await service.ListAsync(actor, UserRole.SuperAdmin,
            new ActivityTrackingRequest { Coordination = "ref:" + selected.Ref }, default);
        var row = Assert.Single(refreshed.Items);
        Assert.Equal("Beatriz", row.Student);
        Assert.Equal(second.Id, row.StudentId);
        var refreshedOption = Assert.Single(refreshed.CoordinationOptions, option => option.Label == "Sur");
        Assert.Equal("ref:" + refreshedOption.Ref, refreshed.SelectedCoordination);
        Assert.NotEqual(selected.Ref, refreshedOption.Ref);
        await Assert.ThrowsAsync<TrackingReferenceStaleException>(() => service.ListAsync(actor, UserRole.SuperAdmin,
            new ActivityTrackingRequest { Coordination = "ref:invalid" }, default));
    }

    [Fact]
    public async Task HomonymousCoordinationsRemainSeparateByOwnerIdentity()
    {
        var first = new StudentReference(Guid.NewGuid(), "deal-a", "contact-a");
        var second = new StudentReference(Guid.NewGuid(), "deal-b", "contact-b");
        var data = new StudentDirectoryServiceTests.FakeData([first, second]);
        var store = CacheFor(first, "Ana", "owner-a");
        var now = DateTimeOffset.UtcNow;
        store.Profiles[second.Id] = new(second.Id, 0, second.HubspotContactId)
        { FirstName = "Beatriz", State = "Activo", CoordinatorId = "owner-b", ContactState = StudentCacheComponentState.Available,
          DealState = StudentCacheComponentState.Available, ContactFetchedAtUtc = now, DealFetchedAtUtc = now };
        store.Owners["owner-b"] = new() { OwnerId = "owner-b", Name = "Coordinación", State = StudentCacheComponentState.Available, FetchedAtUtc = now };
        var tokens = new CoordinationReferenceService(new EphemeralDataProtectionProvider());
        var service = Create(data, store, new Query([Assignment(first.Id, "Curso A"), Assignment(second.Id, "Curso B")]), tokens);
        var actor = data.ActorId(UserRole.SuperAdmin);
        var initial = await service.ListAsync(actor, UserRole.SuperAdmin, new ActivityTrackingRequest(), default);
        Assert.Equal(2, initial.CoordinationOptions.Count);
        Assert.All(initial.CoordinationOptions, option => Assert.Equal("Coordinación", option.Label));
        var secondOption = Assert.Single(initial.CoordinationOptions, option => tokens.Unprotect(actor, option.Ref) == "owner-b");
        var selected = await service.ListAsync(actor, UserRole.SuperAdmin,
            new ActivityTrackingRequest { Coordination = "ref:" + secondOption.Ref }, default);
        Assert.Equal("Beatriz", Assert.Single(selected.Items).Student);
    }

    [Fact]
    public async Task SpecialFieldFilterUsesValuesOfTheIndividualAssignment()
    {
        var reference = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([reference]);
        var fieldId = Guid.NewGuid();
        var template = $"{{\"schemaVersion\":1,\"specialProperties\":[],\"modules\":[],\"localFields\":[{{\"id\":\"{fieldId}\",\"name\":\"Comentarios\",\"propertyType\":\"text\",\"isRequiredForCompletion\":false}}]}}";
        var first = Assignment(reference.Id, "Gira") with { Retired = true, TemplateSnapshot = template };
        var second = Assignment(reference.Id, "Gira") with { TemplateSnapshot = template };
        var source = new Source(new TrackingResults(new Dictionary<Guid, TrackingEvaluation>(), new Dictionary<TrackingFieldKey, TrackingValue>
        { [new(first.AssignmentId, fieldId)] = new("available", "Pendiente"), [new(second.AssignmentId, fieldId)] = new("available", "Recibido") }));
        var service = Create(data, CacheFor(reference, "Ana", "owner-a"), new Query([first, second]), resultsSource: source);
        var result = await service.ListAsync(data.ActorId(UserRole.SuperAdmin), UserRole.SuperAdmin,
            new ActivityTrackingRequest { IncludeRetired = true, SpecialFields = "recibido" }, default);
        Assert.Equal(second.AssignmentId, Assert.Single(result.Items).AssignmentId);
        Assert.Equal("Recibido", Assert.Single(result.Items[0].SpecialFields.Items).Display);
    }

    [Fact]
    public async Task RouteFilterUsesTheCurrentRouteAndDistinguishesNoRoute()
    {
        var first = new StudentReference(Guid.NewGuid(), "deal-a", "contact-a");
        var second = new StudentReference(Guid.NewGuid(), "deal-b", "contact-b");
        var data = new StudentDirectoryServiceTests.FakeData([first, second]);
        var store = CacheFor(first, "Ana", "owner-a");
        var now = DateTimeOffset.UtcNow;
        store.Profiles[second.Id] = new(second.Id, 0, second.HubspotContactId)
        { FirstName = "Beatriz", State = "Activo", ContactState = StudentCacheComponentState.Available,
          DealState = StudentCacheComponentState.Available, ContactFetchedAtUtc = now, DealFetchedAtUtc = now };
        var routeId = Guid.NewGuid();
        var routed = Assignment(first.Id, "Curso") with { Retired = true, RouteVersionId = routeId, RouteName = "Ruta", RouteVersion = 2 };
        var direct = Assignment(second.Id, "Curso");
        var service = Create(data, store, new Query([routed, direct]));
        var actor = data.ActorId(UserRole.SuperAdmin);
        var withRoute = await service.ListAsync(actor, UserRole.SuperAdmin,
            new ActivityTrackingRequest { IncludeRetired = true, Route = "ref:" + routeId }, default);
        Assert.Equal(routed.AssignmentId, Assert.Single(withRoute.Items).AssignmentId);
        var noRoute = await service.ListAsync(actor, UserRole.SuperAdmin,
            new ActivityTrackingRequest { IncludeRetired = true, Route = "none" }, default);
        Assert.Equal(direct.AssignmentId, Assert.Single(noRoute.Items).AssignmentId);
    }

    [Fact]
    public async Task KnownResultFiltersUseTheVisibleValueAndNeverInventUnavailableResults()
    {
        var reference = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([reference]);
        var first = Assignment(reference.Id, "Curso A");
        var second = Assignment(reference.Id, "Curso B");
        var source = new Source(new TrackingResults(new Dictionary<Guid, TrackingEvaluation>
        { [first.AssignmentId] = new(new("available", "approved"), new("available", "85")),
          [second.AssignmentId] = new(new("available", "pending"), new("missing")) }, new Dictionary<TrackingFieldKey, TrackingValue>()));
        var service = Create(data, CacheFor(reference, "Ana", "owner-a"), new Query([first, second]), resultsSource: source);
        var actor = data.ActorId(UserRole.SuperAdmin);
        var grade = await service.ListAsync(actor, UserRole.SuperAdmin,
            new ActivityTrackingRequest { ActivityState = "approved", Result = "8" }, default);
        Assert.Equal(first.AssignmentId, Assert.Single(grade.Items).AssignmentId);
        var missing = await service.ListAsync(actor, UserRole.SuperAdmin,
            new ActivityTrackingRequest { ActivityState = "pending", Result = "-" }, default);
        Assert.Equal(second.AssignmentId, Assert.Single(missing.Items).AssignmentId);
    }

    [Fact]
    public async Task SavedResultsFilterTheCorrectHistoricalAssignment()
    {
        var reference = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([reference]);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var field = Guid.NewGuid();
        var criterion = JsonSerializer.Serialize(new[] { new ActivityCriterion("minimumGrade", 70) }, options);
        var template = JsonSerializer.Serialize(new ActivityTemplateView(1, [], [], [new(field, "Comentarios", "text", false)]), options);
        var old = Assignment(reference.Id, "Gira") with { Retired = true, CriterionSnapshot = criterion, TemplateSnapshot = template };
        var current = Assignment(reference.Id, "Gira") with { CriterionSnapshot = criterion, TemplateSnapshot = template };
        await using var db = new HubDbContext(new DbContextOptionsBuilder<HubDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
        foreach (var assignment in new[] { old, current })
            db.ActivityAssignments.Add(new ActivityAssignmentRow { Id = assignment.AssignmentId, StudentId = assignment.StudentId,
                ActivityId = Guid.NewGuid(), TypeId = Guid.NewGuid(), AssignedByUserId = Guid.NewGuid(),
                Status = assignment.Retired ? 1 : 0, CriterionSnapshot = criterion, TemplateSnapshot = template });
        ActivityResultRow Result(TrackingAssignment assignment, int grade, string comment) => new()
        {
            Id = Guid.NewGuid(), AssignmentId = assignment.AssignmentId, Version = Guid.NewGuid(), CriterionState = "pending",
            Values = JsonSerializer.Serialize(new ActivityResultValues(JsonSerializer.SerializeToElement(grade), [],
                [new(field, JsonSerializer.SerializeToElement(comment))]), options)
        };
        db.ActivityResults.AddRange(Result(old, 50, "Anterior"), Result(current, 85, "Permiso recibido"));
        await db.SaveChangesAsync();
        var source = new SqlActivityTrackingResultsSource(db, new ClosedGuard(), new AbsentEvidence());
        var service = Create(data, CacheFor(reference, "Ana", "owner-a"), new Query([old, current]), resultsSource: source);
        var actor = data.ActorId(UserRole.SuperAdmin);
        var filtered = await service.ListAsync(actor, UserRole.SuperAdmin, new ActivityTrackingRequest
        { IncludeRetired = true, ActivityState = "approved", Result = "85" }, default);
        var row = Assert.Single(filtered.Items);
        Assert.Equal(current.AssignmentId, row.AssignmentId);
        Assert.Equal("85", row.Result.Display);
        Assert.Equal("Permiso recibido", Assert.Single(row.SpecialFields.Items).Display);
        var previous = await service.ListAsync(actor, UserRole.SuperAdmin, new ActivityTrackingRequest
        { IncludeRetired = true, ActivityState = "failed", Result = "50" }, default);
        Assert.Equal(old.AssignmentId, Assert.Single(previous.Items).AssignmentId);
        Assert.Equal("Anterior", Assert.Single(previous.Items[0].SpecialFields.Items).Display);
        var byField = await service.ListAsync(actor, UserRole.SuperAdmin, new ActivityTrackingRequest
        { IncludeRetired = true, SpecialFields = "permiso recibido" }, default);
        Assert.Equal(current.AssignmentId, Assert.Single(byField.Items).AssignmentId);
    }

    private static ActivityTrackingService Create(StudentDirectoryServiceTests.FakeData data, StudentCacheServiceTests.Store cache, Query query,
        ICoordinationReferenceService? references = null, IActivityTrackingResultsSource? resultsSource = null)
    {
        var auth = new BusinessAuthorizationService(data, data, data, data);
        return new(data, new StudentCacheService(cache, TimeProvider.System, TimeSpan.FromHours(8), 100), auth,
            new BusinessBatchAuthorizationService(auth), query, resultsSource ?? new UnavailableActivityTrackingResultsSource(), references ?? new References());
    }
    private static StudentCacheServiceTests.Store CacheFor(StudentReference reference, string name, string owner)
    {
        var store = new StudentCacheServiceTests.Store();
        var now = DateTimeOffset.UtcNow;
        store.Profiles[reference.Id] = new(reference.Id, 0, reference.HubspotContactId)
        { FirstName = name, State = "Activo", CoordinatorId = owner, ContactState = StudentCacheComponentState.Available,
          DealState = StudentCacheComponentState.Available, ContactFetchedAtUtc = now, DealFetchedAtUtc = now };
        store.Owners[owner] = new() { OwnerId = owner, Name = "Coordinación", State = StudentCacheComponentState.Available, FetchedAtUtc = now };
        return store;
    }
    private static TrackingAssignment Assignment(Guid studentId, string name) => new(Guid.NewGuid(), studentId, false,
        "Curso", name, "[]", "{\"schemaVersion\":1,\"specialProperties\":[],\"modules\":[],\"localFields\":[]}", null, null, null);
    private sealed class Query(IReadOnlyList<TrackingAssignment> rows) : IActivityTrackingQuery
    {
        public int Calls { get; private set; }
        public Task<IReadOnlyList<TrackingAssignment>> ReadAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
        { Calls++; return Task.FromResult<IReadOnlyList<TrackingAssignment>>(rows.Where(row => ids.Contains(row.StudentId)).ToArray()); }
    }
    private sealed class References : ICoordinationReferenceService
    {
        public string Protect(Guid actorId, string ownerId) => actorId.ToString("N") + ":" + ownerId;
        public string? Unprotect(Guid actorId, string token) => token.StartsWith(actorId.ToString("N") + ":", StringComparison.Ordinal) ? token[33..] : null;
    }
    private sealed class Source(TrackingResults values) : IActivityTrackingResultsSource
    {
        public Task<TrackingResults> ReadAsync(IReadOnlyList<Guid> ids, IReadOnlyList<TrackingFieldKey> fields,
            CancellationToken cancellationToken) => Task.FromResult(values);
    }
    private sealed class FailingSource : IActivityTrackingResultsSource
    {
        public Task<TrackingResults> ReadAsync(IReadOnlyList<Guid> ids, IReadOnlyList<TrackingFieldKey> fields,
            CancellationToken cancellationToken) => throw new InvalidOperationException("Falla sintética");
    }
    private sealed class ClosedGuard : ISyncCapabilityStateReader
    {
        public Task<SyncCapabilityState> ReadLockedAsync(CancellationToken cancellationToken) =>
            Task.FromResult(SyncCapabilityState.ClosedWithoutConfirmations);
    }
    private sealed class AbsentEvidence : ISyncEvidenceReader
    {
        public Task<SyncEvidenceReadResult> ReadAsync(Guid assignmentId, CancellationToken cancellationToken) =>
            Task.FromResult(SyncEvidenceReadResult.AuthoritativeAbsent());
    }
}
