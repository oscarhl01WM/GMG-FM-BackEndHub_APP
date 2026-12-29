using Hub.Business.Students;
using System.Net;

namespace Hub.Api.Students;

public sealed class StudentCrmRateLimitHandler(StudentCrmRateLimiter limiter, IServiceScopeFactory scopes, TimeProvider clock) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await limiter.WaitAsync(cancellationToken);
        var response = await base.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retry = response.Headers.RetryAfter?.Delta ??
                (response.Headers.RetryAfter?.Date is { } date ? date - clock.GetUtcNow() : TimeSpan.FromMinutes(2));
            if (retry < TimeSpan.Zero) retry = TimeSpan.Zero;
            try
            {
                await limiter.DeferAsync(retry, cancellationToken);
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IStudentCacheRepository>().DeferCrmRequestsAsync(retry, cancellationToken);
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }
        return response;
    }
}
