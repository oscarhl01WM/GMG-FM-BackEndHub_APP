using Hub.Models.Identity;
using Hub.Models.ActivityTypes;
using Hub.Models.Activities;
using Hub.Models.Coverages;
using Hub.Models.Students;
using Hub.Models.Routes;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.Persistence;

public sealed class HubDbContext(DbContextOptions<HubDbContext> options) : DbContext(options)
{
    public DbSet<UserAccount> Accounts => Set<UserAccount>();
    public DbSet<UserSession> Sessions => Set<UserSession>();
    public DbSet<SecurityEvent> SecurityEvents => Set<SecurityEvent>();
    public DbSet<Coverage> Coverages => Set<Coverage>();
    public DbSet<CoverageChange> CoverageChanges => Set<CoverageChange>();
    public DbSet<StudentRecord> Students => Set<StudentRecord>();
    public DbSet<StudentCrmCacheRecord> StudentCrmCache => Set<StudentCrmCacheRecord>();
    public DbSet<StudentCrmOwnerCacheRecord> StudentCrmOwners => Set<StudentCrmOwnerCacheRecord>();
    public DbSet<StudentCrmOwnerLookupRecord> StudentCrmOwnerLookups => Set<StudentCrmOwnerLookupRecord>();
    public DbSet<StudentCacheRefreshRequest> StudentCacheRefreshRequests => Set<StudentCacheRefreshRequest>();
    public DbSet<StudentCacheLease> StudentCacheLeases => Set<StudentCacheLease>();
    public DbSet<StudentCacheSchedule> StudentCacheSchedules => Set<StudentCacheSchedule>();
    public DbSet<StudentSyncRun> StudentSyncRuns => Set<StudentSyncRun>();
    public DbSet<ActivityType> ActivityTypes => Set<ActivityType>();
    public DbSet<CatalogActivity> CatalogActivities => Set<CatalogActivity>();
    public DbSet<RemotePropertyReservation> RemotePropertyReservations => Set<RemotePropertyReservation>();
    public DbSet<Route> Routes => Set<Route>();
    public DbSet<RouteVersion> RouteVersions => Set<RouteVersion>();
    public DbSet<RouteVersionActivity> RouteVersionActivities => Set<RouteVersionActivity>();
    public DbSet<RouteVersionRequirement> RouteVersionRequirements => Set<RouteVersionRequirement>();
    public DbSet<RouteNameReservation> RouteNameReservations => Set<RouteNameReservation>();
    public DbSet<RouteAssignmentRow> RouteAssignments => Set<RouteAssignmentRow>();
    public DbSet<ActivityAssignmentRow> ActivityAssignments => Set<ActivityAssignmentRow>();
    public DbSet<RouteUnitLinkRow> RouteUnitLinks => Set<RouteUnitLinkRow>();
    public DbSet<ActivityRetirementRecordRow> ActivityRetirementRecords => Set<ActivityRetirementRecordRow>();
    public DbSet<RouteActivityExclusionRow> RouteActivityExclusions => Set<RouteActivityExclusionRow>();
    public DbSet<RoutePreviewRow> RoutePreviews => Set<RoutePreviewRow>();
    public DbSet<RoutePreviewBusinessRow> RoutePreviewBusinesses => Set<RoutePreviewBusinessRow>();
    public DbSet<RouteAssignmentOperationRow> RouteAssignmentOperations => Set<RouteAssignmentOperationRow>();
    public DbSet<RouteAssignmentOperationItemRow> RouteAssignmentOperationItems => Set<RouteAssignmentOperationItemRow>();
    public DbSet<RouteSelectionRow> RouteSelections => Set<RouteSelectionRow>();

    public DbSet<SyncCapabilityStateRow> SyncCapabilityStates => Set<SyncCapabilityStateRow>();
    public DbSet<ActivityResultRow> ActivityResults => Set<ActivityResultRow>();
    public DbSet<ActivityResultRevisionRow> ActivityResultRevisions => Set<ActivityResultRevisionRow>();
    public DbSet<ActivitySendRequestRow> ActivitySendRequests => Set<ActivitySendRequestRow>();
    public DbSet<ActivitySendAssignmentBarrierRow> ActivitySendAssignmentBarriers => Set<ActivitySendAssignmentBarrierRow>();
    public DbSet<ActivitySendResourceBarrierRow> ActivitySendResourceBarriers => Set<ActivitySendResourceBarrierRow>();
    public DbSet<ActivitySendEvidenceRow> ActivitySendEvidence => Set<ActivitySendEvidenceRow>();

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EnsureResultRevisionsAreImmutable();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        EnsureResultRevisionsAreImmutable();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void EnsureResultRevisionsAreImmutable()
    {
        if (ChangeTracker.Entries<ActivityResultRevisionRow>().Any(entry => entry.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("Las revisiones de resultados son inmutables.");
        if (ChangeTracker.Entries<ActivitySendEvidenceRow>().Any(entry => entry.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("La evidencia de envío es inmutable.");
    }
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var send = modelBuilder.Entity<ActivitySendRequestRow>();
        send.ToTable("ACTIVITY_SEND_REQUEST", table =>
        {
            table.HasCheckConstraint("CK_ACTIVITY_SEND_REQUEST_State", "[State] IN ('queued','dispatching','confirmed','already_present','failed_not_applied','unknown','cancelled')");
            table.HasCheckConstraint("CK_ACTIVITY_SEND_REQUEST_Fields_Json", "ISJSON([FrozenFields]) = 1");
            table.HasCheckConstraint("CK_ACTIVITY_SEND_REQUEST_Fingerprint", "DATALENGTH([RequestFingerprint]) = 32");
        });
        send.HasKey(x => x.OperationId);
        send.HasAlternateKey(x => new { x.OperationId, x.AssignmentId });
        send.HasAlternateKey(x => new { x.OperationId, x.AssignmentId, x.ResultVersion });
        send.Property(x => x.OperationId).ValueGeneratedNever();
        send.Property(x => x.BusinessCrmId).HasMaxLength(450).IsRequired();
        send.Property(x => x.FrozenFields).IsRequired();
        send.Property(x => x.RequestFingerprint).HasMaxLength(32).IsRequired();
        send.Property(x => x.State).HasMaxLength(24).IsRequired();
        send.Property(x => x.FailureCode).HasMaxLength(64);
        send.Property(x => x.Version).IsRowVersion();
        send.HasIndex(x => new { x.AssignmentId, x.AcceptedAtUtc });
        send.HasOne<ActivityAssignmentRow>().WithMany().HasForeignKey(x => x.AssignmentId).OnDelete(DeleteBehavior.Restrict);
        send.HasOne<StudentRecord>().WithMany().HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Restrict);
        send.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.Restrict);

        var assignmentBarrier = modelBuilder.Entity<ActivitySendAssignmentBarrierRow>();
        assignmentBarrier.ToTable("ACTIVITY_SEND_ASSIGNMENT_BARRIER");
        assignmentBarrier.HasKey(x => x.AssignmentId);
        assignmentBarrier.Property(x => x.AssignmentId).ValueGeneratedNever();
        assignmentBarrier.HasIndex(x => x.OperationId).IsUnique();
        assignmentBarrier.HasOne<ActivitySendRequestRow>().WithMany().HasForeignKey(x => new { x.OperationId, x.AssignmentId })
            .HasPrincipalKey(x => new { x.OperationId, x.AssignmentId }).OnDelete(DeleteBehavior.Restrict);

        var resourceBarrier = modelBuilder.Entity<ActivitySendResourceBarrierRow>();
        resourceBarrier.ToTable("ACTIVITY_SEND_RESOURCE_BARRIER", table =>
            table.HasCheckConstraint("CK_ACTIVITY_SEND_RESOURCE_BARRIER_Key", "DATALENGTH([ResourceKey]) = 32"));
        resourceBarrier.HasKey(x => x.ResourceKey);
        resourceBarrier.Property(x => x.ResourceKey).HasMaxLength(32).ValueGeneratedNever();
        resourceBarrier.HasIndex(x => x.OperationId);
        resourceBarrier.HasOne<ActivitySendRequestRow>().WithMany().HasForeignKey(x => x.OperationId).OnDelete(DeleteBehavior.Restrict);

        var sendEvidence = modelBuilder.Entity<ActivitySendEvidenceRow>();
        sendEvidence.ToTable("ACTIVITY_SEND_EVIDENCE", table =>
        {
            table.HasCheckConstraint("CK_ACTIVITY_SEND_EVIDENCE_Kind", "[Kind] IN ('confirmed','already_present')");
            table.HasCheckConstraint("CK_ACTIVITY_SEND_EVIDENCE_Fields_Json", "ISJSON([FieldIdsJson]) = 1");
        });
        sendEvidence.HasKey(x => x.OperationId);
        sendEvidence.Property(x => x.OperationId).ValueGeneratedNever();
        sendEvidence.Property(x => x.Kind).HasMaxLength(24).IsRequired();
        sendEvidence.Property(x => x.FieldIdsJson).IsRequired();
        sendEvidence.HasIndex(x => new { x.AssignmentId, x.RecordedAtUtc });
        sendEvidence.HasOne<ActivitySendRequestRow>().WithMany().HasForeignKey(x => new { x.OperationId, x.AssignmentId, x.ResultVersion })
            .HasPrincipalKey(x => new { x.OperationId, x.AssignmentId, x.ResultVersion }).OnDelete(DeleteBehavior.Restrict);
        var syncCapability = modelBuilder.Entity<SyncCapabilityStateRow>();
        syncCapability.ToTable("ACTIVITY_SYNC_CAPABILITY", table =>
        {
            table.HasCheckConstraint("CK_ACTIVITY_SYNC_CAPABILITY_Singleton", "[Id] = 1");
            table.HasCheckConstraint("CK_ACTIVITY_SYNC_CAPABILITY_State", "[State] IN (0, 1, 2, 3)");
        });
        syncCapability.HasKey(x => x.Id);
        syncCapability.Property(x => x.Id).ValueGeneratedNever();
        var activityResult = modelBuilder.Entity<ActivityResultRow>();
        activityResult.ToTable("ACTIVITY_RESULT", table =>
        {
            table.HasCheckConstraint("CK_ACTIVITY_RESULT_Values_Json", "ISJSON([Values]) = 1");
            table.HasCheckConstraint("CK_ACTIVITY_RESULT_CriterionState", "[CriterionState] IN ('pending', 'in_progress', 'failed', 'passed')");
        });
        activityResult.HasKey(x => x.Id);
        activityResult.HasIndex(x => x.AssignmentId).IsUnique();
        activityResult.Property(x => x.Version).IsConcurrencyToken();
        activityResult.Property(x => x.Values).IsRequired();
        activityResult.Property(x => x.CriterionState).HasMaxLength(16).IsRequired();
        activityResult.HasOne<ActivityAssignmentRow>().WithMany().HasForeignKey(x => x.AssignmentId).OnDelete(DeleteBehavior.Restrict);

        var activityResultRevision = modelBuilder.Entity<ActivityResultRevisionRow>();
        activityResultRevision.ToTable("ACTIVITY_RESULT_REVISION", table =>
            table.HasCheckConstraint("CK_ACTIVITY_RESULT_REVISION_Values_Json", "ISJSON([Values]) = 1"));
        activityResultRevision.HasKey(x => x.Id);
        activityResultRevision.Property(x => x.Values).IsRequired();
        activityResultRevision.HasIndex(x => new { x.ResultId, x.CreatedAtUtc, x.Id });
        activityResultRevision.HasOne<ActivityResultRow>().WithMany().HasForeignKey(x => x.ResultId).OnDelete(DeleteBehavior.Restrict);
        activityResultRevision.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.Restrict);
        var selection = modelBuilder.Entity<RouteSelectionRow>();
        selection.ToTable("ROUTE_ASSIGNMENT_SELECTION", table =>
        {
            table.HasCheckConstraint("CK_ROUTE_SELECTION_Manual_Json", "ISJSON([ManualJson]) = 1");
            table.HasCheckConstraint("CK_ROUTE_SELECTION_Filtered_Json", "ISJSON([FilteredJson]) = 1");
            table.HasCheckConstraint("CK_ROUTE_SELECTION_Excluded_Json", "ISJSON([ExcludedJson]) = 1");
        });
        selection.HasKey(x => x.Id);
        selection.HasIndex(x => new { x.ActorId, x.Id });
        selection.Property(x => x.Revision).IsConcurrencyToken();
        selection.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.Restrict);

        var route = modelBuilder.Entity<Route>();
        route.ToTable("ROUTE");
        route.HasKey(x => x.Id);
        route.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);

        var routeVersion = modelBuilder.Entity<RouteVersion>();
        routeVersion.ToTable("ROUTE_VERSION", table => table.HasCheckConstraint("CK_ROUTE_VERSION_Number", "[VersionNumber] > 0"));
        routeVersion.HasKey(x => x.Id);
        routeVersion.HasAlternateKey(x => new { x.RouteId, x.Id });
        routeVersion.Property(x => x.Name).IsRequired();
        routeVersion.Property(x => x.Version).IsRowVersion();
        routeVersion.HasIndex(x => new { x.RouteId, x.VersionNumber }).IsUnique();
        routeVersion.HasOne<Route>().WithMany().HasForeignKey(x => x.RouteId).OnDelete(DeleteBehavior.Restrict);
        routeVersion.HasOne<RouteVersion>().WithMany().HasForeignKey(x => new { x.RouteId, x.BasedOnVersionId })
            .HasPrincipalKey(x => new { x.RouteId, Id = (Guid?)x.Id }).OnDelete(DeleteBehavior.Restrict);
        routeVersion.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);

        var routeActivity = modelBuilder.Entity<RouteVersionActivity>();
        routeActivity.ToTable("ROUTE_VERSION_ACTIVITY", table => table.HasCheckConstraint("CK_ROUTE_VERSION_ACTIVITY_Position", "[Position] > 0"));
        routeActivity.HasKey(x => x.Id);
        routeActivity.HasAlternateKey(x => new { x.Id, x.RouteVersionId, x.ActivityId });
        routeActivity.HasOne<RouteVersion>().WithMany().HasForeignKey(x => x.RouteVersionId).OnDelete(DeleteBehavior.Restrict);
        routeActivity.HasOne<CatalogActivity>().WithMany().HasForeignKey(x => x.ActivityId).OnDelete(DeleteBehavior.Restrict);
        routeActivity.HasIndex(x => new { x.RouteVersionId, x.Position }).IsUnique();

        var routeRequirement = modelBuilder.Entity<RouteVersionRequirement>();
        routeRequirement.ToTable("ROUTE_VERSION_REQUIREMENT", table => table.HasCheckConstraint("CK_ROUTE_VERSION_REQUIREMENT_Position", "[Position] > 0"));
        routeRequirement.HasKey(x => x.Id);
        routeRequirement.HasAlternateKey(x => new { x.Id, x.RouteVersionId, x.ActivityTypeId });
        routeRequirement.HasOne<RouteVersion>().WithMany().HasForeignKey(x => x.RouteVersionId).OnDelete(DeleteBehavior.Restrict);
        routeRequirement.HasOne<ActivityType>().WithMany().HasForeignKey(x => x.ActivityTypeId).OnDelete(DeleteBehavior.Restrict);
        routeRequirement.HasIndex(x => new { x.RouteVersionId, x.Position }).IsUnique();

        var routeName = modelBuilder.Entity<RouteNameReservation>();
        routeName.ToTable("ROUTE_NAME_RESERVATION");
        routeName.HasKey(x => x.Id);
        routeName.Property(x => x.ComparisonKey).IsRequired();
        routeName.Property(x => x.KeyHash).HasColumnType("binary(32)").IsRequired();
        routeName.HasIndex(x => x.KeyHash);
        routeName.HasOne<Route>().WithMany().HasForeignKey(x => x.RouteId).OnDelete(DeleteBehavior.Restrict);

        var activityType = modelBuilder.Entity<ActivityType>();
        activityType.ToTable("ACTIVITY_TYPE", table =>
            {
            table.HasCheckConstraint("CK_ACTIVITY_TYPE_TypeTemplate_Json", "ISJSON([TypeTemplate]) = 1");
            table.HasCheckConstraint("CK_ACTIVITY_TYPE_DefaultCriteria_Json", "ISJSON([DefaultCriteria]) = 1");
        });
        activityType.HasKey(x => x.Id);
        activityType.Property(x => x.Name).IsRequired();
        activityType.Property(x => x.Description).HasMaxLength(250);
        activityType.Property(x => x.IsNameCustomized).HasDefaultValue(false);
        activityType.Property(x => x.InternalName).IsRequired();
        activityType.Property(x => x.PropertyType).HasMaxLength(32).IsRequired();
        activityType.Property(x => x.TypeTemplate).IsRequired();
        activityType.Property(x => x.IsPlaceholder).HasDefaultValue(false);
        activityType.Property(x => x.DefaultCriteria).HasDefaultValue("[]").IsRequired();
        activityType.Property(x => x.ActivitySyncGeneration).HasDefaultValue(0L);
        activityType.Property(x => x.NormalizedName).HasMaxLength(450).UseCollation("Latin1_General_100_BIN2").IsRequired();
        activityType.Property(x => x.NormalizedInternalName).HasMaxLength(450).UseCollation("Latin1_General_100_BIN2").IsRequired();
        activityType.Property(x => x.Version).IsRowVersion();
        activityType.HasIndex(x => x.NormalizedName).IsUnique().HasDatabaseName("UX_ACTIVITY_TYPE_NormalizedName");
        activityType.HasIndex(x => x.NormalizedInternalName).IsUnique().HasDatabaseName("UX_ACTIVITY_TYPE_NormalizedInternalName");

        var catalog = modelBuilder.Entity<CatalogActivity>();
        catalog.ToTable("CATALOG_ACTIVITY", table =>
        {
            table.HasCheckConstraint("CK_CATALOG_ACTIVITY_ActivityTemplate_Json", "ISJSON([ActivityTemplate]) = 1");
            table.HasCheckConstraint("CK_CATALOG_ACTIVITY_Criteria_Json", "ISJSON([Criteria]) = 1");
        });
        catalog.HasKey(x => x.Id);
        catalog.HasAlternateKey(x => new { x.Id, x.TypeId });
        catalog.Property(x => x.SourceValue).IsRequired();
        catalog.Property(x => x.SourceValueHash).HasColumnType("binary(32)").IsRequired();
        catalog.Property(x => x.Name).IsRequired();
        catalog.Property(x => x.ActivityTemplate).IsRequired();
        catalog.Property(x => x.Criteria).IsRequired();
        catalog.Property(x => x.Version).IsRowVersion();
        catalog.HasOne<ActivityType>().WithMany().HasForeignKey(x => x.TypeId).OnDelete(DeleteBehavior.Restrict);
        catalog.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        catalog.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.LastEditedBy).OnDelete(DeleteBehavior.Restrict);
        catalog.HasIndex(x => new { x.TypeId, x.SourceValueHash }).IsUnique().HasDatabaseName("UX_CATALOG_ACTIVITY_Type_SourceHash");

        var reservation = modelBuilder.Entity<RemotePropertyReservation>();
        reservation.ToTable("REMOTE_PROPERTY_RESERVATION");
        reservation.HasKey(x => x.NormalizedInternalName);
        reservation.Property(x => x.NormalizedInternalName).HasMaxLength(450).UseCollation("Latin1_General_100_BIN2");
        reservation.Property(x => x.InternalName).IsRequired();
        reservation.HasOne<ActivityType>().WithMany().HasForeignKey(x => x.ActivityTypeId).OnDelete(DeleteBehavior.Restrict);

        var account = modelBuilder.Entity<UserAccount>();
        account.ToTable("APP_USER", table =>
        {
            table.HasCheckConstraint("CK_APP_USER_Role", "[Role] IN (1, 2)");
            table.HasCheckConstraint("CK_APP_USER_Status", "[Status] IN (1, 2, 3, 4)");
        });
        account.HasKey(x => x.Id);
        account.Property(x => x.Email).HasMaxLength(320).UseCollation("Latin1_General_100_CI_AS_SC").IsRequired();
        account.Property(x => x.PasswordHash).HasMaxLength(512);
        account.Property(x => x.CanEditAcrossPortfolios).HasDefaultValue(false);
        account.HasIndex(x => x.Email).IsUnique().HasFilter("[Status] <> 2").HasDatabaseName("UX_APP_USER_Email_Enabled");

        var coverage = modelBuilder.Entity<Coverage>();
        coverage.ToTable("COVERAGE", table =>
        {
            table.HasCheckConstraint("CK_COVERAGE_Dates", "[StartDate] <= [EndDate]");
            table.HasCheckConstraint("CK_COVERAGE_Participants", "[CoveredAccountId] <> [DelegateAccountId]");
            table.HasCheckConstraint("CK_COVERAGE_Revocation", "([RevokedAtUtc] IS NULL AND [RevokedByAccountId] IS NULL) OR ([RevokedAtUtc] IS NOT NULL AND [RevokedByAccountId] IS NOT NULL)");
        });
        coverage.HasKey(x => x.Id);
        coverage.Property(x => x.RowVersion).IsRowVersion();
        coverage.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.CoveredAccountId).OnDelete(DeleteBehavior.Restrict);
        coverage.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.DelegateAccountId).OnDelete(DeleteBehavior.Restrict);
        coverage.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.CreatedByAccountId).OnDelete(DeleteBehavior.Restrict);
        coverage.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.RevokedByAccountId).OnDelete(DeleteBehavior.Restrict);
        coverage.HasIndex(x => new { x.DelegateAccountId, x.CoveredAccountId, x.StartDate, x.EndDate })
            .HasDatabaseName("IX_COVERAGE_Delegate_Portfolio_Dates");
        coverage.HasIndex(x => new { x.CreatedAtUtc, x.Id }).HasDatabaseName("IX_COVERAGE_CreatedAt_Id");

        var coverageChange = modelBuilder.Entity<CoverageChange>();
        coverageChange.ToTable("COVERAGE_CHANGE");
        coverageChange.HasKey(x => x.Id);
        coverageChange.HasOne<Coverage>().WithMany().HasForeignKey(x => x.CoverageId).OnDelete(DeleteBehavior.Restrict);
        coverageChange.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.ActorAccountId).OnDelete(DeleteBehavior.Restrict);
        coverageChange.HasOne<SecurityEvent>().WithMany().HasForeignKey(x => x.SecurityEventId).OnDelete(DeleteBehavior.Restrict);
        coverageChange.HasIndex(x => new { x.CoverageId, x.OccurredAtUtc }).HasDatabaseName("IX_COVERAGE_CHANGE_Coverage_OccurredAt");
        var securityEvent = modelBuilder.Entity<SecurityEvent>();
        securityEvent.ToTable("SECURITY_EVENT");
        securityEvent.HasKey(x => x.Id);
        securityEvent.Property(x => x.TargetType).HasMaxLength(80);
        securityEvent.Property(x => x.TargetId).HasMaxLength(450);
        securityEvent.Property(x => x.Reason).HasMaxLength(512);
        securityEvent.HasIndex(x => x.OccurredAtUtc).HasDatabaseName("IX_SECURITY_EVENT_OccurredAtUtc");
        securityEvent.HasIndex(x => new { x.TargetType, x.TargetId }).HasDatabaseName("IX_SECURITY_EVENT_Target");
        securityEvent.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.ActorAccountId).OnDelete(DeleteBehavior.Restrict);
        securityEvent.HasOne<Coverage>().WithMany().HasForeignKey(x => x.CoverageId).OnDelete(DeleteBehavior.Restrict);

        var session = modelBuilder.Entity<UserSession>();
        session.ToTable("USER_SESSION");
        session.HasKey(x => x.Id);
        session.HasIndex(x => x.UserId);
        session.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);

        var student = modelBuilder.Entity<StudentRecord>();
        student.ToTable("STUDENT");
        student.HasKey(x => x.Id);
        student.Property(x => x.HubspotDealId).HasMaxLength(450).UseCollation("Latin1_General_100_BIN2").IsRequired();
        student.Property(x => x.HubspotContactId).HasMaxLength(450).UseCollation("Latin1_General_100_BIN2").IsRequired();
        student.Property(x => x.AssociationGeneration).HasDefaultValue(0L);
        student.HasIndex(x => x.HubspotDealId).IsUnique().HasDatabaseName("UX_STUDENT_HubspotDealId");

        ConfigureRouteAssignments(modelBuilder);
        ConfigureRouteAssignmentWorkflow(modelBuilder);

        var cache = modelBuilder.Entity<StudentCrmCacheRecord>();
        cache.ToTable("STUDENT_CRM_CACHE");
        cache.HasKey(x => x.StudentId);
        cache.HasOne<StudentRecord>().WithMany().HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Restrict);
        cache.Property(x => x.ContactIdAtFetch).HasMaxLength(450).UseCollation("Latin1_General_100_BIN2").IsRequired();
        cache.Property(x => x.CoordinatorId).HasMaxLength(450).UseCollation("Latin1_General_100_BIN2");
        cache.Property(x => x.Period).HasMaxLength(450).UseCollation("Latin1_General_100_BIN2");
        cache.Property(x => x.PeriodFailureCategory).HasMaxLength(64);
        cache.Property(x => x.DealFailureCategory).HasMaxLength(64);
        cache.Property(x => x.ContactFailureCategory).HasMaxLength(64);
        cache.HasIndex(x => x.CoordinatorId);

        var owner = modelBuilder.Entity<StudentCrmOwnerCacheRecord>();
        owner.ToTable("STUDENT_CRM_OWNER_CACHE");
        owner.HasKey(x => x.OwnerId);
        owner.Property(x => x.OwnerId).HasMaxLength(450).UseCollation("Latin1_General_100_BIN2");
        owner.Property(x => x.Email).HasMaxLength(320).UseCollation("Latin1_General_100_CI_AS_SC");
        owner.Property(x => x.FailureCategory).HasMaxLength(64);
        owner.HasIndex(x => x.Email);

        var lookup = modelBuilder.Entity<StudentCrmOwnerLookupRecord>();
        lookup.ToTable("STUDENT_CRM_OWNER_LOOKUP");
        lookup.HasKey(x => x.AccountId);
        lookup.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        lookup.Property(x => x.OwnerId).HasMaxLength(450).UseCollation("Latin1_General_100_BIN2");
        lookup.Property(x => x.FailureCategory).HasMaxLength(64);
        lookup.HasOne<StudentCrmOwnerCacheRecord>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);

        var request = modelBuilder.Entity<StudentCacheRefreshRequest>();
        request.ToTable("STUDENT_CACHE_REFRESH_REQUEST");
        request.HasKey(x => x.Id);
        request.Property(x => x.Kind).HasMaxLength(32).IsRequired();
        request.Property(x => x.DeduplicationKey).HasMaxLength(400).UseCollation("Latin1_General_100_BIN2").IsRequired();
        request.Property(x => x.OutcomeCategory).HasMaxLength(64);
        request.HasIndex(x => new { x.Kind, x.DeduplicationKey }).IsUnique()
            .HasFilter("[State] < 2").HasDatabaseName("UX_STUDENT_CACHE_ACTIVE_REQUEST");
        request.HasIndex(x => new { x.State, x.NextAttemptAtUtc });

        var lease = modelBuilder.Entity<StudentCacheLease>();
        lease.ToTable("STUDENT_CACHE_LEASE");
        lease.HasKey(x => x.Resource);
        lease.Property(x => x.Resource).HasMaxLength(100);

        var schedule = modelBuilder.Entity<StudentCacheSchedule>();
        schedule.ToTable("STUDENT_CACHE_SCHEDULE", table => table.HasCheckConstraint(
            "CK_STUDENT_CACHE_SCHEDULE_IntervalHours", "[IntervalHours] > 0 AND [IntervalHours] <= 8"));
        schedule.HasKey(x => x.Resource);
        schedule.Property(x => x.Resource).HasMaxLength(100);

        var run = modelBuilder.Entity<StudentSyncRun>();
        run.ToTable("STUDENT_SYNC_RUN");
        run.HasKey(x => x.Id);
        run.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.Restrict);
    }

    private static void ConfigureRouteAssignmentWorkflow(ModelBuilder modelBuilder)
    {
        var preview = modelBuilder.Entity<RoutePreviewRow>();
        preview.ToTable("ROUTE_ASSIGNMENT_PREVIEW");
        preview.HasKey(x => x.Id);
        preview.HasAlternateKey(x => new { x.Id, x.ActorId });
        preview.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.Restrict);
        preview.HasOne<RouteVersion>().WithMany().HasForeignKey(x => x.RouteVersionId).OnDelete(DeleteBehavior.Restrict);

        var business = modelBuilder.Entity<RoutePreviewBusinessRow>();
        business.ToTable("ROUTE_ASSIGNMENT_PREVIEW_BUSINESS", table =>
            table.HasCheckConstraint("CK_ROUTE_PREVIEW_BUSINESS_Json", "ISJSON([DraftJson]) = 1"));
        business.HasKey(x => new { x.PreviewId, x.StudentId });
        business.Property(x => x.DraftJson).IsRequired();
        business.Property(x => x.OmissionCode).HasMaxLength(80);
        business.HasOne<RoutePreviewRow>().WithMany().HasForeignKey(x => x.PreviewId).OnDelete(DeleteBehavior.Restrict);
        business.HasOne<StudentRecord>().WithMany().HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Restrict);

        var operation = modelBuilder.Entity<RouteAssignmentOperationRow>();
        operation.ToTable("ROUTE_ASSIGNMENT_OPERATION", table =>
            table.HasCheckConstraint("CK_ROUTE_ASSIGNMENT_OPERATION_Status", "[Status] IN (0, 1)"));
        operation.HasKey(x => x.Id);
        operation.HasAlternateKey(x => new { x.Id, x.PreviewId });
        operation.Property(x => x.KeyHash).HasColumnType("binary(32)").IsRequired();
        operation.Property(x => x.IdempotencyKey).IsRequired();
        operation.Property(x => x.RequestFingerprint).IsRequired();
        // El índice no es único: las colisiones se distinguen comparando la clave completa bajo el mismo bloqueo.
        operation.HasIndex(x => new { x.ActorId, x.KeyHash }).HasDatabaseName("IX_ROUTE_OPERATION_Actor_KeyHash");
        operation.HasOne<RoutePreviewRow>().WithMany().HasForeignKey(x => new { x.PreviewId, x.ActorId })
            .HasPrincipalKey(x => new { x.Id, x.ActorId }).OnDelete(DeleteBehavior.Restrict);

        var item = modelBuilder.Entity<RouteAssignmentOperationItemRow>();
        item.ToTable("ROUTE_ASSIGNMENT_OPERATION_ITEM", table =>
        {
            table.HasCheckConstraint("CK_ROUTE_OPERATION_ITEM_Status", "[Status] IN (0, 1, 2, 3, 4)");
            table.HasCheckConstraint("CK_ROUTE_OPERATION_ITEM_Result",
                "([Status] = 0 AND [Code] IS NULL AND [Message] IS NULL) OR ([Status] <> 0 AND [Code] IS NOT NULL AND [Message] IS NOT NULL)");
        });
        item.HasKey(x => new { x.OperationId, x.StudentId });
        item.HasOne<RouteAssignmentOperationRow>().WithMany().HasForeignKey(x => new { x.OperationId, x.PreviewId })
            .HasPrincipalKey(x => new { x.Id, x.PreviewId }).OnDelete(DeleteBehavior.Restrict);
        item.HasOne<RoutePreviewBusinessRow>().WithMany().HasForeignKey(x => new { x.PreviewId, x.StudentId })
            .OnDelete(DeleteBehavior.Restrict);
    }

    private static void ConfigureRouteAssignments(ModelBuilder modelBuilder)
    {
        var retirement = modelBuilder.Entity<ActivityRetirementRecordRow>();
        retirement.ToTable("ACTIVITY_RETIREMENT_RECORD", table => table.HasCheckConstraint(
            "CK_ACTIVITY_RETIREMENT_RECORD_Unit", "([ConcreteUnitId] IS NULL AND [RequirementUnitId] IS NULL AND [RouteAssignmentId] IS NULL AND [RouteVersionId] IS NULL) OR ([RouteAssignmentId] IS NOT NULL AND [RouteVersionId] IS NOT NULL AND (([ConcreteUnitId] IS NOT NULL AND [RequirementUnitId] IS NULL) OR ([ConcreteUnitId] IS NULL AND [RequirementUnitId] IS NOT NULL)))"));
        retirement.HasKey(x => x.Id);
        retirement.Property(x => x.KeyHash).HasMaxLength(32).IsRequired();
        retirement.Property(x => x.IdempotencyKey).HasMaxLength(200).IsRequired();
        retirement.Property(x => x.Reason).HasMaxLength(1000);
        retirement.HasIndex(x => new { x.ActorId, x.KeyHash });
        retirement.HasIndex(x => x.SecurityEventId).IsUnique();
        retirement.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.Restrict);
        retirement.HasOne<StudentRecord>().WithMany().HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Restrict);
        retirement.HasOne<ActivityAssignmentRow>().WithMany().HasForeignKey(x => x.AssignmentId).OnDelete(DeleteBehavior.Restrict);
        retirement.HasOne<SecurityEvent>().WithMany().HasForeignKey(x => x.SecurityEventId).OnDelete(DeleteBehavior.Restrict);

        var routeAssignment = modelBuilder.Entity<RouteAssignmentRow>();
        routeAssignment.ToTable("ROUTE_ASSIGNMENT", table =>
            table.HasCheckConstraint("CK_ROUTE_ASSIGNMENT_Status", "[Status] IN (0, 1)"));
        routeAssignment.HasKey(x => x.Id);
        routeAssignment.HasAlternateKey(x => new { x.Id, x.StudentId, x.RouteVersionId });
        routeAssignment.HasIndex(x => x.StudentId).IsUnique().HasFilter("[Status] = 0")
            .HasDatabaseName("UX_ROUTE_ASSIGNMENT_ActiveStudent");
        routeAssignment.Property(x => x.Version).IsRowVersion();
        routeAssignment.HasOne<StudentRecord>().WithMany().HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Restrict);
        routeAssignment.HasOne<RouteVersion>().WithMany().HasForeignKey(x => x.RouteVersionId).OnDelete(DeleteBehavior.Restrict);
        routeAssignment.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);

        var activityAssignment = modelBuilder.Entity<ActivityAssignmentRow>();
        activityAssignment.ToTable("ACTIVITY_ASSIGNMENT", table =>
        {
            table.HasCheckConstraint("CK_ACTIVITY_ASSIGNMENT_Status", "[Status] IN (0, 1)");
            table.HasCheckConstraint("CK_ACTIVITY_ASSIGNMENT_Criterion_Json", "ISJSON([CriterionSnapshot]) = 1");
            table.HasCheckConstraint("CK_ACTIVITY_ASSIGNMENT_Template_Json", "ISJSON([TemplateSnapshot]) = 1");
        });
        activityAssignment.HasKey(x => x.Id);
        activityAssignment.HasAlternateKey(x => new { x.Id, x.StudentId, x.ActivityId, x.TypeId });
        activityAssignment.HasIndex(x => new { x.StudentId, x.ActivityId }).IsUnique().HasFilter("[Status] = 0")
            .HasDatabaseName("UX_ACTIVITY_ASSIGNMENT_ActiveStudentActivity");
        activityAssignment.Property(x => x.CriterionSnapshot).IsRequired();
        activityAssignment.Property(x => x.TemplateSnapshot).IsRequired();
        activityAssignment.HasOne<StudentRecord>().WithMany().HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Restrict);
        activityAssignment.HasOne<CatalogActivity>().WithMany().HasForeignKey(x => new { x.ActivityId, x.TypeId })
            .HasPrincipalKey(x => new { x.Id, x.TypeId }).OnDelete(DeleteBehavior.Restrict);
        activityAssignment.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.AssignedByUserId).OnDelete(DeleteBehavior.Restrict);

        var link = modelBuilder.Entity<RouteUnitLinkRow>();
        link.ToTable("ROUTE_UNIT_LINK", table => table.HasCheckConstraint("CK_ROUTE_UNIT_LINK_Unit",
            "([ConcreteUnitId] IS NOT NULL AND [RequirementUnitId] IS NULL) OR ([ConcreteUnitId] IS NULL AND [RequirementUnitId] IS NOT NULL)"));
        link.HasKey(x => x.Id);
        link.HasIndex(x => new { x.RouteAssignmentId, x.ActivityAssignmentId }).IsUnique();
        link.HasIndex(x => new { x.RouteAssignmentId, x.ConcreteUnitId }).IsUnique()
            .HasFilter("[ConcreteUnitId] IS NOT NULL");
        link.HasIndex(x => new { x.RouteAssignmentId, x.RequirementUnitId }).IsUnique()
            .HasFilter("[RequirementUnitId] IS NOT NULL");
        link.HasOne<RouteAssignmentRow>().WithMany().HasForeignKey(x => new { x.RouteAssignmentId, x.StudentId, x.RouteVersionId })
            .HasPrincipalKey(x => new { x.Id, x.StudentId, x.RouteVersionId }).OnDelete(DeleteBehavior.Restrict);
        link.HasOne<ActivityAssignmentRow>().WithMany().HasForeignKey(x => new { x.ActivityAssignmentId, x.StudentId, x.ActivityId, x.TypeId })
            .HasPrincipalKey(x => new { x.Id, x.StudentId, x.ActivityId, x.TypeId }).OnDelete(DeleteBehavior.Restrict);
        link.HasOne<RouteVersionActivity>().WithMany().HasForeignKey(x => new { x.ConcreteUnitId, x.RouteVersionId, x.ActivityId })
            .HasPrincipalKey(x => new { Id = (Guid?)x.Id, x.RouteVersionId, x.ActivityId }).OnDelete(DeleteBehavior.Restrict);
        link.HasOne<RouteVersionRequirement>().WithMany().HasForeignKey(x => new { x.RequirementUnitId, x.RouteVersionId, x.TypeId })
            .HasPrincipalKey(x => new { Id = (Guid?)x.Id, x.RouteVersionId, TypeId = x.ActivityTypeId }).OnDelete(DeleteBehavior.Restrict);

        var exclusion = modelBuilder.Entity<RouteActivityExclusionRow>();
        exclusion.ToTable("ROUTE_ACTIVITY_EXCLUSION");
        exclusion.HasKey(x => new { x.RouteAssignmentId, x.ActivityId });
        exclusion.HasOne<RouteAssignmentRow>().WithMany().HasForeignKey(x => x.RouteAssignmentId).OnDelete(DeleteBehavior.Restrict);
        exclusion.HasOne<CatalogActivity>().WithMany().HasForeignKey(x => x.ActivityId).OnDelete(DeleteBehavior.Restrict);
        exclusion.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.Restrict);
    }
}
