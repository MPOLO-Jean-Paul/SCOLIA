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
    /// <summary>Null pour le modèle récurrent historique ; lundi local pour un horaire daté.</summary>
    public DateOnly? WeekStart { get; set; }
    public string? Room { get; set; }
    /// <summary>Une seule prestation physique, même si plusieurs promotions y assistent.</summary>
    public Guid? JointSessionId { get; set; }
    public Scolia.Domain.Deliberation.CourseSemester? PlanningSemester { get; set; }
}
