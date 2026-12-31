using System.Security.Claims;
using System.Net.Http.Headers;
using Hub.Api.Observability;
using Hub.Api.ActivityTypes;
using Hub.Api.ActivityTracking;
using Hub.Api.Reports;
using Hub.Api.Development;
using Hub.Api.Students;
using Hub.Api.Sync;
using Hub.Business.Sync;
using Hub.Business.ActivityTypes;
using Hub.Business.Activities;
using Hub.Business.ActivityTracking;
using Hub.Business.Reports;
using Hub.Business.Authorization;
using Hub.Business.Coverages;
using Hub.Business.Identity;
using Hub.Business.PasswordRecovery;
using Hub.Business.Users;
using Hub.Business.Students;
using Hub.Business.Routes;
using Hub.Business.RouteAssignments;
using Hub.Business.ActivityResults;
using Hub.Api.ActivityResults;
using Hub.Models.Identity;
using Hub.Models.Enums;
using Hub.Repositories.Identity;
using Hub.Repositories.ActivityTypes;
using Hub.Repositories.Activities;
using Hub.Repositories.ActivityTracking;
using Hub.Repositories.Reports;
using Hub.Repositories.Coverages;
using Hub.Repositories.Persistence;
using Hub.Repositories.Students;
using Hub.Repositories.Routes;
using Hub.Repositories.RouteAssignments;
using Hub.Repositories.ActivityResults;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();

builder.Services.AddDbContext<HubDbContext>((services, options) =>
{
    var connection = services.GetRequiredService<IConfiguration>().GetConnectionString("Hub");
    if (string.IsNullOrWhiteSpace(connection)) throw new InvalidOperationException("Falta configurar ConnectionStrings:Hub.");
    options.UseSqlServer(connection, sql => sql.MigrationsAssembly("Hub.Migrations"));
});
builder.Services.AddScoped<IUserAccountRepository, UserAccountRepository>();
builder.Services.AddScoped<ISecurityEventRepository, SecurityEventRepository>();
builder.Services.AddScoped<ITransactionalSecurityEventWriter, TransactionalSecurityEventWriter>();
builder.Services.AddScoped<ICoverageAuthorizationReader, CoverageAuthorizationReader>();
builder.Services.AddScoped<ICoverageRepository, CoverageRepository>();
builder.Services.AddScoped<ICoverageUnitOfWork, CoverageUnitOfWork>();
builder.Services.AddScoped<LocalDateProvider>();
builder.Services.AddScoped<ManageCoverageService>();
builder.Services.AddScoped<BusinessAuthorizationService>();
builder.Services.AddScoped<BusinessBatchAuthorizationService>();
builder.Services.AddScoped<IActivityTrackingQuery, SqlActivityTrackingQuery>();
builder.Services.AddScoped<IActivityTrackingResultsSource, SqlActivityTrackingResultsSource>();
builder.Services.AddScoped<IRouteProgressSource, SqlRouteProgressSource>();
builder.Services.AddScoped<ICoordinationReferenceService, CoordinationReferenceService>();
builder.Services.AddScoped<ActivityTrackingService>();
builder.Services.AddScoped<IActivityTrackingBulkService, ActivityTrackingBulkService>();
builder.Services.AddScoped<IActivityTrackingReportQuery, ActivityTrackingReportQuery>();
builder.Services.AddScoped<ReportAuthorization>();
builder.Services.AddScoped<IReportSessionValidator, ReportSessionValidator>();
builder.Services.AddScoped<IReportExportColumnAuthorization, ReportExportColumnAuthorization>();
builder.Services.AddScoped<ReportExportAuthorization>();
builder.Services.AddScoped<IReportExportDataSource, ReportExportDataSource>();
builder.Services.AddScoped<IReportWorkbookWriter, ReportWorkbookWriter>();
builder.Services.AddScoped<IReportExportService, ReportExportService>();
builder.Services.AddScoped<ActivityTrackingReportService>();
builder.Services.AddScoped<IIndividualAssignmentQuery, StudentActivityResultsReportQuery>();
builder.Services.AddScoped<IIndividualResultsSource, StudentActivityResultsValuesSource>();
builder.Services.AddScoped(services => new StudentRouteProgressReportService(
    services.GetRequiredService<IStudentDirectoryRepository>(), services.GetRequiredService<StudentCacheService>(),
    services.GetRequiredService<ReportAuthorization>(), services.GetRequiredService<IRouteProgressSource>(),
    services.GetRequiredService<ICoordinationReferenceService>(), services.GetRequiredService<IConfiguration>()["HubSpot:PipelineId"]));
builder.Services.AddScoped(services => new StudentActivityResultsReportService(
    services.GetRequiredService<IStudentDirectoryRepository>(), services.GetRequiredService<StudentCacheService>(),
    services.GetRequiredService<ReportAuthorization>(), services.GetRequiredService<IIndividualAssignmentQuery>(),
    services.GetRequiredService<IIndividualResultsSource>(), services.GetRequiredService<ICoordinationReferenceService>(),
    services.GetRequiredService<IConfiguration>()["HubSpot:PipelineId"]));
builder.Services.AddScoped<StudentRepository>();
builder.Services.AddScoped<IStudentIdentityRepository>(services => services.GetRequiredService<StudentRepository>());
builder.Services.AddScoped<IStudentIdentityLookup>(services => services.GetRequiredService<StudentRepository>());
builder.Services.AddScoped<IStudentDirectoryRepository>(services => services.GetRequiredService<StudentRepository>());
builder.Services.AddScoped<IStudentCacheRepository, StudentCacheRepository>();
builder.Services.AddScoped<IStudentOwnerAccountResolver, StudentOwnerAccountResolver>();
builder.Services.AddScoped<StudentBusinessAuthorizationContextResolver>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddOptions<StudentCacheOptions>().Bind(builder.Configuration.GetSection("StudentCache"))
    .Validate(options => options.IsValid(), "Configuración de caché inválida.").ValidateOnStart();
builder.Services.AddSingleton(services => new StudentCrmRateLimiter(services.GetRequiredService<TimeProvider>(),
    TimeSpan.FromMilliseconds(services.GetRequiredService<IOptions<StudentCacheOptions>>().Value.RequestSpacingMilliseconds)));
builder.Services.AddTransient<StudentCrmRateLimitHandler>();
builder.Services.AddScoped<SyncStudentIdentityService>();
builder.Services.AddScoped<IActivityTypeRepository, ActivityTypeRepository>();
builder.Services.AddScoped<CreateActivityTypeService>();
builder.Services.AddScoped<ActivityTypeQueryService>();
builder.Services.AddScoped<SynchronizeActivityTypesService>();
builder.Services.AddScoped<ActivityCatalogRepository>();
builder.Services.AddScoped<IActivityCatalogRepository>(services => services.GetRequiredService<ActivityCatalogRepository>());
builder.Services.AddScoped<IActivitySynchronizationStore>(services => services.GetRequiredService<ActivityCatalogRepository>());
builder.Services.AddScoped<IActivitySourceReader, ActivitySourceReader>();
builder.Services.AddScoped<SynchronizeActivitiesService>();
builder.Services.AddScoped<IRouteStore, RouteCreationRepository>();
builder.Services.AddScoped<CreateRouteService>();
builder.Services.AddScoped<RouteQueryService>();
builder.Services.AddScoped<RouteStatusService>();
builder.Services.AddScoped<CopyRouteVersionService>();
builder.Services.AddScoped<IRouteAssignmentVersionSource, RouteVersionSource>();
builder.Services.AddScoped<IRouteAssignmentCatalogSource, AssignmentCatalogSource>();
builder.Services.AddScoped<IRouteVersionLock, SqlRouteVersionLock>();
builder.Services.AddScoped<IExistingActivityAssignmentSource, ExistingActivityAssignmentSource>();
builder.Services.AddScoped<IRouteAssignmentRepository, RouteAssignmentRepository>();
builder.Services.AddScoped<IRoutePreviewRepository, RoutePreviewRepository>();
builder.Services.AddScoped<IRouteAssignmentOperationRepository, RouteAssignmentOperationRepository>();
builder.Services.AddScoped<IBatchRouteOperationStarter, SqlBatchRouteOperationStarter>();
builder.Services.AddScoped<IBatchRouteAssignmentProcessor, SqlBatchRouteAssignmentProcessor>();
builder.Services.AddScoped<BatchRouteAssignmentService>();
builder.Services.AddScoped<IRouteAssignmentOperationQuery, SqlRouteAssignmentOperationQuery>();
builder.Services.AddScoped<IRouteAssignmentConfirmationGateway, RouteAssignmentConfirmationGateway>();
builder.Services.AddScoped<IRouteAssignmentMutationAuthorizer, SqlRouteAssignmentMutationAuthorizer>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IResultSessionContext, HttpResultSessionContext>();
builder.Services.AddScoped<IActivityResultSessionValidator, SqlActivityResultSessionValidator>();
builder.Services.AddScoped<ISyncCapabilityStateReader, SqlSyncCapabilityStateReader>();
builder.Services.AddScoped<ISyncEvidenceReader, SyncEvidenceReader>();
builder.Services.AddScoped<ActivitySendDestinationResolver>();
builder.Services.AddScoped<ActivitySendPrincipalSourceResolver>();
builder.Services.AddScoped<IActivitySendMappingApproval, ConfiguredActivitySendMappingApproval>();
builder.Services.AddScoped<IActivitySendRequestStore, ActivitySendRequestStore>();
builder.Services.AddScoped<IActivitySendAvailability, ActivitySendAvailability>();
builder.Services.AddScoped<SendRequestService>();
builder.Services.AddScoped<IActivitySendRequestService>(services => services.GetRequiredService<SendRequestService>());
builder.Services.AddScoped<IActivityResultRepository, ActivityResultRepository>();
builder.Services.AddScoped<IActivityResultMutationAuthorizer, ActivityResultMutationAuthorizer>();
builder.Services.AddScoped<IBulkActivityResultMutationAuthorizer, ActivityResultMutationAuthorizer>();
builder.Services.AddScoped<GradeHistoryAuthorization>();
builder.Services.AddScoped<IGradeHistoryQuery, GradeHistoryQuery>();
builder.Services.AddScoped<IStudentActivityAssignmentQuery, StudentActivityAssignmentQuery>();
builder.Services.AddScoped<IActivityResultQuery, ActivityResultQuery>();
builder.Services.AddScoped<IManualRouteLinkRepository, ManualRouteLinkRepository>();
builder.Services.AddScoped<ManualRouteLinkService>();
builder.Services.AddScoped<ManualRouteLinkCandidatePolicy>();
builder.Services.AddScoped<IManualRouteLinkCandidatesQuery, SqlManualRouteLinkCandidatesQuery>();
builder.Services.AddScoped<IStudentRouteQuery, SqlStudentRouteQuery>();
builder.Services.AddScoped<IStudentActivityAssignmentsQuery, SqlStudentActivityAssignmentsQuery>();
builder.Services.AddScoped<IActivityRetirementAssignmentLookup, SqlActivityRetirementAssignmentLookup>();
builder.Services.AddScoped<IActivityRetirementExecutor, SqlActivityRetirementExecutor>();
builder.Services.AddScoped<ActivityAssignmentRetirementGateway>();
builder.Services.AddScoped(services => new RouteSelectionSource(
    services.GetRequiredService<IStudentDirectoryRepository>(), services.GetRequiredService<StudentCacheService>(),
    services.GetRequiredService<BusinessAuthorizationService>()));
builder.Services.AddScoped<IRouteSelectionSource>(services => services.GetRequiredService<RouteSelectionSource>());
builder.Services.AddScoped<IRouteSelectionStore, RouteAssignmentSelectionRepository>();
builder.Services.AddScoped<RouteAssignmentSelectionService>();
builder.Services.AddScoped(services => new RouteAssignmentReviewService(
    services.GetRequiredService<IRouteSelectionStore>(), services.GetRequiredService<IRoutePreviewRepository>(),
    services.GetRequiredService<IRouteStore>(), services.GetRequiredService<IRouteAssignmentVersionSource>(),
    services.GetRequiredService<IRouteAssignmentCatalogSource>(), services.GetRequiredService<IExistingActivityAssignmentSource>(),
    services.GetRequiredService<IActivityCatalogRepository>(), services.GetServices<IAssignmentBusinessContextSource>(),
    services.GetRequiredService<IStudentRouteQuery>(), services.GetRequiredService<IStudentDirectoryRepository>(),
    services.GetRequiredService<StudentCacheService>(), services.GetRequiredService<IRouteAssignmentPreviewAuthorizer>(),
    services.GetRequiredService<BusinessAuthorizationService>(), services.GetRequiredService<RouteMatchingService>(),
    services.GetRequiredService<IClock>()));
builder.Services.AddScoped<IRouteAssignmentPreviewAuthorizer, RouteAssignmentPreviewAuthorizer>();
builder.Services.AddScoped<IAssignmentOwnerLookup, AssignmentOwnerLookup>();
builder.Services.AddScoped(services => new AssignmentBusinessContextSource(
    services.GetRequiredService<IStudentDirectoryRepository>(), services.GetRequiredService<StudentCacheService>(),
    services.GetRequiredService<IAssignmentOwnerLookup>(),
    services.GetRequiredService<BusinessAuthorizationService>()));
builder.Services.AddScoped<IAssignmentBusinessContextSource>(services => services.GetRequiredService<AssignmentBusinessContextSource>());
builder.Services.AddScoped<IRouteAssignmentConfirmationExecutor, SqlRouteAssignmentConfirmationExecutor>();
builder.Services.AddScoped<RouteMatchingService>();
builder.Services.AddScoped<RouteConfirmationValidator>();
builder.Services.AddScoped<RouteConfirmationPlanBuilder>();
builder.Services.AddScoped<ActivityAssignmentSnapshotFactory>();
// RUT-04 comparte las filas y snapshots de rutas, con revisión en memoria y scope independiente por negocio.
builder.Services.AddScoped<Hub.Business.DirectActivityAssignments.DirectActivityAssignmentPlanner>();
builder.Services.AddScoped<Hub.Business.DirectActivityAssignments.IDirectActivityAssignmentCatalog, Hub.Repositories.DirectActivityAssignments.DirectActivityAssignmentCatalogQuery>();
builder.Services.AddScoped<Hub.Business.DirectActivityAssignments.IDirectActivityAssignmentSessionContext, Hub.Api.Identity.HttpDirectActivityAssignmentSessionContext>();
builder.Services.AddScoped<Hub.Business.DirectActivityAssignments.IDirectActivityAssignmentSessionValidator, Hub.Repositories.DirectActivityAssignments.DirectActivityAssignmentSessionValidator>();
builder.Services.AddScoped<Hub.Repositories.DirectActivityAssignments.DirectActivityAssignmentMutationAuthorizer>();
builder.Services.AddScoped<Hub.Repositories.DirectActivityAssignments.DirectActivityAssignmentLocks>();
builder.Services.AddScoped<Hub.Repositories.DirectActivityAssignments.DirectActivityAssignmentStateReader>();
builder.Services.AddScoped<Hub.Business.DirectActivityAssignments.IDirectActivityAssignmentStateReader>(services => services.GetRequiredService<Hub.Repositories.DirectActivityAssignments.DirectActivityAssignmentStateReader>());
builder.Services.AddScoped<Hub.Repositories.DirectActivityAssignments.DirectActivityAssignmentWriter>();
builder.Services.AddScoped<Hub.Business.DirectActivityAssignments.IDirectActivityAssignmentWriter, Hub.Api.Identity.ScopedDirectActivityAssignmentWriter>();
builder.Services.AddScoped<Hub.Business.DirectActivityAssignments.DirectActivityAssignmentReviewService>();
builder.Services.AddScoped<Hub.Business.DirectActivityAssignments.DirectActivityAssignmentService>();
builder.Services.AddScoped<Hub.Business.DirectActivityAssignments.DirectActivityAssignmentBatchService>();
builder.Services.AddScoped<IRouteVersionEditor, RouteCreationRepository>();
builder.Services.AddScoped<RouteVersionEditingService>();
builder.Services.AddHttpClient("HubSpotActivityProperties", (services, client) =>
{
    client.BaseAddress = new Uri("https://api.hubapi.com/");
    var serviceKey = services.GetRequiredService<IConfiguration>()["HubSpot:ServiceKey"];
    if (!string.IsNullOrWhiteSpace(serviceKey)) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", serviceKey);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
builder.Services.AddScoped<IActivityTypePropertyReader>(services => new HubSpotPropertyClient(
    services.GetRequiredService<IHttpClientFactory>().CreateClient("HubSpotActivityProperties")));
builder.Services.AddHttpClient("HubSpotProfiles", (services, client) =>
{
    client.BaseAddress = new Uri("https://api.hubapi.com/");
    client.Timeout = TimeSpan.FromSeconds(services.GetRequiredService<IOptions<StudentCacheOptions>>().Value.RequestTimeoutSeconds);
    var serviceKey = services.GetRequiredService<IConfiguration>()["HubSpot:ServiceKey"];
    if (!string.IsNullOrWhiteSpace(serviceKey)) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", serviceKey);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .AddHttpMessageHandler<StudentCrmRateLimitHandler>().RemoveAllLoggers();
builder.Services.AddHttpClient("HubSpotSync", (services, client) =>
{
    client.BaseAddress = new Uri("https://api.hubapi.com/");
    var serviceKey = services.GetRequiredService<IConfiguration>()["HubSpot:ServiceKey"];
    if (!string.IsNullOrWhiteSpace(serviceKey)) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", serviceKey);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
builder.Services.AddHttpClient("HubSpotResultWrite", (services, client) =>
{
    client.BaseAddress = new Uri("https://api.hubapi.com/");
    var serviceKey = services.GetRequiredService<IConfiguration>()["HubSpot:ServiceKey"];
    if (!string.IsNullOrWhiteSpace(serviceKey)) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", serviceKey);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
builder.Services.AddScoped(services => new HubSpotResultWriter(
    services.GetRequiredService<IHttpClientFactory>().CreateClient("HubSpotResultWrite"),
    services.GetRequiredService<IConfiguration>()["HubSpot:PipelineId"],
    services.GetRequiredService<IActivityTypePropertyReader>()));
builder.Services.AddScoped<IHubSpotResultWriter>(services => services.GetRequiredService<HubSpotResultWriter>());
builder.Services.AddScoped<SqlActivitySendDispatchStore>();
builder.Services.AddScoped<IActivitySendDispatchStore>(services => services.GetRequiredService<SqlActivitySendDispatchStore>());
builder.Services.AddScoped<ActivitySendProcessor>();
builder.Services.AddScoped(services => new HubSpotProfileClient(
    services.GetRequiredService<IHttpClientFactory>().CreateClient("HubSpotProfiles"),
    pipelineId: services.GetRequiredService<IConfiguration>()["HubSpot:PipelineId"]));
builder.Services.AddScoped<IStudentCrmBatchReader>(services => services.GetRequiredService<HubSpotProfileClient>());
builder.Services.AddScoped<HubSpotOwnerLookupClient>(services => new HubSpotOwnerLookupClient(
    services.GetRequiredService<IHttpClientFactory>().CreateClient("HubSpotProfiles")));
builder.Services.AddScoped<IStudentCrmOwnerReader>(services => services.GetRequiredService<HubSpotOwnerLookupClient>());
builder.Services.AddScoped(services =>
{
    var options = services.GetRequiredService<IOptions<StudentCacheOptions>>().Value;
    return new StudentCacheService(services.GetRequiredService<IStudentCacheRepository>(), services.GetRequiredService<TimeProvider>(),
        TimeSpan.FromHours(options.IntervalHours), options.QueueCapacity);
});
builder.Services.AddScoped(services => new StudentCacheRefreshEngine(services.GetRequiredService<IStudentCacheRepository>(),
    services.GetRequiredService<IStudentCrmBatchReader>(), services.GetRequiredService<IStudentCrmOwnerReader>(),
    services.GetRequiredService<TimeProvider>(), services.GetRequiredService<IConfiguration>()["HubSpot:PipelineId"] ?? ""));
builder.Services.AddScoped(services => new StudentCacheWorkRunner(services.GetRequiredService<IStudentCacheRepository>(),
    services.GetRequiredService<IStudentDirectoryRepository>(), services.GetRequiredService<StudentCacheRefreshEngine>(),
    services.GetRequiredService<IStudentCrmOwnerReader>(), services.GetRequiredService<TimeProvider>(),
    services.GetRequiredService<IOptions<StudentCacheOptions>>().Value.BatchSize));
builder.Services.AddScoped<IStudentDirectoryService, CachedStudentDirectoryService>();
builder.Services.AddScoped(services =>
{
    var options = services.GetRequiredService<IOptions<StudentCacheOptions>>().Value;
    return new StudentDirectProfileReadService(services.GetRequiredService<IUserAccountRepository>(),
        services.GetRequiredService<IStudentDirectoryRepository>(), services.GetRequiredService<IStudentCacheRepository>(),
        services.GetRequiredService<StudentCacheRefreshEngine>(), services.GetRequiredService<IStudentDirectoryService>(),
        services.GetRequiredService<StudentCrmRateLimiter>(), TimeSpan.FromSeconds(options.LeaseSeconds), TimeSpan.FromSeconds(options.DirectReadTimeoutSeconds));
});
builder.Services.AddHostedService<StudentCacheProcessor>();
builder.Services.AddHostedService<ActivitySendWorker>();
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddSingleton<ILocalPreviewProcess, LocalHubSpotPreview>();
    builder.Services.AddSingleton<LocalPreviewRunner>();
    builder.Services.AddSingleton<ILocalSyncBatchProcess, HubSpotSyncSource>();
    builder.Services.AddSingleton<LocalStudentSyncCoordinator>();
}
builder.Services.AddScoped<UserSessionRepository>();
builder.Services.AddScoped<IUserSessionRepository>(services => services.GetRequiredService<UserSessionRepository>());
builder.Services.AddScoped<ISessionRevoker>(services => services.GetRequiredService<UserSessionRepository>());
builder.Services.AddScoped<IIdentityUnitOfWork, IdentityUnitOfWork>();
builder.Services.AddScoped<IPasswordHasher<UserAccount>, PasswordHasher<UserAccount>>();
builder.Services.AddScoped<IPasswordCredentialService, PasswordCredentialService>();
builder.Services.AddSingleton<IClock, SystemClock>();
builder.Services.AddScoped<ISecurityEventSink, SecurityEventSink>();
builder.Services.AddScoped<LoginService>();
builder.Services.AddScoped<CreateTemporaryUserService>();
builder.Services.AddScoped<EditUserRoleService>();
builder.Services.AddScoped<SetCrossPortfolioEditService>();
builder.Services.AddScoped<DeactivateUserService>();
builder.Services.AddScoped<ReactivateTemporaryUserService>();
builder.Services.AddScoped<IPasswordLinkService, DeferredPasswordLinkService>();
builder.Services.AddScoped<ChangePasswordService>();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
{
    options.Cookie.Name = "__Host-HubSession";
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.Path = "/";
    options.SlidingExpiration = false;
    options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
    options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
    options.Events.OnValidatePrincipal = async context =>
    {
        var principal = context.Principal;
        if (!Guid.TryParse(principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var accountId)
            || !Guid.TryParse(principal.FindFirstValue("sid"), out var sessionId))
        {
            context.RejectPrincipal();
            return;
        }
        var session = await context.HttpContext.RequestServices.GetRequiredService<IUserSessionRepository>().FindByIdAsync(sessionId, context.HttpContext.RequestAborted);
        var account = await context.HttpContext.RequestServices.GetRequiredService<IUserAccountRepository>().FindByIdAsync(accountId, context.HttpContext.RequestAborted);
        var now = context.HttpContext.RequestServices.GetRequiredService<IClock>().UtcNow;
        if (session is null || session.UserId != accountId || session.RevokedAtUtc is not null || session.ExpiresAtUtc <= now
            || account is null || !account.CanSignIn() || principal.FindFirstValue(ClaimTypes.Role) != account.Role.ToString())
        {
            context.RejectPrincipal();
            return;
        }
        context.HttpContext.Items["MustChangePassword"] = account.MustChangePassword;
        context.HttpContext.Items["AuthenticatedEmail"] = account.Email;
    };
});
builder.Services.AddAuthorization();

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
if (allowedOrigins.Length > 0)
{
    builder.Services.AddCors(options =>
    {
        options.AddDefaultPolicy(policy => policy
            .WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials());
    });
}

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseHttpsRedirection();

if (allowedOrigins.Length > 0)
{
    app.UseCors();
}

// Las operaciones mutables admiten únicamente orígenes del frontend configurados.
app.Use(async (context, next) =>
{
    if (HttpMethods.IsPost(context.Request.Method) || HttpMethods.IsPut(context.Request.Method)
        || HttpMethods.IsPatch(context.Request.Method) || HttpMethods.IsDelete(context.Request.Method))
    {
        var origin = context.Request.Headers.Origin.ToString();
        if (string.IsNullOrWhiteSpace(origin) || !allowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
    }
    await next();
});

app.UseAuthentication();
app.Use(async (context, next) =>
{
    if (context.User.Identity?.IsAuthenticated == true && context.Items["MustChangePassword"] is true)
    {
        var path = context.Request.Path;
        var allowed = path.Equals("/api/v1/auth/password-changes", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/api/v1/auth/session", StringComparison.OrdinalIgnoreCase);
        if (!allowed)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
    }
    await next();
});
app.UseAuthorization();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "Hub API v1"));
    app.MapPost("/api/v1/development/hubspot-preview", async (HttpContext context, LocalPreviewRunner runner) =>
    {
        if (!LocalPreviewAccess.IsAllowed(true, context.Connection.RemoteIpAddress, context.Request.Host.Host,
                context.Request.Headers.Origin.ToString(), context.Request.Headers["X-Hub-Local-Preview"].ToString(), allowedOrigins))
            return Results.Forbid();
        return await LocalPreviewEndpoint.HandleAsync(runner, context);
    }).RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireRole(nameof(UserRole.SuperAdmin)));

    app.MapPost("/api/v1/student-synchronizations", async (HttpContext context, LocalStudentSyncCoordinator coordinator) =>
    {
        if (!Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId)) return Results.Unauthorized();
        var result = await coordinator.StartAsync(actorId, context.RequestAborted);
        return result.Status switch
        {
            LocalStartStatus.Started => Results.Accepted($"/api/v1/student-synchronizations/{result.ExecutionId}",
                new { executionId = result.ExecutionId, status = "running" }),
            LocalStartStatus.AlreadyRunning => Results.Problem(statusCode: 409, title: "Ya hay una sincronización en curso."),
            _ => Results.Problem(statusCode: 503, title: "La sincronización no está disponible.")
        };
    }).RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireRole(nameof(UserRole.SuperAdmin)));

    app.MapGet("/api/v1/student-synchronizations/latest", async (HttpContext context, LocalStudentSyncCoordinator coordinator) =>
    {
        try
        {
            var run = await coordinator.GetLatestAsync(context.RequestAborted);
            return run is null ? Results.NoContent() : Results.Ok(run);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { throw; }
        catch (Exception) { return Results.Problem(statusCode: 503, title: "La sincronización no está disponible."); }
    }).RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireRole(nameof(UserRole.SuperAdmin)));

    app.MapGet("/api/v1/student-synchronizations/{id:guid}", async (Guid id, HttpContext context, LocalStudentSyncCoordinator coordinator) =>
    {
        try
        {
            var run = await coordinator.GetAsync(id, context.RequestAborted);
            return run is null ? Results.NotFound() : Results.Ok(run);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { throw; }
        catch (Exception) { return Results.Problem(statusCode: 503, title: "La sincronización no está disponible."); }
    }).RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireRole(nameof(UserRole.SuperAdmin)));
}

app.MapControllers();
app.Run();

public partial class Program
{
}
