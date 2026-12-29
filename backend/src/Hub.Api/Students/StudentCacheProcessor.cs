using Hub.Business.Students;
using Microsoft.Extensions.Options;

namespace Hub.Api.Students;

/// <summary>Servicio alojado por la API; no depende del worker de sincronización.</summary>
public sealed class StudentCacheProcessor(IServiceScopeFactory scopes, IOptions<StudentCacheOptions> settings,
    StudentCrmRateLimiter limiter, ILogger<StudentCacheProcessor> logger) : BackgroundService
{
    private readonly Guid holder = Guid.NewGuid();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var options = settings.Value;
        if (!options.IsValid()) throw new InvalidOperationException("Configuración de caché inválida.");
        StudentCacheLeaseToken? lease = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var repository = scope.ServiceProvider.GetRequiredService<IStudentCacheRepository>();
                lease = lease is null
                    ? await repository.AcquireLeaseAsync(holder, TimeSpan.FromSeconds(options.LeaseSeconds), stoppingToken)
                    : await repository.RenewLeaseAsync(holder, lease.Generation, TimeSpan.FromSeconds(options.LeaseSeconds), stoppingToken);
                if (lease is null)
                {
                    await Task.Delay(TimeSpan.FromSeconds(options.PollSeconds), stoppingToken);
                    continue;
                }
                var schedule = await repository.ScheduleDueAsync(holder, lease.Generation, options.IntervalHours, options.QueueCapacity, stoppingToken);
                if (schedule == StudentCacheScheduleResult.LeaseLost) { lease = null; continue; }
                var work = await repository.ClaimWorkAsync(holder, lease.Generation, options.MaxAttempts, stoppingToken);
                if (work is null)
                {
                    await limiter.WaitForSpacingAsync(stoppingToken);
                    await repository.ReleaseLeaseAsync(holder, lease.Generation, stoppingToken);
                    lease = null;
                    await Task.Delay(TimeSpan.FromSeconds(options.PollSeconds), stoppingToken);
                    continue;
                }
                logger.LogInformation("Inicio de actualización de caché de estudiantes.");
                using var runCancellation = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                using var renewalCancellation = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                var renewal = RenewWhileRunningAsync(lease.Generation, options, runCancellation, renewalCancellation.Token);
                try
                {
                    var runner = scope.ServiceProvider.GetRequiredService<StudentCacheWorkRunner>();
                    var published = await runner.RunAsync(work, lease, runCancellation.Token);
                    if (!published) { lease = null; logger.LogWarning("No se pudo cerrar una actualización de caché."); }
                    else logger.LogInformation("Actualización de caché terminada: {State}, procesados {Processed}, exitosos {Succeeded}, fallidos {Failed}.",
                        work.State, work.ProcessedCount, work.SucceededCount, work.FailedCount);
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                    lease = null;
                    logger.LogWarning("Se interrumpió una actualización de caché al perder la coordinación.");
                }
                finally
                {
                    renewalCancellation.Cancel();
                    try { await renewal; } catch (OperationCanceledException) when (renewalCancellation.IsCancellationRequested) { }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception)
            {
                lease = null;
                logger.LogWarning("No fue posible procesar la caché de estudiantes; se reintentará.");
                try { await Task.Delay(TimeSpan.FromSeconds(options.PollSeconds), stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            }
        }
    }

    private async Task RenewWhileRunningAsync(long generation, StudentCacheOptions options,
        CancellationTokenSource runCancellation, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(options.RenewalSeconds), cancellationToken);
                await using var scope = scopes.CreateAsyncScope();
                var repository = scope.ServiceProvider.GetRequiredService<IStudentCacheRepository>();
                if (await repository.RenewLeaseAsync(holder, generation, TimeSpan.FromSeconds(options.LeaseSeconds), cancellationToken) is null)
                {
                    runCancellation.Cancel();
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception) { runCancellation.Cancel(); }
    }
}
