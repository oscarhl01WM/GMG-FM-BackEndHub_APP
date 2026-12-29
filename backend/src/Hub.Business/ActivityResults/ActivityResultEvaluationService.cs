namespace Hub.Business.ActivityResults;

/// <summary>Aplica la misma evaluación y protección en la preevaluación y el guardado.</summary>
public static class ActivityResultEvaluationService
{
    public static ActivityResultEvaluation Evaluate(Guid assignmentId, AssignmentResultConfiguration configuration,
        ActivityResultValues previous, ActivityResultValues proposed, SyncEvidenceReadResult evidence, bool correctionConfirmed)
    {
        var evaluation = ActivityResultEvaluator.Evaluate(configuration, proposed, previous);
        if (!ActivityResultProtectionPolicy.CanApply(assignmentId, evidence, previous, proposed, correctionConfirmed))
            throw new ActivityResultWriteException("correction_confirmation_required");
        return evaluation;
    }
}