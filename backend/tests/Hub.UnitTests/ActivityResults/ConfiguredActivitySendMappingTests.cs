using System.Text.Json;
using Hub.Business.ActivityResults;
using Hub.Models.ActivityTypes;
using Hub.Repositories.ActivityResults;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class ConfiguredActivitySendMappingTests
{
    [Fact]
    public async Task ValidatesExistingLinkedFieldsWithoutTypeApproval()
    {
        await using var db = new HubDbContext(new DbContextOptionsBuilder<HubDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var fieldId = Guid.NewGuid();
        var type = new ActivityType(Guid.NewGuid(), "Programa", "programas", "multiSelect",
            [new SpecialProperty(fieldId, "Cantidad", "number", false, true, "cantidad", null)]);
        db.ActivityTypes.Add(type);
        db.Entry(type).Property(item => item.Version).CurrentValue = [1, 2, 3];
        await db.SaveChangesAsync();
        var fields = new[] { new PreparedSendField(null, "programas", "multiSelect", true, JsonSerializer.SerializeToElement(new[] { "curso" })),
            new PreparedSendField(fieldId, "cantidad", "number", true, JsonSerializer.SerializeToElement(0)) };
        var approved = new ConfiguredActivitySendMappingApproval(db);
        Assert.True(await approved.IsApprovedAsync(type.Id, fields, default));
        Assert.False(await approved.IsApprovedAsync(type.Id, [fields[0], fields[1] with { InternalName = "otro" }], default));
        Assert.False(await approved.IsApprovedAsync(type.Id, [fields[0], fields[1] with { FieldId = Guid.NewGuid() }], default));
    }

}
