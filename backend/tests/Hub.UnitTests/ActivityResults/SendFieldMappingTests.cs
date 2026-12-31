using System.Text.Json;
using Hub.Business.Activities;
using Hub.Business.ActivityResults;
using Hub.Business.ActivityTypes;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class SendFieldMappingTests
{
    private static JsonElement J<T>(T value) => JsonSerializer.SerializeToElement(value);

    [Fact]
    public void SendsCanonicalLinkedPhoneButNeverLocalPhoneAndRejectsInvalid()
    {
        var linked = Guid.NewGuid(); var local = Guid.NewGuid();
        var configuration = new AssignmentResultConfiguration(new ActivityCriterion("passFail", null),
            new ActivityTemplateView(1, [new(linked, "Vinculado", "phoneNumber", false, true, "telefono", null),
                new(local, "Local", "phoneNumber", true, false, null, null)], [], []));
        var values = new ActivityResultValues(J(true), [], [new(linked, J("+50622220000 ext 123")), new(local, J("+50622221111"))]);
        var fields = SendFieldMapping.Prepare(configuration, values, new("actividades", "select", "uno"));
        Assert.Equal(2, fields.Count);
        Assert.Equal("+50622220000 ext 123", fields[1].Value.GetString());
        var invalid = values with { Fields = [new(linked, J("uio")), new(local, null)] };
        Assert.Throws<ActivityResultPhoneException>(() => SendFieldMapping.Prepare(configuration, invalid, new("actividades", "select", "uno")));
    }

    [Fact]
    public void UsesVerifiedSourceAndSnapshotFieldsWithoutLocalOrEmptyValues()
    {
        var numeric = Guid.NewGuid();
        var optional = Guid.NewGuid();
        var local = Guid.NewGuid();
        var configuration = new AssignmentResultConfiguration(new ActivityCriterion("passFail", null),
            new ActivityTemplateView(1, [new(numeric, "Cantidad", "number", false, true, "cantidad", null),
                new(optional, "Nota", "text", false, false, "nota", null)], [],
                [new(local, "Comentario", "text", false)]));
        var values = new ActivityResultValues(J(true), [], [new(numeric, J(0)), new(optional, J("  ")), new(local, J("interno"))]);
        var fields = SendFieldMapping.Prepare(configuration, values, new("actividades", "multiSelect", "actividad_1"));
        Assert.Equal(2, fields.Count);
        Assert.Equal("actividades", fields[0].InternalName);
        Assert.Equal("actividad_1", fields[0].Value[0].GetString());
        Assert.Equal(numeric, fields[1].FieldId);
        Assert.Equal(0, fields[1].Value.GetInt32());
    }

    [Fact]
    public void UnverifiedSourceAndIncompleteResultsAreRejected()
    {
        var configuration = new AssignmentResultConfiguration(new ActivityCriterion("passFail", null), new ActivityTemplateView(1, [], [], []));
        var values = new ActivityResultValues(J(true), [], []);
        Assert.Throws<ArgumentException>(() => SendFieldMapping.Prepare(configuration, values, null));
        Assert.Throws<ArgumentException>(() => SendFieldMapping.Prepare(configuration, new ActivityResultValues(J(false), [], []), new("a", "select", "b")));
    }

    [Fact]
    public void DoesNotAllowTwoFieldsToTargetTheSameProperty()
    {
        var id = Guid.NewGuid();
        var configuration = new AssignmentResultConfiguration(new ActivityCriterion("passFail", null),
            new ActivityTemplateView(1, [new(id, "Dato", "text", false, true, "PRINCIPAL", null)], [], []));
        var values = new ActivityResultValues(J(true), [], [new(id, J("dato"))]);
        Assert.Throws<ArgumentException>(() => SendFieldMapping.Prepare(configuration, values, new("principal", "select", "b")));
    }

    [Fact]
    public void ReadsOnlyAnExplicitPrincipalSourceInTheAssignmentSnapshot()
    {
        var mapping = SendFieldMapping.ReadPrincipalSource("{\"principalSource\":{\"internalName\":\"programas\",\"propertyType\":\"multiSelect\",\"sourceValue\":\"taller\"}}");
        Assert.NotNull(mapping);
        Assert.Equal("programas", mapping.InternalName);
        Assert.Null(SendFieldMapping.ReadPrincipalSource("{\"specialProperties\":[]}"));
        Assert.Null(SendFieldMapping.ReadPrincipalSource("{\"principalSource\":{\"internalName\":\"programas\",\"propertyType\":\"multiSelect\"}}"));
        Assert.Null(SendFieldMapping.ReadPrincipalSource("no es JSON"));
    }
}
