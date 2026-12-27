using Scolia.Domain.Common;

namespace Scolia.Domain.Academics;

/// <summary>Créneau hebdomadaire attaché à une attribution précise ; une réattribution exige un nouvel horaire.</summary>
public sealed class WeeklySlot : Entity
{
    public Guid AssignmentId { get; set; }
    public int Day { get; set; }
    public int StartMinute { get; set; }
    public int EndMinute { get; set; }
    public string? CancelReason { get; set; }
}
