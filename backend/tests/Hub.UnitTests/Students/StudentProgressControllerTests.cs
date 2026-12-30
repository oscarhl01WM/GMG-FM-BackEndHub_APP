using System.Security.Claims;
using Hub.Api.Controllers;
using Hub.Business.Students;
using Hub.Models.Enums;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Hub.UnitTests.Students;

public sealed class StudentProgressControllerTests
{
    [Fact]
    public async Task PassesInclusiveProgressRangeAndPreservesTrackingFilter()
    {
        var directory = new Directory();
        var controller = Controller(directory);
        var response = await controller.List(filters: new() { ["trackingStatus"] = "Verde" },
            progressMin: "33.33", progressMax: "33.34");
        Assert.IsType<OkObjectResult>(response);
        Assert.Equal(new StudentProgressRange(33.33m, 33.34m), directory.Range);
        Assert.Equal("Verde", directory.Filters!["trackingStatus"]);
    }

    [Theory]
    [InlineData("-1", null)]
    [InlineData("100.01", null)]
    [InlineData("1.001", null)]
    [InlineData("1e2", null)]
    [InlineData("2", "1")]
    [InlineData("", null)]
    public async Task RejectsInvalidProgressRanges(string? min, string? max)
    {
        var directory = new Directory();
        var response = await Controller(directory).List(progressMin: min, progressMax: max);
        Assert.IsType<BadRequestObjectResult>(response);
        Assert.False(directory.Called);
    }

    [Fact]
    public async Task RejectsRepeatedProgressParameters()
    {
        var directory = new Directory();
        var controller = Controller(directory);
        controller.HttpContext.Request.QueryString = new QueryString("?progressMin=0&progressMin=20");
        Assert.IsType<BadRequestObjectResult>(await controller.List(progressMin: "0"));
        Assert.False(directory.Called);
    }

    private static StudentsController Controller(IStudentDirectoryService directory)
    {
        var controller = new StudentsController(directory);
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext
        { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new Claim(ClaimTypes.Role, nameof(UserRole.SuperAdmin))], "test")) } };
        return controller;
    }

    private sealed class Directory : IStudentDirectoryService
    {
        public StudentProgressRange? Range { get; private set; }
        public IReadOnlyDictionary<string, string>? Filters { get; private set; }
        public bool Called { get; private set; }
        public Task<StudentDirectoryPage> ListAsync(Guid actorId, UserRole role, string state, int page,
            IReadOnlyDictionary<string, string>? filters, string? coordination, string? email, CancellationToken token) =>
            ListAsync(actorId, role, state, page, filters, coordination, email, null, token);
        public Task<StudentDirectoryPage> ListAsync(Guid actorId, UserRole role, string state, int page,
            IReadOnlyDictionary<string, string>? filters, string? coordination, string? email,
            StudentProgressRange? range, CancellationToken token)
        {
            Called = true; Range = range; Filters = filters;
            return Task.FromResult(new StudentDirectoryPage([], page, 0, 0, [], null));
        }
        public Task<StudentProfileItem?> GetAsync(Guid actorId, Guid studentId, CancellationToken token) => Task.FromResult<StudentProfileItem?>(null);
    }
}
