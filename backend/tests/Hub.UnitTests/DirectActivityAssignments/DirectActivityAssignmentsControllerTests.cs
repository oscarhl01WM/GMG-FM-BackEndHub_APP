using System.Security.Claims;
using Hub.Api.Controllers;
using Hub.Business.DirectActivityAssignments;
using Hub.Models.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Hub.UnitTests.DirectActivityAssignments;

public sealed class DirectActivityAssignmentsControllerTests
{
    [Fact]
    public async Task RequiresActorAndSessionBeforeCallingServices()
    {
        var controller=Controller(new Writer(),false);
        Assert.IsType<UnauthorizedResult>(await controller.Confirm(Guid.NewGuid(),new([new(Guid.NewGuid(),"v")],"r"),default));
        Assert.Equal("no-store",controller.Response.Headers.CacheControl.ToString());
    }
    [Fact]
    public async Task UsesAuthenticatedActorAndUrlRecipientWithoutClientLinks()
    {
        var writer=new Writer(); var controller=Controller(writer); var student=Guid.NewGuid();
        var response=Assert.IsType<OkObjectResult>(await controller.Confirm(student,new([new(Guid.NewGuid(),"v")],"r"),default));
        Assert.Equal(student,writer.Student); Assert.NotEqual(Guid.Empty,writer.Actor);
        Assert.Equal("applied",Assert.IsType<DirectConfirmationResult>(response.Value).Status);
    }
    [Theory]
    [InlineData("business_changed",409,"not_applied")]
    [InlineData("catalog_changed",409,"not_applied")]
    [InlineData("permission_denied",403,"not_applied")]
    [InlineData("source_unavailable",503,"not_applied")]
    [InlineData("outcome_unknown",503,"unknown")]
    public async Task MapsCertaintyWithoutReturningInternalErrors(string code,int status,string outcome)
    {
        var writer=new Writer{Error=new(code,code=="catalog_changed"?DirectFailureScope.Catalog:DirectFailureScope.Shared,code=="outcome_unknown")};
        var controller=Controller(writer);
        var response=Assert.IsAssignableFrom<ObjectResult>(await controller.Confirm(Guid.NewGuid(),new([new(Guid.NewGuid(),"v")],"r"),default));
        Assert.Equal(status,response.StatusCode); var error=Assert.IsType<DirectAssignmentError>(response.Value);
        Assert.Equal(outcome,error.Outcome); Assert.DoesNotContain("Exception",error.Message);
    }
    [Fact]
    public async Task RejectsEmptyInputBeforeWriter()
    {
        var writer=new Writer(); var controller=Controller(writer);
        Assert.IsType<BadRequestObjectResult>(await controller.Confirm(Guid.NewGuid(),new([],"r"),default));
        Assert.Equal(Guid.Empty,writer.Actor);
    }
    [Fact]
    public void HttpPolicyUsesExistingRolesAndDisablesCaching()
    {
        var type=typeof(DirectActivityAssignmentsController);
        var auth=Assert.Single(type.GetCustomAttributes(typeof(AuthorizeAttribute),true).Cast<AuthorizeAttribute>());
        Assert.Contains(nameof(UserRole.SuperAdmin),auth.Roles!); Assert.Contains(nameof(UserRole.Coordination),auth.Roles!);
        Assert.True(Assert.Single(type.GetCustomAttributes(typeof(ResponseCacheAttribute),true).Cast<ResponseCacheAttribute>()).NoStore);
    }

    [Fact]
    public void InvalidBindingUsesFeatureErrorBeforeAutomaticProblemDetails()
    {
        var action=new ActionContext(new DefaultHttpContext(),new Microsoft.AspNetCore.Routing.RouteData(),new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
        action.ModelState.AddModelError("activities","synthetic");
        var context=new Microsoft.AspNetCore.Mvc.Filters.ActionExecutingContext(action,[],new Dictionary<string,object?>(),new object());
        var filter=new DirectAssignmentValidationAttribute();filter.OnActionExecuting(context);
        Assert.True(filter.Order < -2000);
        Assert.Equal("invalid_input",Assert.IsType<DirectAssignmentError>(Assert.IsType<BadRequestObjectResult>(context.Result).Value).Code);
    }
    private static DirectActivityAssignmentsController Controller(Writer writer,bool sid=true)
    {
        var claims=new List<Claim>{new(ClaimTypes.NameIdentifier,Guid.NewGuid().ToString()),new(ClaimTypes.Role,nameof(UserRole.SuperAdmin))};
        if(sid)claims.Add(new("sid",Guid.NewGuid().ToString()));
        return new(null!,null!,new DirectActivityAssignmentService(writer))
        {ControllerContext=new(){HttpContext=new DefaultHttpContext{User=new ClaimsPrincipal(new ClaimsIdentity(claims,"test"))}}};
    }
    private sealed class Writer:IDirectActivityAssignmentWriter
    {
        public Guid Actor{get;private set;} public Guid Student{get;private set;} public DirectAssignmentException? Error{get;init;}
        public Task<DirectConfirmationResult> ConfirmAsync(Guid actorId,Guid studentId,DirectSingleConfirmationInput input,CancellationToken token)
        {
            Actor=actorId;Student=studentId;if(Error is not null)throw Error;
            return Task.FromResult(new DirectConfirmationResult(studentId,"applied",null,"Asignado",[]));
        }
    }
}
