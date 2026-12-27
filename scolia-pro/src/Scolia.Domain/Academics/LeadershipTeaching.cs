using Scolia.Domain.Common;

namespace Scolia.Domain.Academics;

/// <summary>Demande de remplacement d'une séance physique datée, gardée avec ses décisions.</summary>
public sealed class TeacherDelegation : Entity
{
    public Guid AcademicYearId { get; set; }
    public Guid SessionId { get; set; }
    public DateOnly Date { get; set; }
    public Guid OriginalTeacherId { get; set; }
    public Guid DelegateTeacherId { get; set; }
    public Guid RequestedByUserId { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public enum TeachingDecision { Approved = 1, Rejected = 2 }
public sealed class TeacherDelegationDecision : Entity
{
    public Guid DelegationId { get; set; }
    public TeachingDecision Outcome { get; set; }
    public Guid ActorUserId { get; set; }
    public string Reason { get; set; } = string.Empty;
}

/// <summary>Déclaration d'une seule séance réelle, pas une ligne par promotion.</summary>
public sealed class TeachingDelivery : Entity
{
    public Guid AcademicYearId { get; set; }
    public Guid SessionId { get; set; }
    public Guid TeacherId { get; set; }
    public Guid? DelegationId { get; set; }
    public DateOnly Date { get; set; }
    public int Minutes { get; set; }
    public string Topic { get; set; } = string.Empty;
    public Guid DeclaredByUserId { get; set; }
}

public sealed class TeachingDeliveryDecision : Entity
{
    public Guid DeliveryId { get; set; }
    public TeachingDecision Outcome { get; set; }
    public Guid ActorUserId { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public enum TeacherDayOutcome { Present = 1, Absent = 2, Delegated = 3 }
/// <summary>Décision du préfet distincte du registre brut de signatures et des prestations.</summary>
public sealed class TeacherDailyValidation : Entity
{
    public Guid AcademicYearId { get; set; }
    public Guid TeacherId { get; set; }
    public DateOnly Date { get; set; }
    public TeacherDayOutcome Outcome { get; set; }
    public Guid? EntryMarkId { get; set; }
    public Guid? ExitMarkId { get; set; }
    public Guid? DelegationId { get; set; }
    public Guid ActorUserId { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public enum TeacherContractKind { FullTime = 1, PartTime = 2 }
public enum TeacherRateUnit { None = 0, Hour = 1, Session = 2 }
public sealed class TeacherContractVersion : Entity
{
    public Guid TeacherId { get; set; }
    public int Revision { get; set; }
    public Guid? SupersedesId { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public TeacherContractKind Kind { get; set; }
    public string Currency { get; set; } = string.Empty;
    public TeacherRateUnit RateUnit { get; set; }
    public decimal Amount { get; set; }
    public Guid ProposedByUserId { get; set; }
}

public sealed class TeacherContractDecision : Entity
{
    public Guid ContractId { get; set; }
    public TeachingDecision Outcome { get; set; }
    public Guid ActorUserId { get; set; }
    public string Reason { get; set; } = string.Empty;
}

/// <summary>Calcul proposé et figé, sans reçu ni opération de caisse. La décision est une ligne distincte.</summary>
public sealed class TeacherPayrollDraft : Entity
{
    public Guid TeacherId { get; set; }
    public DateOnly Month { get; set; }
    public string Currency { get; set; } = string.Empty;
    public string CalculationSnapshot { get; set; } = string.Empty;
    public decimal BaseAmount { get; set; }
    public decimal Adjustment { get; set; }
    public decimal Total { get; set; }
    public string Reason { get; set; } = string.Empty;
    public Guid ProposedByUserId { get; set; }
}

public sealed class TeacherPayrollDraftDecision : Entity
{
    public Guid DraftId { get; set; }
    public TeachingDecision Outcome { get; set; }
    public Guid ActorUserId { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public sealed record ApprovedTeachingCredit(Guid SessionId, DateOnly Date, int ActualMinutes);
public sealed record CourseCoverage(decimal OfficialMinutes, int ScheduledMinutes, int DeclaredMinutes, int ValidatedMinutes)
{
    public decimal? PlannedPercent => OfficialMinutes <= 0 ? null : ScheduledMinutes * 100m / OfficialMinutes;
    public decimal? ValidatedPercent => OfficialMinutes <= 0 ? null : ValidatedMinutes * 100m / OfficialMinutes;
    public decimal PlannedRemaining => Math.Max(0m, OfficialMinutes - ScheduledMinutes);
    public decimal PlannedExcess => Math.Max(0m, ScheduledMinutes - OfficialMinutes);
    public decimal ValidatedRemaining => Math.Max(0m, OfficialMinutes - ValidatedMinutes);
    public decimal ValidatedExcess => Math.Max(0m, ValidatedMinutes - OfficialMinutes);
}
public static class LeadershipTeachingRules
{
    public static void ValidateContract(TeacherContractVersion c)
    {
        if (!Enum.IsDefined(c.Kind) || !Enum.IsDefined(c.RateUnit) || c.Amount <= 0 ||
            c.Amount > 1000000000m || decimal.Round(c.Amount, 2) != c.Amount ||
            c.EffectiveTo is { } end && end < c.EffectiveFrom ||
            c.Currency.Length != 3 || !c.Currency.All(char.IsAsciiLetterUpper))
            throw new DomainException("contrat", "Montant, devise ou dates du contrat invalides.");
        if (c.Kind == TeacherContractKind.FullTime && c.RateUnit != TeacherRateUnit.None ||
            c.Kind == TeacherContractKind.PartTime && c.RateUnit is not (TeacherRateUnit.Hour or TeacherRateUnit.Session))
            throw new DomainException("contrat", "Temps plein : mensualité ; temps partiel : taux par heure réelle ou séance validée.");
    }

    /// <summary>Une seule rémunération par séance physique. Pas de déduction implicite ni paiement automatique.</summary>
    public static decimal PartTimeDraft(TeacherContractVersion c,IReadOnlyCollection<ApprovedTeachingCredit> rows)
    {
        ValidateContract(c);
        if(c.Kind!=TeacherContractKind.PartTime) throw new DomainException("contrat","Le temps plein utilise sa mensualité explicite.");
        if(rows.Any(x=>x.SessionId==Guid.Empty || x.ActualMinutes is <1 or >720 || x.Date<c.EffectiveFrom ||
            c.EffectiveTo is { } end && x.Date>end) || rows.Select(x=>x.SessionId).Distinct().Count()!=rows.Count)
            throw new DomainException("paie","Prestations hors contrat, invalides ou dupliquées.");
        return c.RateUnit==TeacherRateUnit.Hour ? rows.Sum(x=>x.ActualMinutes)*c.Amount/60m : rows.Count*c.Amount;
    }
}
