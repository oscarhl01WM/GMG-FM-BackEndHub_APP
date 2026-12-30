using System.Text.Json;
using Hub.Business.ActivityResults;
using Hub.Business.Identity;
using Hub.Models.RouteAssignments;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.ActivityResults;

/// <summary>Prepara resultado y revisión dentro de la transacción de autorización existente.</summary>
public sealed class ActivityResultRepository(HubDbContext db, ISyncEvidenceReader evidenceReader, IClock clock) : IActivityResultRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public Task<Guid?> FindStudentIdAsync(Guid assignmentId, CancellationToken cancellationToken) =>
        db.ActivityAssignments.AsNoTracking().Where(row => row.Id == assignmentId)
            .Select(row => (Guid?)row.StudentId).SingleOrDefaultAsync(cancellationToken);
    public async Task<ActivityResultSaved> StageAsync(ActivityResultWrite request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Se requiere una transacción SQL Server autorizada.");
        if (request.StudentId == Guid.Empty || request.AssignmentId == Guid.Empty || request.ActorId == Guid.Empty)
            throw new ActivityResultWriteException("invalid_input");
        // RUT-03 serializa los cambios de asignación por negocio antes de acceder a la asignación.
        var student = await db.Students.FromSqlInterpolated(
            $"SELECT * FROM [STUDENT] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {request.StudentId}")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (student is null) throw new ActivityResultWriteException("not_found");
        var assignment = await db.ActivityAssignments.FromSqlInterpolated(
            $"SELECT * FROM [ACTIVITY_ASSIGNMENT] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {request.AssignmentId}")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (assignment is null || assignment.StudentId != request.StudentId) throw new ActivityResultWriteException("not_found");
        if (assignment.Status != (int)ActivityAssignmentStatus.Active) throw new ActivityResultWriteException("assignment_retired");
        var configuration = AssignmentResultConfiguration.Read(assignment.CriterionSnapshot, assignment.TemplateSnapshot);
        var result = await db.ActivityResults.FromSqlInterpolated(
            $"SELECT * FROM [ACTIVITY_RESULT] WITH (UPDLOCK, HOLDLOCK) WHERE [AssignmentId] = {request.AssignmentId}")
            .SingleOrDefaultAsync(cancellationToken);
        if (!ActivityResultWriteGuards.VersionMatches(request.Version, result?.Version))
            throw new ActivityResultWriteException("result_version_conflict");
        var previous = result is null ? ActivityResultValueFactory.Empty(configuration) :
            JsonSerializer.Deserialize<ActivityResultValues>(result.Values, JsonOptions) ?? throw new InvalidOperationException("Resultado persistido inválido.");
        var evidence = await evidenceReader.ReadAsync(request.AssignmentId, cancellationToken);
        if (result is null && (evidence.Status == SyncEvidenceStatus.Confirmed || evidence.HasTemporaryProtection))
            throw new InvalidOperationException("El resultado confirmado no está disponible.");
        var evaluation = ActivityResultEvaluationService.Evaluate(request.AssignmentId, configuration, previous, request.Values,
            evidence, request.CorrectionConfirmed);
        // La comparación ocurre bajo el mismo bloqueo y después de validar permisos, versión y evidencia.
        if (result is not null && request.SkipIfUnchanged && ActivityResultWriteGuards.ValuesMatch(previous, request.Values))
            return new(result.Id, result.Version.ToString("D"), evaluation, previous, evidence.Evidence is not null,
                evidence.Evidence?.ConfirmedAt, evidence.Evidence?.SentFieldIds ?? [], true);
        var json = JsonSerializer.Serialize(request.Values, JsonOptions);
        if (result is null)
        {
            result = new ActivityResultRow { Id = Guid.NewGuid(), AssignmentId = request.AssignmentId };
            db.ActivityResults.Add(result);
        }
        result.Version = Guid.NewGuid();
        result.Values = json;
        result.CriterionState = evaluation.CriterionState;
        result.IsComplete = evaluation.WouldComplete;
        db.ActivityResultRevisions.Add(new ActivityResultRevisionRow
        {
            Id = Guid.NewGuid(), ResultId = result.Id, ActorId = request.ActorId,
            CreatedAtUtc = clock.UtcNow.ToUniversalTime(), Values = json
        });
        // El autorizador confirma ambas filas y el evento de seguridad conjuntamente.
        return new(result.Id, result.Version.ToString("D"), evaluation, request.Values, evidence.Evidence is not null,
            evidence.Evidence?.ConfirmedAt, evidence.Evidence?.SentFieldIds ?? []);
    }

}
