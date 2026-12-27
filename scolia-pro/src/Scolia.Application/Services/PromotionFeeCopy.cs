using Scolia.Domain.Common;
using Scolia.Domain.School;

namespace Scolia.Application.Services;

/// <summary>Paramètres d'une nouvelle promotion, jamais les écritures financières de l'ancienne année.</summary>
internal static class PromotionFeeCopy
{
    internal static void Into(Promotion source, AcademicYear sourceYear, Promotion target, AcademicYear targetYear,
        IReadOnlyDictionary<Guid, FeeCategory> categories)
    {
        // Monthly ledger remains attached exclusively to the target calendar's real period IDs.
        var monthly = source.Fees.Where(f => f.Kind == FeeKind.Mensualite).Select(f => f.Amount).DefaultIfEmpty(0).Max();
        if (monthly > 0)
            target.Fees.AddRange(SchoolService.MonthlyFees(target.Id, targetYear, monthly));

        var order = 100;
        var nonMonthly = source.Fees.Where(f => f.Kind != FeeKind.Mensualite).OrderBy(f => f.Order).ThenBy(f => f.DueDate).ToList();
        var processed = new HashSet<Guid>();
        foreach (var fee in nonMonthly)
        {
            if (fee.CategoryId is not { } id)
            {
                Add(fee.Kind, null, fee.Label, fee.Amount, MapDate(fee.DueDate, sourceYear, targetYear));
                continue;
            }
            if (!categories.TryGetValue(id, out var category))
                throw new DomainException("frais", $"La catégorie de « {fee.Label} » est introuvable. Corrigez la grille avant de copier la promotion.");
            // Une catégorie désactivée conserve ses anciennes échéances, mais ne crée pas de nouvelle dette.
            if (!category.IsActive || !processed.Add(id)) continue;
            var old = nonMonthly.Where(f => f.CategoryId == id).OrderBy(f => f.DueDate).ThenBy(f => f.Order).ToList();
            var first = old[0];
            var due = MapDate(first.DueDate, sourceYear, targetYear);
            if (category.Frequency == FeeFrequency.Fixed && category.InstallmentCount > 1)
            {
                var latestStart = targetYear.EndDate.AddDays(-(category.InstallmentCount - 1));
                if (latestStart < targetYear.StartDate)
                    throw new DomainException("frais", $"Le calendrier cible est trop court pour « {category.Name} ».");
                if (due > latestStart) due = targetYear.StartDate; // Conserver un étalement réel plutôt que regrouper les échéances en fin d’année.
            }
            var slots = FeeCategoryService.Schedule(category, targetYear, due);
            for (var i = 0; i < slots.Count; i++)
            {
                // Le tarif effectivement défini sur la promotion prime sur le catalogue.
                // Les montants par échéance déjà distincts sont conservés par ordinal ;
                // un calendrier plus long prolonge le dernier tarif connu.
                var prior = old[Math.Min(i, old.Count - 1)];
                Add(prior.Kind, id, slots[i].Label, prior.Amount, slots[i].Due);
            }
        }

        void Add(FeeKind kind, Guid? categoryId, string label, decimal amount, DateOnly date) =>
            target.Fees.Add(new FeeItem
            {
                PromotionId = target.Id, Kind = kind, CategoryId = categoryId, Label = label,
                Amount = amount, DueDate = date, Order = order++,
                // Les catégories ne sont pas des mensualités du registre. Même les
                // récurrentes gardent PeriodId null (cf. FeeCategoryService.Schedule).
            });
    }

    /// <summary>Préserve le mois relatif à la rentrée et le jour lorsque possible, même si le calendrier change.</summary>
    private static DateOnly MapDate(DateOnly due, AcademicYear source, AcademicYear target)
    {
        var months = (target.StartDate.Year - source.StartDate.Year) * 12 + target.StartDate.Month - source.StartDate.Month;
        var mapped = due.AddMonths(months);
        return mapped < target.StartDate ? target.StartDate : mapped > target.EndDate ? target.EndDate : mapped;
    }
}
