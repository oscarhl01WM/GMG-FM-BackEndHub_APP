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

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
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
        routeActivity.HasOne<RouteVersion>().WithMany().HasForeignKey(x => x.RouteVersionId).OnDelete(DeleteBehavior.Restrict);
        routeActivity.HasOne<CatalogActivity>().WithMany().HasForeignKey(x => x.ActivityId).OnDelete(DeleteBehavior.Restrict);
        routeActivity.HasIndex(x => new { x.RouteVersionId, x.Position }).IsUnique();

        var routeRequirement = modelBuilder.Entity<RouteVersionRequirement>();
        routeRequirement.ToTable("ROUTE_VERSION_REQUIREMENT", table => table.HasCheckConstraint("CK_ROUTE_VERSION_REQUIREMENT_Position", "[Position] > 0"));
        routeRequirement.HasKey(x => x.Id);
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

        var cache = modelBuilder.Entity<StudentCrmCacheRecord>();
        cache.ToTable("STUDENT_CRM_CACHE");
        cache.HasKey(x => x.StudentId);
        cache.HasOne<StudentRecord>().WithMany().HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Restrict);
        cache.Property(x => x.ContactIdAtFetch).HasMaxLength(450).UseCollation("Latin1_General_100_BIN2").IsRequired();
        cache.Property(x => x.CoordinatorId).HasMaxLength(450).UseCollation("Latin1_General_100_BIN2");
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
}
