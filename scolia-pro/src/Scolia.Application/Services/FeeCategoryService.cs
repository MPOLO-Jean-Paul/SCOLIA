using Microsoft.EntityFrameworkCore;
using Scolia.Application.Abstractions;
using Scolia.Application.Dtos;
using Scolia.Domain.Common;
using Scolia.Domain.Finance;
using Scolia.Domain.School;

namespace Scolia.Application.Services;

/// <summary>
/// Catalogue des catégories de frais de l'établissement. Une catégorie n'existe que si elle a été créée ;
/// elle s'ajoute ensuite aux promotions avec son montant (modifiable par promotion).
/// Les mensualités ne sont pas une catégorie : elles restent obligatoires pour chaque promotion.
/// </summary>
public sealed class FeeCategoryService(IAppDbContext db, IWriteGate gate, IAuditLog audit)
{
    public async Task<IReadOnlyList<FeeCategoryDto>> ListAsync(CancellationToken ct = default)
    {
        var categories = await db.FeeCategories.AsNoTracking().OrderBy(c => c.Order).ThenBy(c => c.Name).ToListAsync(ct);
        var year = await db.AcademicYears.AsNoTracking().Where(y => y.IsCurrent).Select(y => (Guid?)y.Id).FirstOrDefaultAsync(ct);
        var usage = year is null ? [] : await (from f in db.FeeItems.AsNoTracking()
                                               join p in db.Promotions.AsNoTracking() on f.PromotionId equals p.Id
                                               where p.AcademicYearId == year && f.CategoryId != null
                                               group f by f.CategoryId into g
                                               select new { Id = g.Key!.Value, Count = g.Select(f => f.PromotionId).Distinct().Count() }).ToDictionaryAsync(x => x.Id, x => x.Count, ct);
        return categories.Select(c => ToDto(c, usage.GetValueOrDefault(c.Id))).ToList();
    }

    public static FeeCategoryDto ToDto(FeeCategory c, int promotions) => new(c.Id, c.Name, c.Amount, c.DueDate, c.IsActive, c.Order, promotions, c.Frequency.ToString(), c.InstallmentCount);

    public Task<FeeCategoryDto> UpsertAsync(Guid? id, FeeCategoryUpsert input, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        var school = await YearContext.SchoolAsync(db, ct);
        if (school.Governance == SchoolGovernanceKind.Public)
            throw new DomainException("fraisPublics",
                "Les frais publics nécessitent une décision réglementaire vérifiée. Le catalogue des tarifs privés n'est pas disponible ici.");
        var name = (input.Name ?? string.Empty).Trim();
        new ValidationBuilder()
            .Require(name.Length is > 0 and <= FeeCategory.MaxNameLength, "name", "Nommez la catégorie (80 caractères au plus), par exemple « Frais d'inscription ».")
            .Require(!TextKey.Normalize(name).StartsWith("MENSUALIT", StringComparison.Ordinal), "name",
                "La mensualité n'est pas une catégorie : elle se règle dans chaque promotion et reste obligatoire.")
            .ThrowIfInvalid();
        Money.EnsureValid(input.Amount, school.WholeAmountsOnly, "amount");
        var key = TextKey.Normalize(name);
        if (await db.FeeCategories.AnyAsync(c => c.NameKey == key && c.Id != id, ct))
            throw new ConflictException($"La catégorie « {name} » existe déjà.");

        var category = id is null
            ? new FeeCategory { Order = await db.FeeCategories.CountAsync(ct) + 1 }
            : await db.FeeCategories.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Catégorie de frais introuvable.");
        if (InstitutionProfiles.Canonicalize(school.InstitutionType) == InstitutionProfiles.SuperieurLmd &&
            (LmdInstallmentPlan.IsTranche(name) || (id is not null && LmdInstallmentPlan.IsTranche(category.Name))) &&
            (input.ApplyToPromotions || (id is not null && category.Name != name)))
            throw new DomainException("tranches", "Les tranches académiques se règlent séparément dans chaque promotion.");
        var frequency = input.Frequency is null ? category.Frequency : input.Frequency switch
        {
            "Fixed" => FeeFrequency.Fixed,
            "Monthly" => FeeFrequency.Monthly,
            _ => throw new DomainException("frequency", "Choisissez des frais fixes ou des frais mensuels."),
        };
        var count = input.InstallmentCount ?? (frequency == category.Frequency ? category.InstallmentCount : 1);
        if (count is < 1 or > FeeCategory.MaxInstallments || frequency == FeeFrequency.Monthly && count != 1)
            throw new DomainException("installmentCount", "Choisissez 1 à 5 échéances pour un frais fixe ; un frais mensuel suit le calendrier scolaire.");
        if (frequency == FeeFrequency.Monthly && input.DueDate is not null)
            throw new DomainException("dueDate", "Un frais mensuel reprend les échéances de l’année scolaire.");
        if (InstitutionProfiles.Canonicalize(school.InstitutionType) == InstitutionProfiles.SuperieurLmd &&
            LmdInstallmentPlan.IsTranche(name) && (frequency != FeeFrequency.Fixed || count != 1))
            throw new DomainException("tranches", "Les tranches académiques se règlent séparément dans chaque promotion.");
        if (id is not null && (frequency != category.Frequency || count != category.InstallmentCount ||
            IsRepeated(category) && input.Frequency is not null && input.DueDate != category.DueDate) &&
            await db.FeeItems.AnyAsync(f => f.CategoryId == category.Id, ct))
            throw new DomainException("frequency", "Cette catégorie est déjà appliquée. Créez une nouvelle catégorie pour changer sa fréquence sans modifier l’historique.");
        var renamed = id is not null && category.Name != name;
        var formerName = category.Name;
        category.Frequency = frequency;
        category.InstallmentCount = count;
        category.Name = name;
        category.NameKey = key;
        category.Amount = input.Amount;
        if (!IsRepeated(category) || input.Frequency is not null || id is null) category.DueDate = input.DueDate;
        category.IsActive = input.IsActive;
        if (id is null) db.FeeCategories.Add(category);

        // Le libellé des rubriques suit le nom de la catégorie dans les années ouvertes ; une année clôturée garde le sien.
        if (renamed)
            foreach (var item in await (from f in db.FeeItems
                                        join p in db.Promotions on f.PromotionId equals p.Id
                                        join y in db.AcademicYears on p.AcademicYearId equals y.Id
                                        where f.CategoryId == category.Id && y.Status != AcademicYearStatus.Closed
                                        select f).ToListAsync(ct))
                item.Label = item.Label.StartsWith(formerName + " · ", StringComparison.Ordinal)
                    ? name + item.Label[formerName.Length..] : name;

        var applied = 0;
        if (input.ApplyToPromotions && category.IsActive)
            applied = await ApplyAsync(category, ct);

        audit.Record(id is null ? "frais.categorie.creee" : "frais.categorie.modifiee", "CategorieFrais", category.Id.ToString(),
            $"Catégorie de frais « {name} » : {Money.Display(input.Amount, school.CurrencySymbol)}" +
            (applied > 0 ? $", appliquée à {applied} promotion(s)." : "."));
        await db.SaveChangesAsync(ct);
        var yearId = await db.AcademicYears.AsNoTracking().Where(y => y.IsCurrent).Select(y => (Guid?)y.Id).FirstOrDefaultAsync(ct);
        var promotionCount = yearId is null ? 0 : await (from f in db.FeeItems.AsNoTracking()
            join p in db.Promotions.AsNoTracking() on f.PromotionId equals p.Id
            where f.CategoryId == category.Id && p.AcademicYearId == yearId
            select p.Id).Distinct().CountAsync(ct);
        return ToDto(category, promotionCount);
    }, ct);

    /// <summary>Ajoute ou met à jour la catégorie dans toutes les promotions actives de l'année courante.</summary>
    private async Task<int> ApplyAsync(FeeCategory category, CancellationToken ct)
    {
        var year = await YearContext.CurrentAsync(db, ct);
        if (year.Status == AcademicYearStatus.Closed)
            throw new DomainException("annee", "Cette année scolaire est clôturée : les frais appliqués restent archivés.");
        var promotions = await db.Promotions.Include(p => p.Fees).Where(p => p.AcademicYearId == year.Id && p.IsActive).ToListAsync(ct);
        var itemIds = promotions.SelectMany(p => p.Fees).Where(f => f.CategoryId == category.Id).Select(f => f.Id).ToList();
        var paid = await PaidByItemAsync(db, itemIds, ct);
        foreach (var promotion in promotions)
            ApplySchedule(db, promotion, year, category, FeeKind.Autre, category.Amount, null, paid,
                promotion.Fees.Where(f => f.CategoryId == category.Id));
        return promotions.Count;
    }

    public static bool IsRepeated(FeeCategory category) =>
        category.Frequency == FeeFrequency.Monthly || category.InstallmentCount > 1;

    // Les frais du catalogue ont leur propre nature comptable, même quand ils suivent les mois.
    // Ne pas les marquer Mensualite ni leur assigner PeriodId : les rapports de mensualités et le lot restent inchangés.
    internal static IReadOnlyList<(string Label, DateOnly Due)> Schedule(FeeCategory category, AcademicYear year, DateOnly? due)
    {
        if (category.Frequency == FeeFrequency.Monthly)
            return year.Periods.OrderBy(p => p.Order).Select(p => ($"{category.Name} · {p.Name}", p.DueDate)).ToList();
        var first = due ?? DueDateIn(category, year);
        if (category.InstallmentCount <= 1) return [(category.Name, first)];
        var available = year.EndDate.DayNumber - first.DayNumber;
        if (first < year.StartDate || available < category.InstallmentCount - 1)
            throw new DomainException("dueDate", "Choisissez une première échéance qui laisse assez de jours dans l’année scolaire.");
        return Enumerable.Range(0, category.InstallmentCount).Select(i => (
            $"{category.Name} · échéance {i + 1}/{category.InstallmentCount}",
            first.AddDays((int)((long)available * i / (category.InstallmentCount - 1))))).ToList();
    }

    internal static void ApplySchedule(IAppDbContext db, Promotion promotion, AcademicYear year, FeeCategory category,
        FeeKind kind, decimal amount, DateOnly? due, IReadOnlyDictionary<Guid, decimal> paid,
        IEnumerable<FeeItem> assigned)
    {
        var items = assigned.OrderBy(f => f.DueDate).ThenBy(f => f.Order).ToList();
        var schedule = Schedule(category, year, due);
        if (items.Count != 0 && items.Count != schedule.Count)
            throw new DomainException("frequency", $"Le calendrier de « {category.Name} » ne correspond plus à cette promotion. Les échéances existantes sont conservées.");
        for (var i = 0; i < schedule.Count; i++)
        {
            var slot = schedule[i];
            if (items.Count == 0)
            {
                var item = new FeeItem
                {
                    PromotionId = promotion.Id, CategoryId = category.Id, Kind = kind, Label = slot.Label,
                    Amount = amount, DueDate = slot.Due, Order = 100 + promotion.Fees.Count,
                };
                promotion.Fees.Add(item);
                db.FeeItems.Add(item);
                continue;
            }
            var existing = items[i];
            EnsureNotBelowPaid(existing, amount, paid);
            existing.CategoryId = category.Id;
            existing.Amount = amount;
            // La promotion ne modifie pas la date ou le libellé des échéances récurrentes déjà créées.
            if (!IsRepeated(category))
            {
                existing.Label = slot.Label;
                existing.DueDate = slot.Due;
            }
        }
    }

    public Task DeleteAsync(Guid id, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        var category = await db.FeeCategories.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Catégorie de frais introuvable.");
        var items = await db.FeeItems.Where(f => f.CategoryId == id).ToListAsync(ct);
        var itemIds = items.Select(f => f.Id).ToList();
        if (itemIds.Count > 0 && (await db.ReceiptAllocations.AnyAsync(a => itemIds.Contains(a.FeeItemId), ct)
                                  || await db.SponsorshipLines.AnyAsync(l => itemIds.Contains(l.FeeItemId), ct)))
            throw new DomainException("categorie", $"« {category.Name} » a déjà été encaissée ou prise en charge : désactivez-la au lieu de la supprimer.");
        // Une année clôturée ne change plus : ses soldes ne doivent pas bouger après coup.
        var promotionIds = items.Select(f => f.PromotionId).Distinct().ToList();
        if (promotionIds.Count > 0 && await (from p in db.Promotions
                                             join y in db.AcademicYears on p.AcademicYearId equals y.Id
                                             where promotionIds.Contains(p.Id) && y.Status == AcademicYearStatus.Closed
                                             select p.Id).AnyAsync(ct))
            throw new DomainException("categorie", $"« {category.Name} » figure dans une année clôturée : désactivez-la au lieu de la supprimer.");
        db.FeeItems.RemoveRange(items);
        db.FeeCategories.Remove(category);
        audit.Record("frais.categorie.supprimee", "CategorieFrais", id.ToString(),
            $"Catégorie de frais « {category.Name} » supprimée ({items.Count} rubrique(s) non encaissée(s) retirée(s)).");
        await db.SaveChangesAsync(ct);
        return true;
    }, ct);

    /// <summary>Échéance d'une catégorie dans une année : sa date si elle tombe dans l'année, sinon la rentrée.</summary>
    public static DateOnly DueDateIn(FeeCategory category, AcademicYear year) =>
        category.DueDate is { } d && d >= year.StartDate && d <= year.EndDate ? d : year.StartDate;

    public static void EnsureNotBelowPaid(FeeItem item, decimal newAmount, IReadOnlyDictionary<Guid, decimal> paidByItem)
    {
        var maxPaid = paidByItem.GetValueOrDefault(item.Id);
        if (newAmount < maxPaid)
            throw new DomainException("montant", $"« {item.Label} » : un apprenant a déjà versé {Money.Number(maxPaid)}. Le montant ne peut pas être inférieur.");
    }

    /// <summary>Plus grand montant versé par une même inscription sur chaque rubrique.</summary>
    public static async Task<Dictionary<Guid, decimal>> PaidByItemAsync(IAppDbContext db, IReadOnlyCollection<Guid> itemIds, CancellationToken ct)
    {
        if (itemIds.Count == 0) return [];
        var rows = await (from a in db.ReceiptAllocations.AsNoTracking()
                          join r in db.Receipts.AsNoTracking() on a.ReceiptId equals r.Id
                          where itemIds.Contains(a.FeeItemId) && r.Status == OperationStatus.Valide
                          select new { a.FeeItemId, r.EnrollmentId, a.Amount }).ToListAsync(ct);
        return rows.GroupBy(r => r.FeeItemId).ToDictionary(g => g.Key, g => g.GroupBy(x => x.EnrollmentId).Max(e => e.Sum(x => x.Amount)));
    }
}
