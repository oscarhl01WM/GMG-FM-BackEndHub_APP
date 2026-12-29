namespace Hub.Business.RouteAssignments;

/// <summary>Crea y recupera revisiones calculadas y autorizadas por el servidor.</summary>
public sealed class DurableRoutePreviewService(
    RoutePreviewService previewService,
    IRoutePreviewRepository previews,
    IAssignmentBusinessContextSource businesses,
    IRouteAssignmentPreviewAuthorizer authorizer,
    IStudentRouteQuery? studentRoutes = null)
{
    public async Task<Guid> CreateAsync(RoutePreviewRequest request, DateTimeOffset createdAtUtc, CancellationToken cancellationToken)
    {
        if (studentRoutes is null) throw new RoutePreviewException("route_state_unavailable");
        var current = await studentRoutes.FindAsync(request.ActorId, request.StudentId, cancellationToken);
        if (current.Code != "ok") throw new RoutePreviewException("route_state_unavailable");
        var draft = await previewService.PreviewAsync(request, cancellationToken);
        draft = draft with { HasReviewedRoute = true, ReviewedRouteAssignmentId = current.Route?.RouteAssignmentId,
            ReviewedRouteAssignmentRevision = current.Route?.Version };
        var previewId = Guid.NewGuid();
        await previews.CreateAsync(previewId, request.ActorId, [draft], createdAtUtc, cancellationToken);
        return previewId;
    }

    public async Task<StoredRoutePreview?> FindAsync(Guid previewId, Guid actorId, CancellationToken cancellationToken)
    {
        var preview = await previews.FindAsync(previewId, actorId, cancellationToken);
        if (preview is null) return null;
        foreach (var draft in preview.Businesses)
        {
            var business = await businesses.FindCurrentAsync(actorId, draft.StudentId, cancellationToken);
            if (business is null || business.StudentId != draft.StudentId || string.IsNullOrWhiteSpace(business.Revision))
                throw new RoutePreviewException("business_unavailable");
            if (!await authorizer.CanReviewAsync(actorId, business, cancellationToken))
                throw new RoutePreviewException("permission_denied");
        }
        return preview;
    }
}
