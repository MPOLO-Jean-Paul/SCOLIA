using Microsoft.EntityFrameworkCore;
using Scolia.Application.Abstractions;
using Scolia.Application.Common;
using Scolia.Application.Dtos;
using Scolia.Domain.Common;
using Scolia.Domain.Academics;
using Scolia.Domain.Finance;
using Scolia.Domain.Security;
using Scolia.Domain.Staff;
using Scolia.Domain.Students;

namespace Scolia.Application.Services;

/// <summary>Personnel et paie mensuelle. Le paiement d'un bulletin crée la dépense correspondante.</summary>
public sealed class StaffService(IAppDbContext db, IWriteGate gate, IAuditLog audit, IClock clock, ICurrentUser user, CashService cash)
{
    public async Task<IReadOnlyList<StaffDto>> ListAsync(CancellationToken ct = default) =>
        (await db.Staff.AsNoTracking().OrderBy(s => s.LastName).ToListAsync(ct)).Select(ToDtoForCurrent).ToList();

    private static StaffDto ToDto(StaffMember s) => new(s.Id, s.Number, s.LastName, s.MiddleName, s.FirstName, s.Gender.ToString(), s.Function, s.Phone, s.Email,
        s.HireDate, s.ExitDate, s.BaseSalary, s.IsActive);

    private StaffDto ToDtoForCurrent(StaffMember member) => user.HasPermission(Permissions.PayrollManage)
        ? ToDto(member) : ToDto(member) with { BaseSalary = 0 };

    public Task<StaffDto> UpsertAsync(Guid? id, StaffUpsert input, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        if (!user.HasPermission(Permissions.StaffManage)) throw new ForbiddenException("La modification du personnel est réservée au secrétariat.");
        var managesPayroll = await EffectivePermissions.AllowsAsync(db, user, Permissions.PayrollManage, ct);
        if (!managesPayroll && input.BaseSalary != 0)
            throw new ForbiddenException("La définition des salaires revient à la comptabilité en gestion séparée.");
        var v = new ValidationBuilder()
            .Require(!string.IsNullOrWhiteSpace(input.LastName), "lastName", "Nom obligatoire.")
            .Require(!string.IsNullOrWhiteSpace(input.FirstName), "firstName", "Prénom obligatoire.")
            .Require(!string.IsNullOrWhiteSpace(input.Function), "function", "Fonction obligatoire.")
            .Require(input.BaseSalary >= 0, "baseSalary", "Le salaire de base ne peut pas être négatif.");
        string? phone = null;
        try { phone = IdentityRules.NormalizePhone(input.Phone); } catch (DomainException e) { v.Add("phone", e.Message); }
        v.ThrowIfInvalid();
        var school = await YearContext.SchoolAsync(db, ct);
        ValidateAmount(input.BaseSalary, school.WholeAmountsOnly, "baseSalary");
        StaffMember member;
        if (id is null)
        {
            var count = await db.Staff.CountAsync(ct);
            member = new StaffMember { Number = $"PER-{count + 1:000}" };
            while (await db.Staff.AnyAsync(s => s.Number == member.Number, ct)) member.Number = $"PER-{++count + 1:000}";
            db.Staff.Add(member);
        }
        else member = await db.Staff.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Membre du personnel introuvable.");
        member.LastName = input.LastName.Trim().ToUpperInvariant(); member.MiddleName = (input.MiddleName ?? "").Trim().ToUpperInvariant();
        member.FirstName = TextKey.ProperName(input.FirstName); member.Gender = EnumText.Parse<Gender>(input.Gender, "gender");
        member.Function = input.Function.Trim(); member.Phone = phone; member.Email = string.IsNullOrWhiteSpace(input.Email) ? null : input.Email.Trim();
        if (input.ExitDate is { } exit && exit < input.HireDate)
            throw new DomainException("personnel", "La fin d'activité ne peut pas précéder l'entrée en fonction.");
        member.HireDate = input.HireDate; member.ExitDate = input.ExitDate; member.IsActive = input.IsActive;
        if (managesPayroll) member.BaseSalary = input.BaseSalary;
        audit.Record(id is null ? "personnel.cree" : "personnel.modifie", "Personnel", member.Id.ToString(), $"{member.Number} {member.FullName} ({member.Function}).");
        await db.SaveChangesAsync(ct);
        return ToDtoForCurrent(member);
    }, ct);

    public Task<StaffDto> ChangeSalaryAsync(Guid id, StaffSalaryUpdate input, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        await RequirePayrollAsync(ct);
        var school = await YearContext.SchoolAsync(db, ct);
        ValidateAmount(input.BaseSalary, school.WholeAmountsOnly, "baseSalary");
        var member = await db.Staff.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Membre du personnel introuvable.");
        member.BaseSalary = input.BaseSalary;
        audit.Record("personnel.salaire-modifie", "Personnel", member.Id.ToString(),
            $"Salaire de base de {member.FullName} : {Money.Display(member.BaseSalary, school.CurrencySymbol)}. Les bulletins déjà préparés sont conservés.");
        await db.SaveChangesAsync(ct);
        return ToDtoForCurrent(member);
    }, ct);

    public static string NormalizePeriod(string period)
    {
        if (period is not { Length: 7 } || period[4] != '-' || !int.TryParse(period[..4], out var y) || !int.TryParse(period[5..], out var m) || m is < 1 or > 12 || y < 2000)
            throw new DomainException("period", "Mois de paie attendu au format AAAA-MM.");
        return period;
    }

    public async Task<IReadOnlyList<PayrollDto>> PayrollAsync(string period, CancellationToken ct = default)
    {
        await RequirePayrollAsync(ct);
        period = NormalizePeriod(period);
        var rows = await (from p in db.Payroll.AsNoTracking()
                          join s in db.Staff.AsNoTracking() on p.StaffMemberId equals s.Id
                          where p.Period == period
                          orderby s.LastName
                          select new { p, s }).ToListAsync(ct);
        return rows.Select(x => ToDto(x.p, x.s)).ToList();
    }

    private static PayrollDto ToDto(PayrollEntry p, StaffMember s) => new(p.Id, s.Id, s.Number, s.FullName, s.Function, p.Period, p.BaseSalary, p.Allowances,
        p.Deductions, p.Advances, p.Net, p.Status.ToString(), p.PaidOn, p.Note);

    /// <summary>Prépare les bulletins du mois pour tout le personnel actif (sans doublon).</summary>
    public Task<int> GenerateAsync(string period, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        await RequirePayrollAsync(ct);
        period = NormalizePeriod(period);
        var existing = await db.Payroll.Where(p => p.Period == period).Select(p => p.StaffMemberId).ToListAsync(ct);
        var covered=await ContractCoveredAsync(period,ct);
        var staff = await db.Staff.Where(s => s.IsActive && !existing.Contains(s.Id)&&!covered.Contains(s.Id)).ToListAsync(ct);
        foreach (var s in staff)
        {
            var entry = new PayrollEntry { StaffMemberId = s.Id, Period = period, BaseSalary = s.BaseSalary };
            entry.Recompute();
            db.Payroll.Add(entry);
        }
        audit.Record("paie.preparee", "Paie", period, $"{staff.Count} bulletin(s) préparé(s) pour {period}.");
        await db.SaveChangesAsync(ct);
        return staff.Count;
    }, ct);

    public Task<PayrollDto> UpdateEntryAsync(Guid id, PayrollUpdate input, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        await RequirePayrollAsync(ct);
        var entry = await db.Payroll.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Bulletin introuvable.");
        if (entry.Status == PayrollStatus.Paye) throw new DomainException("paie", "Un bulletin payé ne peut plus être modifié.");
        if(entry.TeachingDraftId!=null||(await ContractCoveredAsync(entry.Period,ct)).Contains(entry.StaffMemberId))
            throw new ConflictException("Le montant d'un contrat enseignant relève de la rémunération pédagogique approuvée, pas de l'ancien bulletin.");
        var school = await YearContext.SchoolAsync(db, ct);
        ValidateAmount(input.Allowances, school.WholeAmountsOnly, "allowances");
        ValidateAmount(input.Deductions, school.WholeAmountsOnly, "deductions");
        ValidateAmount(input.Advances, school.WholeAmountsOnly, "advances");
        entry.Allowances = input.Allowances; entry.Deductions = input.Deductions; entry.Advances = input.Advances; entry.Note = input.Note;
        entry.Recompute();
        ValidateAmount(entry.Net, school.WholeAmountsOnly, "paie");
        entry.Status = PayrollStatus.Valide;
        var s = await db.Staff.AsNoTracking().FirstAsync(x => x.Id == entry.StaffMemberId, ct);
        audit.Record("paie.modifiee", "Paie", entry.Id.ToString(), $"Bulletin de {s.FullName} modifié : net {Money.Display(entry.Net, school.CurrencySymbol)}.");
        await db.SaveChangesAsync(ct);
        return ToDto(entry, s);
    }, ct);

    public Task<PayrollDto> PayAsync(Guid id, string method, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        await RequirePayrollAsync(ct);
        var entry = await db.Payroll.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Bulletin introuvable.");
        if (entry.Status == PayrollStatus.Paye) throw new ConflictException("Ce bulletin est déjà payé.");
        if(entry.TeachingDraftId is { } source)
        {
            var actor=await db.Users.AsNoTracking().SingleOrDefaultAsync(u=>u.Id==user.Id&&u.IsActive,ct);
            if(actor is null||actor.StaffMemberId==entry.StaffMemberId)
                throw new ForbiddenException("Vous ne pouvez pas payer votre propre rémunération pédagogique.");
            var draft=await db.TeacherPayrollDrafts.AsNoTracking().SingleOrDefaultAsync(d=>d.Id==source,ct);
            if(draft is null||draft.TeacherId!=entry.StaffMemberId||draft.Month.ToString("yyyy-MM")!=entry.Period||
                draft.Total!=entry.Net||entry.Status!=PayrollStatus.Valide||
                !await db.TeacherPayrollDraftDecisions.AnyAsync(d=>d.DraftId==source&&d.Outcome==TeachingDecision.Approved,ct))
                throw new ConflictException("Le bulletin ne correspond plus au brouillon pédagogique validé.");
            var currency=(await YearContext.SchoolAsync(db,ct)).CurrencyCode;
            if(!string.Equals(currency,draft.Currency,StringComparison.OrdinalIgnoreCase))
                throw new ConflictException("Devise de l'établissement modifiée ; aucune conversion automatique.");
        }
        else if((await ContractCoveredAsync(entry.Period,ct)).Contains(entry.StaffMemberId))
            throw new ConflictException("Ce mois est couvert par un contrat enseignant. Importez le brouillon pédagogique approuvé ; bulletin antérieur à revoir.");
        var s = await db.Staff.AsNoTracking().FirstAsync(x => x.Id == entry.StaffMemberId, ct);
        var year = await YearContext.CurrentAsync(db, ct);
        var lastClosing = await CashLock.LastAsync(db, ct);
        if (CashLock.RefusesNew(lastClosing, clock.Today, clock.Today)) throw new DomainException("date", "La caisse du jour est déjà arrêtée.");
        var school = await YearContext.SchoolAsync(db, ct);
        ValidateAmount(entry.Net, school.WholeAmountsOnly, "paie");
        var paymentMethod = PaymentService.ParseMethod(method);
        if (entry.Net > 0 && paymentMethod == PaymentMethod.Especes)
        {
            var available = (await cash.SituationAsync(clock.Today, ct)).ExpectedCash;
            if (entry.Net > available)
                throw new DomainException("amount", $"Espèces disponibles insuffisantes : {Money.Display(available, school.CurrencySymbol)} en caisse.");
        }
        entry.Status = PayrollStatus.Paye;
        entry.PaidOn = clock.Today;
        if (entry.Net > 0)
            db.Expenses.Add(new Expense
            {
                Number = await PaymentService.NextNumberAsync(db, "DP", year.FirstCalendarYear, ct), Date = clock.Today, AcademicYearId = year.Id,
                Category = "Salaires", Beneficiary = s.FullName, Description = $"Salaire {entry.Period} ({s.Function})", Amount = entry.Net,
                Method = paymentMethod, RecordedByName = user.Name,
            });
        audit.Record("paie.payee", "Paie", id.ToString(), $"Salaire {entry.Period} de {s.FullName} payé : {Money.Display(entry.Net, school.CurrencySymbol)}.");
        await db.SaveChangesAsync(ct);
        return ToDto(entry, s);
    }, ct);

    private async Task<List<Guid>> ContractCoveredAsync(string period,CancellationToken ct)
    {
        var start=DateOnly.ParseExact(period+"-01","yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
        if(start.Year>9998)throw new DomainException("period","Période hors limites.");
        var end=start.AddMonths(1).AddDays(-1);
        var versions=await(from c in db.TeacherContractVersions.AsNoTracking() join d in db.TeacherContractDecisions.AsNoTracking() on c.Id equals d.ContractId
            where d.Outcome==TeachingDecision.Approved&&c.EffectiveFrom<=end select c).ToListAsync(ct);
        var result=new List<Guid>();
        foreach(var group in versions.GroupBy(c=>c.TeacherId))
        {
            var ordered=group.OrderBy(c=>c.EffectiveFrom).ToList();
            for(var i=0;i<ordered.Count;i++)
            {
                var c=ordered[i];
                var until=i+1<ordered.Count?ordered[i+1].EffectiveFrom.AddDays(-1):end;
                if(c.EffectiveTo is { } n&&n<until)until=n;
                if(c.EffectiveFrom<=end&&until>=start){result.Add(c.TeacherId);break;}
            }
        }
        return result;
    }

    /// <summary>Action comptable explicite : importe le montant validé, sans écriture de caisse.</summary>
    public Task<PayrollDto> ImportTeachingDraftAsync(Guid draftId,CancellationToken ct=default)=>gate.RunAsync(async()=>
    {
        await RequirePayrollAsync(ct);
        var school=await YearContext.SchoolAsync(db,ct);
        if(!Permissions.SupportsLeadership(school.InstitutionType))throw new ForbiddenException("Cet import est réservé aux ITM/IEM.");
        var draft=await db.TeacherPayrollDrafts.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==draftId,ct)
            ??throw new NotFoundException("Brouillon de rémunération introuvable.");
        if(!await db.TeacherPayrollDraftDecisions.AnyAsync(x=>x.DraftId==draftId&&x.Outcome==TeachingDecision.Approved,ct))
            throw new ConflictException("Approbation du préfet requise avant l'import.");
        var actor=await db.Users.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==user.Id&&x.IsActive,ct);
        if(actor is null||actor.StaffMemberId==draft.TeacherId)throw new ForbiddenException("Vous ne pouvez pas importer votre propre rémunération.");
        if(!string.Equals(school.CurrencyCode,draft.Currency,StringComparison.OrdinalIgnoreCase))
            throw new ConflictException("Devise du brouillon différente de celle de l'établissement ; aucune conversion automatique.");
        ValidateAmount(draft.Total,school.WholeAmountsOnly,"paie");
        ValidateAmount(draft.BaseAmount,school.WholeAmountsOnly,"paie");
        ValidateAmount(Math.Abs(draft.Adjustment),school.WholeAmountsOnly,"paie");
        var teacher=await db.Staff.AsNoTracking().SingleAsync(x=>x.Id==draft.TeacherId,ct);
        var period=draft.Month.ToString("yyyy-MM",System.Globalization.CultureInfo.InvariantCulture);
        var existing=await db.Payroll.FirstOrDefaultAsync(x=>x.StaffMemberId==draft.TeacherId&&x.Period==period,ct);
        if(existing!=null)
        {
            if(existing.TeachingDraftId==draftId&&existing.Net==draft.Total)return ToDto(existing,teacher);
            // Pas d'écrasement d'une paie historique, notamment déjà payée.
            throw new ConflictException("Un bulletin de paie préexiste pour cet enseignant et ce mois. Revue comptable requise ; aucun doublon ni remplacement automatique.");
        }
        var entry=new PayrollEntry{StaffMemberId=draft.TeacherId,TeachingDraftId=draft.Id,Period=period,
            BaseSalary=draft.BaseAmount,Allowances=Math.Max(0,draft.Adjustment),Deductions=Math.Max(0,-draft.Adjustment),
            Status=PayrollStatus.Valide,Note="Rémunération pédagogique validée ; import explicite sans paiement."};
        entry.Recompute();
        if(entry.Net!=draft.Total)throw new ConflictException("Total incohérent.");
        db.Payroll.Add(entry);
        audit.Record("paie.enseignant.importee","Paie",entry.Id.ToString(),"Brouillon approuvé importé sans paiement : "+draft.Id);
        await db.SaveChangesAsync(ct);return ToDto(entry,teacher);
    },ct);

    private Task RequirePayrollAsync(CancellationToken ct) => EffectivePermissions.RequireAsync(db, user, Permissions.PayrollManage, ct);

    private static void ValidateAmount(decimal amount, bool wholeOnly, string field)
    {
        // Une rubrique de paie peut être nulle ; toute valeur non nulle suit les règles monétaires de l'école.
        if (amount != 0) Money.EnsureValid(amount, wholeOnly, field);
    }
}
