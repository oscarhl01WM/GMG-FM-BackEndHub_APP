using Hub.Api.ActivityTypes;
using Hub.Api.Controllers;
using Hub.Business.ActivityTypes;
using Hub.Business.RouteAssignments;
using Hub.Business.Students;
using Microsoft.AspNetCore.Authorization;
using Xunit;

namespace Hub.UnitTests.Students;

public sealed class StudentCacheScopeTests
{
    [Fact]
    public void OrdinaryDirectoryUsesCacheAndDoesNotInjectCrmReaders()
    {
        var parameters = Assert.Single(typeof(CachedStudentDirectoryService).GetConstructors()).GetParameters().Select(x => x.ParameterType).ToArray();
        Assert.Contains(typeof(StudentCacheService), parameters);
        Assert.DoesNotContain(typeof(IStudentCrmBatchReader), parameters);
        Assert.DoesNotContain(typeof(IStudentCrmOwnerReader), parameters);
        var program = File.ReadAllText(FindProgram());
        Assert.Contains("AddScoped<IStudentDirectoryService, CachedStudentDirectoryService>", program);
        Assert.DoesNotContain("AddScoped<IStudentProfileReader>", program);
        Assert.DoesNotContain("AddScoped<IStudentStateReader>", program);
        Assert.DoesNotContain("AddScoped<IStudentOwnerLookup>", program);
    }

    [Fact]
    public void ReportCacheReaderDoesNotDependOnDirectCrmReaders()
    {
        var parameters = Assert.Single(typeof(StudentCacheService).GetConstructors()).GetParameters()
            .Select(parameter => parameter.ParameterType).ToArray();
        Assert.DoesNotContain(typeof(IStudentCrmBatchReader), parameters);
        Assert.DoesNotContain(typeof(IStudentCrmOwnerReader), parameters);
        Assert.DoesNotContain(typeof(IStudentProfileReader), parameters);
        Assert.DoesNotContain(typeof(IStudentStateReader), parameters);
    }

    [Fact]
    public void MetadataClientDoesNotUseStudentCacheAndDirectReadRequiresSuperAdmin()
    {
        Assert.True(typeof(IActivityTypePropertyReader).IsAssignableFrom(typeof(HubSpotPropertyClient)));
        Assert.False(typeof(IStudentCrmBatchReader).IsAssignableFrom(typeof(HubSpotPropertyClient)));
        var method = typeof(StudentsController).GetMethod(nameof(StudentsController.ReadDirectly))!;
        var authorization = Assert.Single(method.GetCustomAttributes(typeof(AuthorizeAttribute), false).Cast<AuthorizeAttribute>());
        Assert.Equal("SuperAdmin", authorization.Roles);
    }

    [Fact]
    public void AssignmentReadersUseCacheWithoutDirectStudentCrmReaders()
    {
        foreach (var type in new[] { typeof(RouteSelectionSource), typeof(AssignmentBusinessContextSource), typeof(RouteAssignmentReviewService) })
        {
            var parameters = Assert.Single(type.GetConstructors()).GetParameters().Select(parameter => parameter.ParameterType).ToArray();
            Assert.Contains(typeof(StudentCacheService), parameters);
            Assert.DoesNotContain(typeof(IStudentStateReader), parameters);
            Assert.DoesNotContain(typeof(IStudentProfileReader), parameters);
            Assert.DoesNotContain(typeof(IStudentCrmBatchReader), parameters);
            Assert.DoesNotContain(typeof(IStudentCrmOwnerReader), parameters);
        }
    }

    private static string FindProgram()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "src", "Hub.Api", "Program.cs");
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException("No se encontró el código de composición de la API.");
    }
}
