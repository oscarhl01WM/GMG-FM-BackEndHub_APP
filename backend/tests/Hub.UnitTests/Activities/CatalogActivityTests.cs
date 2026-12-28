using Hub.Models.Activities;
using Xunit;

namespace Hub.UnitTests.Activities;

public sealed class CatalogActivityTests
{
    private static readonly Guid TypeId = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid ActorId = Guid.Parse("20000000-0000-0000-0000-000000000001");
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void CreationCopiesTypeConfigurationAndOrigin()
    {
        var activity = new CatalogActivity(Guid.NewGuid(), TypeId, "curso", "Curso", true,
            """[{"name":"Campo"}]""", """[{"kind":"grade"}]""", "company_id", ActorId, Now);

        Assert.Equal("Curso", activity.Name);
        Assert.Equal("curso", activity.SourceValue);
        Assert.Contains("Campo", activity.SpecialProperties);
        Assert.Contains("grade", activity.Criteria);
        Assert.Equal("company_id", activity.CompanyInternalName);
        Assert.Equal(ActorId, activity.CreatedBy);
        Assert.Null(activity.LastEditedAt);
    }

    [Fact]
    public void SynchronizationDoesNotOverwriteLocallyEditedConfiguration()
    {
        var activity = new CatalogActivity(Guid.NewGuid(), TypeId, "curso", "Antes", true,
            """[{"name":"Inicial"}]""", "[]", null, ActorId, Now);
        activity.UpdateConfiguration("""[{"name":"Modificado"}]""", "[]", "empresa", ActorId, Now.AddHours(1));
        activity.ApplySource("Después", false, ActorId, Now.AddHours(2));

        Assert.Equal("Después", activity.Name);
        Assert.False(activity.AvailableForSelection);
        Assert.Contains("Modificado", activity.SpecialProperties);
        Assert.Equal("empresa", activity.CompanyInternalName);
        Assert.Equal(Now.AddHours(2), activity.LastEditedAt);
    }

    [Fact]
    public void SourceValuesDifferingOnlyByTrailingSpacesHaveDifferentIdentity()
    {
        Assert.NotEqual(CatalogActivity.SourceHash("valor"), CatalogActivity.SourceHash("valor "));
        Assert.Equal(CatalogActivity.SourceHash("valor"), CatalogActivity.SourceHash("valor"));
    }

    [Fact]
    public void InvalidConfigurationIsRejectedWithoutModifyingTheActivity()
    {
        var activity = new CatalogActivity(Guid.NewGuid(), TypeId, "curso", "Curso", true, "[]", "[]", null, ActorId, Now);

        Assert.Throws<ArgumentException>(() => activity.UpdateConfiguration("{}", "[]", null, ActorId, Now));

        Assert.Equal("[]", activity.SpecialProperties);
        Assert.Null(activity.LastEditedAt);
    }
}
