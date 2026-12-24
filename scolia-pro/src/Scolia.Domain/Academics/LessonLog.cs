using Scolia.Domain.Common;

namespace Scolia.Domain.Academics;

/// <summary>Trace d'une séance effectivement assurée, indépendante des cotes.</summary>
public sealed class LessonLog : Entity
{
    public Guid CourseId { get; set; }
    public Guid TeacherId { get; set; }
    public DateOnly Date { get; set; }
    public int Minutes { get; set; }
    public string Topic { get; set; } = string.Empty;
}
