using System.Security.Claims;
using System.Text.Json;
using Hub.Api.Controllers;
using Hub.Api.Reports;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Hub.Business.Reports;
using Hub.Business.Students;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class ReportExportControllerTests
{
    [Theory]
    [InlineData("student-route-progress")]
    [InlineData("activity-tracking")]
    [InlineData("student-activity-results")]
    public async Task ReturnsExcelForEachReport(string report)
    {
        var service = new Exporter();
        var controller = Create(service);
        var response = await controller.Export(report, new ReportExportRequest(new Dictionary<string, JsonElement>(), ["route"], false), default);
        var file = Assert.IsType<FileContentResult>(response);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", file.ContentType);
        Assert.Equal(new byte[] { 1, 2, 3 }, file.FileContents);
        Assert.Equal("private, no-store", controller.Response.Headers.CacheControl.ToString());
        Assert.Equal(report, service.Report);
        Assert.Equal(new[] { "route" }, service.Columns);
    }
    [Fact]
    public async Task PartialResultReturnsWarningWithoutFile()
    {
        var controller = Create(new Exporter { Error = new ReportExportPartialException() });
        var response = await controller.Export("activity-tracking", new ReportExportRequest(new Dictionary<string, JsonElement>(), ["route"], false), default);
        var conflict = Assert.IsType<ConflictObjectResult>(response);
        Assert.Contains("export_partial_confirmation_required", JsonSerializer.Serialize(conflict.Value));
    }
    [Fact]
    public async Task PendingResultSetsRetryHeader()
    {
        var controller = Create(new Exporter { Error = new StudentCachePendingException() });
        var response = await controller.Export("activity-tracking", new ReportExportRequest(new Dictionary<string, JsonElement>(), ["route"], false), default);
        Assert.Equal(202, Assert.IsType<ObjectResult>(response).StatusCode);
        Assert.Equal("2", controller.Response.Headers.RetryAfter.ToString());
    }
    [Fact]
    public async Task InvalidRequestIsRejected()
    {
        var service = new Exporter();
        var controller = Create(service);
        var response = await controller.Export("unknown", new ReportExportRequest(new Dictionary<string, JsonElement>(), ["route"], false), default);
        Assert.IsType<NotFoundResult>(response);
        Assert.Null(service.Report);
    }
    [Fact]
    public async Task ReturnsExpectedErrorsWithoutAFile()
    {
        var request = new ReportExportRequest(new Dictionary<string, JsonElement>(), ["route"], false);
        var invalid = await Create(new Exporter { Error = new ArgumentException() }).Export("activity-tracking", request, default);
        Assert.IsType<BadRequestObjectResult>(invalid);
        var forbidden = await Create(new Exporter { Error = new UnauthorizedAccessException() }).Export("activity-tracking", request, default);
        Assert.IsType<ForbidResult>(forbidden);
        var empty = await Create(new Exporter { Error = new ReportExportEmptyException() }).Export("activity-tracking", request, default);
        Assert.Contains("export_empty", JsonSerializer.Serialize(Assert.IsType<ConflictObjectResult>(empty).Value));
        var invalidValue = await Create(new Exporter { Error = new ReportExportValueException("sintético") }).Export("activity-tracking", request, default);
        Assert.IsType<UnprocessableEntityObjectResult>(invalidValue);
        var unavailable = await Create(new Exporter { Error = new StudentCacheUnavailableException() }).Export("activity-tracking", request, default);
        Assert.Equal(503, Assert.IsType<ObjectResult>(unavailable).StatusCode);
    }
    [Fact]
    public void EndpointRequiresExistingRolesAndDoesNotCache()
    {
        var authorization = Assert.Single(typeof(ReportExportController).GetCustomAttributes(typeof(AuthorizeAttribute), false).Cast<AuthorizeAttribute>());
        Assert.Contains("SuperAdmin", authorization.Roles);
        Assert.Contains("Coordination", authorization.Roles);
        var caching = Assert.Single(typeof(ReportExportController).GetCustomAttributes(typeof(ResponseCacheAttribute), false).Cast<ResponseCacheAttribute>());
        Assert.True(caching.NoStore);
    }
    private static ReportExportController Create(Exporter exporter)
    {
        var controller = new ReportExportController(exporter);
        var context = new DefaultHttpContext();
        context.RequestServices = new ServiceCollection().AddLogging().AddControllers().Services.BuildServiceProvider();
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())], "test"));
        controller.ControllerContext = new ControllerContext { HttpContext = context };
        return controller;
    }
    private sealed class Exporter : IReportExportService
    {
        public Exception? Error { get; init; }
        public string? Report { get; private set; }
        public IReadOnlyList<string> Columns { get; private set; } = [];
        public Task<byte[]> ExportAsync(Guid actorId, string report, IReadOnlyDictionary<string, JsonElement> filters,
            IReadOnlyList<string> columnIds, bool acceptPartial, CancellationToken token)
        {
            if (Error is not null) throw Error;
            Report = report; Columns = columnIds; return Task.FromResult(new byte[] { 1, 2, 3 });
        }
    }
}
