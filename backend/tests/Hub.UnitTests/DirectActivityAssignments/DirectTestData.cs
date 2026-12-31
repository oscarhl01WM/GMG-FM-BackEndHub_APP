using Hub.Business.Activities;
using Hub.Business.DirectActivityAssignments;

namespace Hub.UnitTests.DirectActivityAssignments;

internal static class DirectTestData
{
    public static DirectCatalogActivity Activity(Guid? type = null, string name = "Actividad") => new(
        new ActivityDetail(Guid.NewGuid(),type ?? Guid.NewGuid(),"Tipo",name,true,[],[new("attendance",null)],"row",
            Guid.NewGuid(),DateTimeOffset.UtcNow,null,null)
        { ConfigurationStatus = "ready", ActivityTemplate = new(1,[],[],[]), PrincipalSource = new("origen","select","valor") },"catalog",null);
    public static DirectAssignmentState State(bool route = true) => new(Guid.NewGuid(),"context",
        route ? new(Guid.NewGuid(),Guid.NewGuid(),1,"root","Ruta") : null,[],[],new HashSet<Guid>());
    public static DirectAssignmentUnit Requirement(Guid type, int position = 1) => new(Guid.NewGuid(),"requirement",type,null,position,"Espacio");
    public static DirectAssignmentUnit Concrete(DirectCatalogActivity activity, int position = 1) =>
        new(Guid.NewGuid(),"activity",activity.Detail.TypeId,activity.Detail.Id,position,"Concreta");
}
