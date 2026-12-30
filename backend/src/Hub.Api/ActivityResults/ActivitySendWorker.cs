using Hub.Business.ActivityResults;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Api.ActivityResults;

/// <summary>Despacha solicitudes durables sin depender de una pantalla o sesión abierta.</summary>
public sealed class ActivitySendWorker(IServiceScopeFactory scopes, ILogger<ActivitySendWorker> logger) : BackgroundService
{
    private readonly Dictionary<Guid, DateTimeOffset> retryAfter = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunSafelyAsync(RecoverStaleAsync, stoppingToken);
                await RunSafelyAsync(ProcessNextAsync, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            try { await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    private async Task RunSafelyAsync(Func<CancellationToken, Task> work, CancellationToken token)
    {
        try { await work(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { logger.LogWarning("No fue posible procesar una solicitud de envío de actividad."); }
    }

    private async Task RecoverStaleAsync(CancellationToken token)
    {
        using var scope = scopes.CreateScope();
        var safety = scope.ServiceProvider.GetRequiredService<IActivitySendSafetyPolicy>();
        if (!safety.HistoryVerified) return;
        var db = scope.ServiceProvider.GetRequiredService<HubDbContext>();
        var now = DateTimeOffset.UtcNow;
        foreach (var id in retryAfter.Where(item => item.Value <= now).Select(item => item.Key).ToArray()) retryAfter.Remove(id);
        var excluded = retryAfter.Keys.ToArray();
        var cutoff = now.AddMinutes(-5);
        var stale = await db.ActivitySendRequests.AsNoTracking().Where(item => item.State == "dispatching" && item.UpdatedAtUtc <= cutoff && !excluded.Contains(item.OperationId))
            .OrderBy(item => item.UpdatedAtUtc).Select(item => (Guid?)item.OperationId).FirstOrDefaultAsync(token);
        if (stale is not null)
        {
            try { await scope.ServiceProvider.GetRequiredService<SqlActivitySendDispatchStore>().MarkUncertainIfStaleAsync(stale.Value, cutoff, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch { retryAfter[stale.Value] = DateTimeOffset.UtcNow.AddMinutes(1); throw; }
        }
    }

    private async Task ProcessNextAsync(CancellationToken token)
    {
        using var scope = scopes.CreateScope();
        var safety = scope.ServiceProvider.GetRequiredService<IActivitySendSafetyPolicy>();
        if (!safety.Enabled || !safety.HistoryVerified) return;
        var now = DateTimeOffset.UtcNow;
        foreach (var id in retryAfter.Where(item => item.Value <= now).Select(item => item.Key).ToArray()) retryAfter.Remove(id);
        var excluded = retryAfter.Keys.ToArray();
        var db = scope.ServiceProvider.GetRequiredService<HubDbContext>();
        var next = await db.ActivitySendRequests.AsNoTracking().Where(item => item.State == "queued" && !excluded.Contains(item.OperationId))
            .OrderBy(item => item.AcceptedAtUtc).Select(item => (Guid?)item.OperationId).FirstOrDefaultAsync(token);
        if (next is null) return;
        try { await scope.ServiceProvider.GetRequiredService<ActivitySendProcessor>().ProcessAsync(next.Value, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch { retryAfter[next.Value] = DateTimeOffset.UtcNow.AddMinutes(1); throw; }
    }
}
