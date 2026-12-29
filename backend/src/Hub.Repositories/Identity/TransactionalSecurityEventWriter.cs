using Hub.Business.Identity;
using Hub.Models.Identity;
using Hub.Repositories.Persistence;

namespace Hub.Repositories.Identity;

/// <summary>Agrega un evento al contexto sin anticipar el guardado de otras entidades.</summary>
public sealed class TransactionalSecurityEventWriter(HubDbContext db) : ITransactionalSecurityEventWriter
{
    public void Stage(SecurityEvent securityEvent)
    {
        ArgumentNullException.ThrowIfNull(securityEvent);
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Se requiere una transacción explícita para registrar la auditoría.");
        securityEvent.ValidateForWrite();
        db.SecurityEvents.Add(securityEvent);
    }
}
