using Scolia.Domain.Common;

namespace Scolia.Domain.Finance;

/// <summary>Enveloppe annuelle d'une catégorie de dépenses ; indépendante du registre comptable.</summary>
public sealed class ExpenseBudget : Entity
{
    public Guid AcademicYearId { get; set; }
    public string Category { get; set; } = string.Empty;
    public string CategoryKey { get; set; } = string.Empty;
    public decimal Amount { get; set; }

    public static string Key(string category) => category.Trim().ToUpperInvariant();
}
