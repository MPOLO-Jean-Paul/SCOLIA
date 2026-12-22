using Microsoft.EntityFrameworkCore;
using Scolia.Application.Abstractions;
using Scolia.Application.Dtos;
using Scolia.Domain.Common;
using Scolia.Domain.Finance;
using Scolia.Domain.Security;
using Scolia.Domain.School;
using Scolia.Domain.Students;

namespace Scolia.Application.Services;

/// <summary>
/// Couvertures de frais. Les pourcentages historiques restent lisibles ; les nouvelles
/// prises en charge se configurent par type, sans saisir de pourcentage par mois.
/// </summary>
public sealed class SponsorshipService(IAppDbContext db, IWriteGate gate, IAuditLog audit, IClock clock, AccountService accounts, ICurrentUser user)
{
    private static string Label(SponsorshipMode mode) => mode switch
    {
        SponsorshipMode.Complete => "Complète",
        SponsorshipMode.PartielleMensuelle => "Partielle",
        SponsorshipMode.PartielleResteMensuel => "Partielle (reste fixe)",
        _ => "Historique"
    };

    private static decimal DisplayAmountFor(FeeItem fee, Sponsorship sponsor, decimal paid, bool wholeAmounts,
        IEnumerable<Sponsorship> agreements)
    {
        var amount = SponsorshipCoverage.EffectiveAmountFor(fee, sponsor, paid, wholeAmounts);
        if (sponsor.IsActive && sponsor.Mode == SponsorshipMode.Complete)
        {
            // Un nouvel accord complet ne compte pas une deuxième fois la part historique déjà acquise.
            var acquired = agreements.Where(s => !s.IsActive && s.Mode == SponsorshipMode.PartielleResteMensuel)
                .Sum(s => SponsorshipCoverage.EffectiveAmountFor(fee, s, paid, wholeAmounts));
            amount = Math.Max(0m, amount - acquired);
        }
        return amount;
    }

    public async Task<IReadOnlyList<SponsorshipDto>> ListAsync(Guid enrollmentId, CancellationToken ct = default)
    {
        var data = await accounts.ForEnrollmentAsync(enrollmentId, null, ct);
        var school = await YearContext.SchoolAsync(db, ct);
        var paid = data.Account.Lines.ToDictionary(l => l.FeeItemId, l => l.Paid);
        var fees = data.Promotion.Fees.ToDictionary(f => f.Id);
        var list = await db.Sponsorships.AsNoTracking().Include(s => s.Lines)
            .Where(s => s.EnrollmentId == enrollmentId).OrderByDescending(s => s.EffectiveFrom).ToListAsync(ct);
        return list.Select(s =>
        {
            var lines = fees.Values.Select(fee =>
            {
                var amount = DisplayAmountFor(fee, s, paid.GetValueOrDefault(fee.Id), school.WholeAmountsOnly, list);
                var percentage = s.Mode == SponsorshipMode.Historique
                    ? s.Lines.FirstOrDefault(l => l.FeeItemId == fee.Id)?.Percent ?? 0m
                    : fee.Amount > 0 ? decimal.Round(amount * 100m / fee.Amount, 2) : 0m;
                return new SponsorshipLineDto(fee.Id, fee.Label, percentage, amount);
            }).Where(l => l.Amount > 0).OrderBy(l => l.Label).ToList();
            return new SponsorshipDto(s.Id, s.EnrollmentId, s.SponsorName, s.Reason,
                s.EffectiveFrom, s.IsActive, lines, lines.Sum(l => l.Amount), Label(s.Mode), s.MonthlyAmount);
        }).ToList();
    }

    public async Task<IReadOnlyList<SponsorshipListItem>> AllAsync(CancellationToken ct = default)
    {
        var year = await YearContext.CurrentAsync(db, ct);
        var school = await YearContext.SchoolAsync(db, ct);
        var rows = await (from s in db.Sponsorships.AsNoTracking()
                          join e in db.Enrollments.AsNoTracking() on s.EnrollmentId equals e.Id
                          join st in db.Students.AsNoTracking() on e.StudentId equals st.Id
                          join p in db.Promotions.AsNoTracking() on e.PromotionId equals p.Id
                          where e.AcademicYearId == year.Id
                          select new { SponsorshipId = s.Id, EnrollmentId = e.Id, st.Matricule, st.LastName, st.MiddleName,
                              st.FirstName, p.Code, s.SponsorName, s.Reason, s.EffectiveFrom, s.IsActive })
                          .ToListAsync(ct);
        if (rows.Count == 0) return [];
        var ids = rows.Select(r => r.SponsorshipId).ToList();
        var sponsors = await db.Sponsorships.AsNoTracking().Include(s => s.Lines)
            .Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
        var map = await accounts.ComputeAsync(year.Id, rows.Select(r => r.EnrollmentId).Distinct().ToList(), null, ct);
        var codes = await AnonymousDisplay.CodesAsync(db, rows.Select(r => r.EnrollmentId), ct);
        var agreements = sponsors.Values.ToLookup(s => s.EnrollmentId);
        return rows.Select(r =>
        {
            var sponsor = sponsors[r.SponsorshipId];
            var data = map[r.EnrollmentId];
            var paid = data.Account.Lines.ToDictionary(l => l.FeeItemId, l => l.Paid);
            var amount = data.Promotion.Fees.Sum(f =>
            {
                return DisplayAmountFor(f, sponsor, paid.GetValueOrDefault(f.Id), school.WholeAmountsOnly, agreements[r.EnrollmentId]);
            });
            return new SponsorshipListItem(r.SponsorshipId, r.EnrollmentId, AnonymousDisplay.Of(codes, r.EnrollmentId),
                $"{r.LastName} {r.MiddleName} {r.FirstName}", r.Code, r.SponsorName, r.Reason,
                r.EffectiveFrom, r.IsActive, amount, Label(sponsor.Mode), sponsor.MonthlyAmount);
        }).ToList();
    }

    public Task<SponsorshipDto> UpsertAsync(Guid enrollmentId, Guid? id, SponsorshipUpsert input, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        await EffectivePermissions.RequireAsync(db, user, Permissions.SponsorshipManage, ct);
        if (!Enum.TryParse<SponsorshipMode>(input.Type ?? nameof(SponsorshipMode.Historique), true, out var mode) ||
            !Enum.IsDefined(mode))
            throw new DomainException("type", "Choisissez une prise en charge complète ou partielle.");

        var v = new ValidationBuilder()
            .Require(!string.IsNullOrWhiteSpace(input.SponsorName) && input.SponsorName.Length <= 160, "sponsorName", "Indiquez le garant ou l'organisme (160 caractères maximum).")
            .Require(!string.IsNullOrWhiteSpace(input.Reason) && input.Reason.Length <= 1000, "reason", "Le motif est obligatoire.");
        if (mode == SponsorshipMode.Historique)
        {
            v.Require(input.Lines is { Count: > 0 }, "lines", "Choisissez au moins une rubrique couverte.");
            foreach (var line in input.Lines ?? [])
                v.Require(line.Percent is > 0 and <= 100, "lines", "Chaque pourcentage doit être compris entre 1 et 100.");
        }
        else if (mode == SponsorshipMode.Complete)
        {
            v.Require(input.Lines is null || input.Lines.Count == 0, "lines",
                "Aucun montant mensuel n'est requis en couverture complète.");
        }
        else if (mode == SponsorshipMode.PartielleResteMensuel)
        {
            v.Require(input.Lines is null || input.Lines.Count == 0, "lines", "Le montant à payer s'applique automatiquement à chaque mensualité.");
            v.Require(input.MonthlyAmount is > 0m, "monthlyAmount", "Indiquez le montant positif à payer par l'apprenant chaque mois.");
        }
        else
        {
            v.Require(input.Lines is { Count: > 0 } || input.MonthlyAmount is > 0,
                "lines", "Précisez au moins un montant pris en charge par mois.");
            foreach (var line in input.Lines ?? [])
            {
                v.Require(line.Amount is > 0, "lines", "Chaque mois sélectionné doit avoir un montant positif.");
                v.Require(line.Percent == 0, "lines", "Les prises en charge partielles se saisissent en montants, pas en pourcentages.");
            }
        }
        v.Require(input.Lines is null || input.Lines.Select(l => l.FeeItemId).Distinct().Count() == input.Lines.Count,
            "lines", "Une même mensualité figure deux fois.");
        v.ThrowIfInvalid();

        var data = await accounts.ForEnrollmentAsync(enrollmentId, null, ct);
        var year = await YearContext.GetAsync(db, data.Enrollment.AcademicYearId, ct);
        if (year.Status == AcademicYearStatus.Closed)
            throw new DomainException("annee", "Les prises en charge d’une année clôturée sont archivées.");
        var school = await YearContext.SchoolAsync(db, ct);
        var fees = data.Promotion.Fees.ToDictionary(f => f.Id);
        var monthly = fees.Values.Where(f => f.Kind == FeeKind.Mensualite && f.Amount > 0).ToList();
        // Compatibilité : un ancien client peut envoyer un montant uniforme. L'interface
        // actuelle envoie un montant distinct pour chaque mois sélectionné.
        var monthlyAmount = mode is SponsorshipMode.PartielleMensuelle or SponsorshipMode.PartielleResteMensuel ? input.MonthlyAmount ?? 0m : 0m;
        if (mode == SponsorshipMode.PartielleResteMensuel)
        {
            Money.EnsureValid(monthlyAmount, school.WholeAmountsOnly, "monthlyAmount");
            if (input.EffectiveFrom < year.StartDate || input.EffectiveFrom > year.EndDate)
                throw new DomainException("effectiveFrom", "La date d'effet doit appartenir à l'année scolaire de l'inscription.");
            if (!monthly.Any(f => f.DueDate >= input.EffectiveFrom && f.Amount > monthlyAmount))
                throw new DomainException("monthlyAmount", "Aucune mensualité à partir de cette date ne dépasse le montant proposé : aucune prise en charge ne serait nécessaire.");
        }
        if (mode == SponsorshipMode.PartielleMensuelle)
        {
            if (monthly.Count == 0) throw new DomainException("lines", "Aucune mensualité n'est configurée pour cette promotion.");
            if (monthlyAmount > 0 && monthly.Any(f => monthlyAmount > f.Amount))
                throw new DomainException("monthlyAmount", "Le montant uniforme dépasse la plus petite mensualité.");
            if (school.WholeAmountsOnly && monthlyAmount != decimal.Truncate(monthlyAmount))
                throw new DomainException("monthlyAmount", "Saisissez un montant entier dans la monnaie de l'établissement.");
        }
        foreach (var line in input.Lines ?? [])
        {
            if (!fees.TryGetValue(line.FeeItemId, out var fee))
                throw new DomainException("lines", "Une rubrique n'appartient pas à cette promotion.");
            if (mode == SponsorshipMode.PartielleMensuelle)
            {
                if (fee.Kind != FeeKind.Mensualite)
                    throw new DomainException("lines", "La prise en charge partielle couvre uniquement les mensualités.");
                if (line.Amount > fee.Amount)
                    throw new DomainException("lines", $"« {fee.Label} » : le montant couvert dépasse la mensualité.");
                if (school.WholeAmountsOnly && line.Amount != decimal.Truncate(line.Amount!.Value))
                    throw new DomainException("lines", $"« {fee.Label} » : saisissez un montant entier.");
            }
        }

        Sponsorship sponsorship;
        if (id is null)
        {
            sponsorship = new Sponsorship { EnrollmentId = enrollmentId };
            db.Sponsorships.Add(sponsorship);
        }
        else
        {
            sponsorship = await db.Sponsorships.Include(s => s.Lines)
                .FirstOrDefaultAsync(s => s.Id == id && s.EnrollmentId == enrollmentId, ct)
                ?? throw new NotFoundException("Prise en charge introuvable.");
        }

        if (id is not null && sponsorship.Mode == SponsorshipMode.PartielleResteMensuel)
            throw new DomainException("type", "Ce forfait ne peut pas être réécrit. Terminez-le et créez une nouvelle prise en charge pour préserver les échéances acquises.");

        var others = await db.Sponsorships.AsNoTracking().Include(s => s.Lines)
            .Where(s => s.EnrollmentId == enrollmentId && s.Id != sponsorship.Id &&
                (s.IsActive || s.Mode == SponsorshipMode.PartielleResteMensuel && s.Lines.Any())).ToListAsync(ct);
        var activeOthers = others.Where(s => s.IsActive).ToList();
        if (mode == SponsorshipMode.Complete && activeOthers.Count > 0 ||
            activeOthers.Any(s => s.Mode == SponsorshipMode.Complete))
            throw new DomainException("type", "Une couverture complète ne peut se superposer à une autre prise en charge active.");
        if (mode == SponsorshipMode.PartielleResteMensuel && activeOthers.Count > 0 ||
            activeOthers.Any(s => s.Mode == SponsorshipMode.PartielleResteMensuel))
            throw new DomainException("type", "Le forfait à payer ne peut pas être superposé à une autre prise en charge active. Terminez d'abord l'accord existant.");

        // Conflits : ne jamais effacer un paiement existant, dépasser le coût d'une
        // mensualité ni réécrire les montants d'autres garants.
        var provisional = new Sponsorship
        {
            Mode = mode,
            MonthlyAmount = monthlyAmount,
            EffectiveFrom = input.EffectiveFrom,
            IsActive = true,
            Lines = (input.Lines ?? []).Select(l => new SponsorshipLine
            { FeeItemId = l.FeeItemId, Percent = l.Percent, Amount = l.Amount ?? 0m }).ToList()
        };
        foreach (var fee in fees.Values)
        {
            if (mode == SponsorshipMode.Complete) continue;
            var paid = data.Account.Lines.FirstOrDefault(l => l.FeeItemId == fee.Id)?.Paid ?? 0m;
            var alreadyCovered = SponsorshipCoverage.TotalFor(fee, others, paid, school.WholeAmountsOnly);
            var configured = SponsorshipCoverage.AmountFor(fee, provisional, school.WholeAmountsOnly);
            if (configured > 0m && others.Any(s => !s.IsActive &&
                    s.Mode == SponsorshipMode.PartielleResteMensuel && SponsorshipCoverage.AmountFor(fee, s, school.WholeAmountsOnly) > 0m))
                throw new DomainException("effectiveFrom", $"« {fee.Label} » bénéficie déjà d'un ancien forfait acquis : choisissez des échéances ultérieures.");
            var proposed = SponsorshipCoverage.EffectiveAmountFor(fee, provisional, paid, school.WholeAmountsOnly);
            if (proposed <= 0m) continue;
            if (alreadyCovered + proposed > Math.Max(0m, fee.Amount - paid))
            {
                if (paid > 0m)
                    throw new DomainException("lines", $"« {fee.Label} » a déjà été payé ({Money.Number(paid)}) : la prise en charge ne peut dépasser le reste non payé.");
                throw new DomainException("lines", $"« {fee.Label} » : prise en charge supérieure au montant restant non payé.");
            }
        }

        sponsorship.SponsorName = input.SponsorName.Trim();
        sponsorship.Reason = input.Reason.Trim();
        sponsorship.EffectiveFrom = input.EffectiveFrom;
        sponsorship.IsActive = true;
        sponsorship.Mode = mode;
        sponsorship.MonthlyAmount = monthlyAmount;
        foreach (var old in sponsorship.Lines.ToList()) db.SponsorshipLines.Remove(old);
        sponsorship.Lines.Clear();
        if (mode != SponsorshipMode.Complete)
            foreach (var line in input.Lines ?? [])
                sponsorship.Lines.Add(new SponsorshipLine
                { SponsorshipId = sponsorship.Id, FeeItemId = line.FeeItemId,
                  Percent = mode == SponsorshipMode.Historique ? line.Percent : 0m,
                  Amount = mode == SponsorshipMode.PartielleMensuelle ? line.Amount ?? 0m : 0m });
        audit.Record(id is null ? "priseencharge.creee" : "priseencharge.modifiee", "PriseEnCharge", sponsorship.Id.ToString(),
            $"{data.Enrollment.Student!.Matricule} : {Label(mode).ToLowerInvariant()} par {sponsorship.SponsorName}.",
            new { motif = input.Reason, type = Label(mode), montantUniforme = mode == SponsorshipMode.PartielleMensuelle ? monthlyAmount : 0m,
                montantAPayerChaqueMois = mode == SponsorshipMode.PartielleResteMensuel ? monthlyAmount : (decimal?)null,
                montantsParMois = mode == SponsorshipMode.PartielleMensuelle
                    ? (input.Lines ?? []).Select(l => new { l.FeeItemId, l.Amount }).ToList()
                    : null });
        await db.SaveChangesAsync(ct);
        return (await ListAsync(enrollmentId, ct)).First(s => s.Id == sponsorship.Id);
    }, ct);

    public Task EndAsync(Guid enrollmentId, Guid id, string reason, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        await EffectivePermissions.RequireAsync(db, user, Permissions.SponsorshipManage, ct);
        if (string.IsNullOrWhiteSpace(reason)) throw new DomainException("reason", "Précisez le motif de fin de prise en charge.");
        var s = await db.Sponsorships.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id && x.EnrollmentId == enrollmentId, ct)
            ?? throw new NotFoundException("Prise en charge introuvable.");
        var enrollment = await db.Enrollments.AsNoTracking().FirstAsync(e => e.Id == enrollmentId, ct);
        var year = await YearContext.GetAsync(db, enrollment.AcademicYearId, ct);
        if (year.Status == AcademicYearStatus.Closed)
            throw new DomainException("annee", "Les prises en charge d’une année clôturée sont archivées.");
        if (!s.IsActive) throw new ConflictException("Cette prise en charge est déjà terminée.");
        if (s.Mode == SponsorshipMode.PartielleResteMensuel)
        {
            // Les échéances antérieures et les mensualités déjà payées en totalité selon le forfait
            // sont acquises. Les échéances futures non soldées redeviennent au tarif normal.
            var data = await accounts.ForEnrollmentAsync(enrollmentId, null, ct);
            var school = await YearContext.SchoolAsync(db, ct);
            var settled = data.Account.Lines.Where(l => l.Paid > 0m && l.Remaining == 0m)
                .Select(l => l.FeeItemId).ToHashSet();
            foreach (var fee in data.Promotion.Fees.Where(f => f.DueDate < clock.Today || settled.Contains(f.Id)))
            {
                var amount = SponsorshipCoverage.AmountFor(fee, s, school.WholeAmountsOnly);
                if (amount > 0m)
                    s.Lines.Add(new SponsorshipLine { SponsorshipId = s.Id, FeeItemId = fee.Id, Amount = amount });
            }
        }
        s.IsActive = false;
        audit.Record("priseencharge.terminee", "PriseEnCharge", id.ToString(),
            $"Prise en charge par {s.SponsorName} terminée le {clock.Today:dd/MM/yyyy}.", new { motif = reason });
        await db.SaveChangesAsync(ct);
        return true;
    }, ct);
}
