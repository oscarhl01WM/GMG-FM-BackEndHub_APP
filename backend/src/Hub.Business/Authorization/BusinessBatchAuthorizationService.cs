namespace Hub.Business.Authorization;

public sealed record BusinessBatchAuthorizationResult(Guid? BusinessId, AuthorizationDecision Decision);

public sealed class BusinessBatchAuthorizationService(BusinessAuthorizationService authorization)
{
    public async Task<IReadOnlyList<BusinessBatchAuthorizationResult>> AuthorizeAsync(
        IEnumerable<BusinessAuthorizationContext> contexts,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        var items = new List<BusinessAuthorizationContext>();
        foreach (var context in contexts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(context);
            items.Add(context);
        }
        if (items.Count > 0 && items.All(item => item.Action == ProtectedBusinessAction.Read &&
                item.ActorAccountId == items[0].ActorAccountId && item.OwnerAccountId is null))
            return await authorization.AuthorizeReadBatchAsync(items, cancellationToken);
        var results = new List<BusinessBatchAuthorizationResult>();
        foreach (var context in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var decision = await authorization.AuthorizeAsync(context, cancellationToken);
            results.Add(new BusinessBatchAuthorizationResult(context.BusinessId, decision));
        }
        return results;
    }
}
