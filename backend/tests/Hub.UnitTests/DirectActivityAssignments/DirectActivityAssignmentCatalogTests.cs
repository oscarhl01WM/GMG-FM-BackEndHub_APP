using Hub.Business.DirectActivityAssignments;
using Hub.Models.Activities;
using Hub.Models.ActivityTypes;
using Hub.Repositories.DirectActivityAssignments;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hub.UnitTests.DirectActivityAssignments;

public sealed class DirectActivityAssignmentCatalogTests
{
    [Fact]
    public async Task FiltersBeforePagingAndLabelsHomonymsWithoutExposingSource()
    {
        await using var db=Database(); var type=new ActivityType(Guid.NewGuid(),"Curso","origen","select"); db.ActivityTypes.Add(type);
        for(var i=0;i<23;i++) db.CatalogActivities.Add(Activity(type.Id,"Técnica",i.ToString()));
        db.CatalogActivities.Add(Activity(type.Id,"Técnica","hidden",false));
        var invalid=Activity(type.Id,"Técnica","invalid"); invalid.UpdateActivityConfiguration("{\"schemaVersion\":1,\"specialProperties\":[],\"modules\":[],\"localFields\":[]}","[]",Guid.NewGuid(),DateTimeOffset.UtcNow); db.CatalogActivities.Add(invalid);
        await db.SaveChangesAsync();
        var query=new DirectActivityAssignmentCatalogQuery(db); var first=await query.FindPageAsync("TECNICA",1,null,default);
        var second=await query.FindPageAsync("TECNICA",2,first.CatalogRevision,default);
        Assert.Equal(23,first.TotalCount); Assert.Equal(20,first.Items.Count); Assert.Equal(3,second.Items.Count);
        Assert.Equal(23,first.Items.Concat(second.Items).Select(x=>x.PresentationLabel).Distinct().Count());
        Assert.DoesNotContain("origen",System.Text.Json.JsonSerializer.Serialize(first));
        Assert.Empty((await query.FindPageAsync("ñ",1,null,default)).Items);
    }
    [Fact]
    public async Task StaleSetIsAConflictRatherThanAnEmptyPage()
    {
        await using var db=Database(); var type=new ActivityType(Guid.NewGuid(),"Curso","origen","select");
        var activity=Activity(type.Id,"Curso","a"); db.AddRange(type,activity); await db.SaveChangesAsync();
        var query=new DirectActivityAssignmentCatalogQuery(db); var first=await query.FindPageAsync(null,1,null,default);
        activity.ApplySource("Nuevo nombre",true,Guid.NewGuid(),DateTimeOffset.UtcNow); await db.SaveChangesAsync();
        var error=await Assert.ThrowsAsync<DirectAssignmentException>(()=>query.FindPageAsync(null,2,first.CatalogRevision,default));
        Assert.Equal("catalog_set_changed",error.Code);
    }

    [Fact]
    public async Task SearchDoesNotRelabelAnOptionFromTheSameCatalogRevision()
    {
        await using var db=Database();var first=new ActivityType(Guid.NewGuid(),"Curso","curso","select");
        var second=new ActivityType(Guid.NewGuid(),"Visita","visita","select");
        db.AddRange(first,second,Activity(first.Id,"Mismo nombre","a"),Activity(second.Id,"Mismo nombre","b"));await db.SaveChangesAsync();
        var query=new DirectActivityAssignmentCatalogQuery(db);var all=await query.FindPageAsync(null,1,null,default);
        var filtered=Assert.Single((await query.FindPageAsync("Visita",1,all.CatalogRevision,default)).Items);
        Assert.NotNull(filtered.PresentationLabel);
        Assert.Equal(all.Items.Single(x=>x.ActivityId==filtered.ActivityId).PresentationLabel,filtered.PresentationLabel);
    }
    private static HubDbContext Database()=>new(new DbContextOptionsBuilder<HubDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private static CatalogActivity Activity(Guid type,string name,string source,bool visible=true)=>new(Guid.NewGuid(),type,source,name,visible,"[]","[{\"kind\":\"attendance\"}]",Guid.NewGuid(),DateTimeOffset.UtcNow);
}
