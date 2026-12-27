namespace Scolia.Domain.School;

// Contrat partagé par l'API et ses clients natifs : le catalogue est calculé côté serveur,
// et seules les correspondances explicitement choisies et l'empreinte d'aperçu sont reçues.
public sealed record ItmCatalogSelection(Guid PromotionId, string SectionCode, string Approach);
public sealed record ItmCatalogRequest(IReadOnlyList<ItmCatalogSelection> Selections, string? PreviewToken = null);
public sealed record ItmCatalogCoursePreview(int Number, string Name, decimal Coefficient, decimal Hours, decimal MaxScore,
    string Semester, string? ProgramType, string Status, string? Detail, Guid? ExistingId);
public sealed record ItmCatalogPromotionPreview(Guid PromotionId, string Code, string Name, string? HistoricalSection, int Level,
    string SectionCode, string Approach, bool WillClassify, bool IsBlocked, string? ProgramReference, string? Warning,
    IReadOnlyList<ItmCatalogCoursePreview> Courses);
public sealed record ItmCatalogPreview(Guid AcademicYearId, string Year, string Token, IReadOnlyList<ItmCatalogPromotionPreview> Promotions)
{
    public int NewCourses => Promotions.Sum(p => p.Courses.Count(c => c.Status == "Ajouter"));
    public int Existing => Promotions.Sum(p => p.Courses.Count(c => c.Status == "Présent"));
    public int Conflicts => Promotions.Sum(p => p.Courses.Count(c => c.Status is "Conflit" or "Bloqué"));
    public int Classifications => Promotions.Count(p => p.WillClassify);
    public bool HasChanges => NewCourses + Classifications > 0;
}
