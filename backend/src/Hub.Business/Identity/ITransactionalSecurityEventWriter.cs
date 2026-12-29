using Hub.Models.Identity;

namespace Hub.Business.Identity;

/// <summary>Prepara un evento para guardarlo junto con la mutación en una transacción existente.</summary>
public interface ITransactionalSecurityEventWriter
{
    /// <summary>No llama a SaveChanges; el llamador conserva la responsabilidad de commit y rollback.</summary>
    void Stage(SecurityEvent securityEvent);
}
