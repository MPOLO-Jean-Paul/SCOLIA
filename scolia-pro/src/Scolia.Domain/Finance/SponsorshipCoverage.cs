using Scolia.Domain.School;
using Scolia.Domain.Students;

namespace Scolia.Domain.Finance;

/// <summary>Un seul calcul pour les comptes, les listes et la validation des prises en charge.</summary>
public static class SponsorshipCoverage
{
    public static decimal AmountFor(FeeItem fee, Sponsorship sponsorship, bool wholeAmounts = true)
    {
        var amount = sponsorship.Mode switch
        {
            SponsorshipMode.Complete => fee.Amount,
            SponsorshipMode.PartielleMensuelle when fee.Kind == FeeKind.Mensualite =>
                sponsorship.Lines.Count > 0
                    ? sponsorship.Lines.FirstOrDefault(l => l.FeeItemId == fee.Id)?.Amount ?? 0m
                    : sponsorship.MonthlyAmount,
            // Le montant convenu est ce que la famille doit payer, pas ce que le garant verse.
            SponsorshipMode.PartielleResteMensuel when fee.Kind == FeeKind.Mensualite && sponsorship.IsActive
                && fee.DueDate >= sponsorship.EffectiveFrom =>
                Math.Max(0m, fee.Amount - sponsorship.MonthlyAmount),
            // A la fin de l'accord, ses mensualités déjà acquises sont conservées en montants (pas en %).
            SponsorshipMode.PartielleResteMensuel when !sponsorship.IsActive =>
                sponsorship.Lines.FirstOrDefault(l => l.FeeItemId == fee.Id)?.Amount ?? 0m,
            SponsorshipMode.Historique => fee.Amount * (sponsorship.Lines
                .FirstOrDefault(l => l.FeeItemId == fee.Id)?.Percent ?? 0m) / 100m,
            _ => 0m
        };
        return decimal.Round(Math.Max(0m, amount), wholeAmounts ? 0 : 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>Montant réellement couvert sans réduire un paiement déjà acquis.</summary>
    public static decimal EffectiveAmountFor(FeeItem fee, Sponsorship sponsorship, decimal alreadyPaid, bool wholeAmounts = true)
    {
        var amount = AmountFor(fee, sponsorship, wholeAmounts);
        var maximum = sponsorship.Mode is SponsorshipMode.Complete or SponsorshipMode.PartielleResteMensuel
            ? Math.Max(0m, fee.Amount - alreadyPaid) : fee.Amount;
        return Math.Clamp(amount, 0m, maximum);
    }

    /// <summary>
    /// Les encaissements existants restent acquis : une couverture complète couvre leur reste
    /// sans créer de solde négatif ou annuler un reçu. Les autres modes sont cumulatifs.
    /// </summary>
    public static decimal TotalFor(FeeItem fee, IEnumerable<Sponsorship> sponsorships,
        decimal alreadyPaid, bool wholeAmounts = true)
    {
        var active = sponsorships.Where(s => s.IsActive || s.Mode == SponsorshipMode.PartielleResteMensuel && s.Lines.Count > 0).ToList();
        if (active.Any(s => s.Mode == SponsorshipMode.Complete))
            return Math.Max(0m, fee.Amount - alreadyPaid);
        // Garder la sémantique historique : additionner d'abord les pourcentages
        // puis arrondir une seule fois (évite des écarts d'une unité).
        var oldPercent = active.Where(s => s.Mode == SponsorshipMode.Historique)
            .Sum(s => s.Lines.Where(l => l.FeeItemId == fee.Id).Sum(l => l.Percent));
        var oldAmount = decimal.Round(fee.Amount * oldPercent / 100m, wholeAmounts ? 0 : 2,
            MidpointRounding.AwayFromZero);
        var monthly = active.Where(s => s.Mode == SponsorshipMode.PartielleMensuelle)
            .Sum(s => AmountFor(fee, s, wholeAmounts));
        var legacy = Math.Clamp(oldAmount + monthly, 0m, Math.Max(0m, fee.Amount));
        var recurring = active.Where(s => s.Mode == SponsorshipMode.PartielleResteMensuel)
            .Sum(s => AmountFor(fee, s, wholeAmounts));
        // Ne jamais produire de crédit fictif : un versement préexistant (même supérieur
        // au nouveau forfait) reste acquis et diminue uniquement la part du garant.
        return legacy + Math.Min(recurring, Math.Max(0m, fee.Amount - alreadyPaid - legacy));
    }
}
