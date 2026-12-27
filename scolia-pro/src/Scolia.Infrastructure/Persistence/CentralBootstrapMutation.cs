namespace Scolia.Infrastructure.Persistence;

/// <summary>Capture locale opt-in : ne confère aucune autorité centrale et n'émet aucune requête réseau.</summary>
public sealed record CentralBootstrapCaptureOptions(bool Enabled);

public enum CentralBootstrapMutationKind { SchoolCreated = 1, SchoolConfigurationChanged = 2, AccountCreated = 3, AccountChanged = 4, AccountRemoved = 5, AcademicYearChanged = 6 }

/// <summary>Outbox atomique du serveur scolaire. Références stables et révision uniquement.
/// Les identités, mots de passe, vérificateurs, stamps et données élèves ne sont jamais dupliqués ici.
/// L'ordre local est attribué sous WriteGate au même commit que l'entité et son audit.</summary>
public sealed class CentralBootstrapMutation
{
    public long Sequence { get; set; }
    public Guid OperationId { get; set; } = Guid.CreateVersion7();
    public Guid SchoolId { get; set; }
    public Guid SubjectId { get; set; }
    public long Revision { get; set; }
    public CentralBootstrapMutationKind Kind { get; set; }
    public DateTime CreatedUtc { get; set; }
}
