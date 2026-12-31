namespace Hub.Business.DirectActivityAssignments;

/// <summary>Coordina el intento síncrono con el escritor individual; conserva resultados solo en memoria.</summary>
public sealed class DirectActivityAssignmentBatchService(DirectActivityAssignmentService assignments)
{
    public async Task<DirectBatchConfirmationResult> ConfirmAsync(Guid actorId, DirectBatchConfirmationInput input, CancellationToken token)
    {
        if (actorId == Guid.Empty) throw new DirectAssignmentException("session_invalid", DirectFailureScope.Session);
        DirectAssignmentInput.RequireBatch(input);
        var items = new List<DirectConfirmationResult>();
        foreach (var business in input.Businesses)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                items.Add(await assignments.ConfirmAsync(actorId, business.StudentId,
                    new(input.Activities, business.ExpectedReviewVersion), token));
            }
            catch (DirectAssignmentException error)
            {
                if (error.OutcomeUnknown) throw;
                if (items.Count == 0 && error.Scope is DirectFailureScope.Shared or DirectFailureScope.Session) throw;
                items.Add(new(business.StudentId, error.MutationStarted ? "failed" : "skipped", error.Code,
                    "No se aplicaron actividades a este negocio.", []));
                if (error.StopsBatch)
                    return new(items, true, error.Code, "Se detuvo el intento. Los cambios confirmados previamente se conservan.");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception)
            {
                // Un proveedor que no entregó certeza explícita pudo haber confirmado antes de fallar.
                throw new DirectAssignmentException("outcome_unknown", DirectFailureScope.Shared, true);
            }
        }
        return new(items, false, null, "Terminó el intento. Revisa el resultado de cada negocio.");
    }
}
