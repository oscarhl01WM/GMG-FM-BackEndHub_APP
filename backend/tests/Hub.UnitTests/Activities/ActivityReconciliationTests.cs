using Hub.Business.Activities;
using Hub.Models.Activities;
using Xunit;

namespace Hub.UnitTests.Activities;

public sealed class ActivityReconciliationTests
{
    private static readonly Guid TypeId = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid Creator = Guid.Parse("20000000-0000-0000-0000-000000000001");
    private static readonly Guid Editor = Guid.Parse("30000000-0000-0000-0000-000000000001");
    private static readonly Guid ActivityId = Guid.Parse("40000000-0000-0000-0000-000000000001");
    private static readonly DateTimeOffset CreatedAt = new(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ChangedAt = new(2026, 2, 2, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void CreatesActivityWithOriginIdentityAndCreationActor()
    {
        var service = new ReconcileActivitiesService(() => ActivityId);

        var result = service.Reconcile(TypeId, [], [new("course", "Curso", false)], Creator, CreatedAt, true);

        var item = Assert.Single(result.Activities);
        Assert.Equal(ActivityId, item.Id);
        Assert.Equal(TypeId, item.TypeId);
        Assert.Equal("course", item.SourceValue);
        Assert.Equal("Curso", item.Name);
        Assert.True(item.AvailableForSelection);
        Assert.Equal(Creator, item.CreatedBy);
        Assert.Equal(CreatedAt, item.CreatedAt);
        Assert.Null(item.LastEditedBy);
        Assert.Null(item.LastEditedAt);
        Assert.Equal(1, result.Created);
        Assert.Equal(0, result.Updated);
    }

    [Fact]
    public void RepetitionWithoutChangesKeepsCreationAndLastEdit()
    {
        var previous = new Activity(ActivityId, TypeId, "a", "Curso", true, Creator, CreatedAt, Editor, ChangedAt);
        var service = new ReconcileActivitiesService(() => throw new InvalidOperationException());

        var result = service.Reconcile(TypeId, [previous], [new("a", "Curso", false)], Creator, ChangedAt.AddDays(1), true);

        Assert.Equal(previous, Assert.Single(result.Activities));
        Assert.Equal(0, result.Created);
        Assert.Equal(0, result.Updated);
    }

    [Fact]
    public void RenameAndVisibilityChangesPreserveIdentityAndRecordEditor()
    {
        var oldA = new Activity(ActivityId, TypeId, "a", "Antes", true, Creator, CreatedAt, null, null);
        var hiddenId = Guid.Parse("40000000-0000-0000-0000-000000000002");
        var oldB = new Activity(hiddenId, TypeId, "b", "Antes B", false, Creator, CreatedAt, null, null);
        var service = new ReconcileActivitiesService(() => throw new InvalidOperationException());

        var result = service.Reconcile(TypeId, [oldA, oldB], [new("a", "Ahora", true), new("b", "Antes B", false)], Editor, ChangedAt, true);

        Assert.Collection(result.Activities,
            first =>
            {
                Assert.Equal(ActivityId, first.Id);
                Assert.Equal("Ahora", first.Name);
                Assert.False(first.AvailableForSelection);
                Assert.Equal(Creator, first.CreatedBy);
                Assert.Equal(CreatedAt, first.CreatedAt);
                Assert.Equal(Editor, first.LastEditedBy);
                Assert.Equal(ChangedAt, first.LastEditedAt);
            },
            second =>
            {
                Assert.Equal(hiddenId, second.Id);
                Assert.True(second.AvailableForSelection);
                Assert.Equal(Editor, second.LastEditedBy);
            });
        Assert.Equal(2, result.Updated);
        Assert.True(oldA.AvailableForSelection);
    }

    [Fact]
    public void ValidEmptyResponseHidesOnlyPreviouslyAvailableActivities()
    {
        var previous = new Activity(ActivityId, TypeId, "a", "Curso", true, Creator, CreatedAt, null, null);
        var service = new ReconcileActivitiesService(() => throw new InvalidOperationException());

        var first = service.Reconcile(TypeId, [previous], [], Editor, ChangedAt, true);
        var second = service.Reconcile(TypeId, first.Activities, [], Creator, ChangedAt.AddDays(1), true);

        var hidden = Assert.Single(second.Activities);
        Assert.False(hidden.AvailableForSelection);
        Assert.Equal(Editor, hidden.LastEditedBy);
        Assert.Equal(ChangedAt, hidden.LastEditedAt);
        Assert.Equal(0, second.Updated);
    }

    [Fact]
    public void InvalidResponseDoesNotProduceChanges()
    {
        var previous = new Activity(ActivityId, TypeId, "a", "Curso", true, Creator, CreatedAt, null, null);
        var service = new ReconcileActivitiesService(() => ActivityId);

        Assert.Throws<InvalidOperationException>(() =>
            service.Reconcile(TypeId, [previous], [], Editor, ChangedAt, false));
        Assert.True(previous.AvailableForSelection);
        Assert.Null(previous.LastEditedAt);
    }

    [Fact]
    public void RejectsDuplicateRemoteOrStoredValuesBeforeGeneratingIdentifiers()
    {
        var service = new ReconcileActivitiesService(() => throw new InvalidOperationException("No debe generar identificadores."));
        var previous = new Activity(ActivityId, TypeId, "a", "Curso", true, Creator, CreatedAt, null, null);

        Assert.Throws<ArgumentException>(() =>
            service.Reconcile(TypeId, [], [new("a", "Uno", false), new("a", "Dos", false)], Editor, ChangedAt, true));
        Assert.Throws<ArgumentException>(() =>
            service.Reconcile(TypeId, [previous, previous], [], Editor, ChangedAt, true));
    }

    [Fact]
    public void UsesExactSourceValuesInsteadOfNamesOrCaseFolding()
    {
        var previous = new Activity(ActivityId, TypeId, "A", "Mismo", true, Creator, CreatedAt, null, null);
        var secondId = Guid.Parse("40000000-0000-0000-0000-000000000002");
        var service = new ReconcileActivitiesService(() => secondId);

        var result = service.Reconcile(TypeId, [previous], [new("a", "Mismo", false)], Editor, ChangedAt, true);

        Assert.Equal(2, result.Activities.Count);
        Assert.False(result.Activities[0].AvailableForSelection);
        Assert.Equal("a", result.Activities[1].SourceValue);
        Assert.True(result.Activities[1].AvailableForSelection);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData(" ", "   ")]
    public void RetainsSourceStringsWithoutInventingNormalization(string value, string label)
    {
        var service = new ReconcileActivitiesService(() => ActivityId);

        var result = service.Reconcile(TypeId, [], [new(value, label, false)], Creator, CreatedAt, true);

        var item = Assert.Single(result.Activities);
        Assert.Equal(value, item.SourceValue);
        Assert.Equal(label, item.Name);
    }

    [Fact]
    public void RejectsMissingListsTypeAndInvalidGeneratedId()
    {
        Assert.Throws<ArgumentNullException>(() => new ReconcileActivitiesService(null!));
        var service = new ReconcileActivitiesService(() => Guid.Empty);
        Assert.Throws<ArgumentNullException>(() => service.Reconcile(TypeId, null!, [], Editor, ChangedAt, true));
        Assert.Throws<ArgumentNullException>(() => service.Reconcile(TypeId, [], null!, Editor, ChangedAt, true));
        Assert.Throws<ArgumentException>(() => service.Reconcile(Guid.Empty, [], [], Editor, ChangedAt, true));
        Assert.Throws<InvalidOperationException>(() => service.Reconcile(TypeId, [], [new("a", "Curso", false)], Editor, ChangedAt, true));
    }

    [Fact]
    public void RecordsTheEquivalentUtcInstant()
    {
        var service = new ReconcileActivitiesService(() => ActivityId);
        var localTime = new DateTimeOffset(2026, 2, 2, 4, 0, 0, TimeSpan.FromHours(-6));
        var result = service.Reconcile(TypeId, [], [new("a", "Curso", false)], Creator, localTime, true);

        Assert.Equal(TimeSpan.Zero, Assert.Single(result.Activities).CreatedAt.Offset);
        Assert.Equal(ChangedAt, Assert.Single(result.Activities).CreatedAt);
    }

    [Fact]
    public void RejectsCrossTypeStateAndMissingActor()
    {
        var previous = new Activity(ActivityId, Guid.NewGuid(), "a", "Curso", true, Creator, CreatedAt, null, null);
        var service = new ReconcileActivitiesService(() => ActivityId);

        Assert.Throws<ArgumentException>(() => service.Reconcile(TypeId, [previous], [], Editor, ChangedAt, true));
        Assert.Throws<ArgumentException>(() => service.Reconcile(TypeId, [], [], Guid.Empty, ChangedAt, true));
    }
}
