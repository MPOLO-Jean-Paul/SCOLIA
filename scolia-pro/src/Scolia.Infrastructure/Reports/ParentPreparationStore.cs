using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Scolia.Application.Abstractions;
using Scolia.Application.Dtos;
using Scolia.Application.Services;
using Scolia.Domain.Common;
using Scolia.Infrastructure.Backup;
using System.Security.Cryptography;

namespace Scolia.Infrastructure.Reports;

/// <summary>Stockage local dédié au secrétariat. Secret HMAC distinct du rapport journalier et des sauvegardes.</summary>
public sealed class ParentPreparationStore : IDisposable
{
    private readonly byte[] key;
    public ParentNotificationOutbox Outbox { get; }
    public ParentPreparationStore(string dataDirectory)
    {
        var folder = Path.Combine(dataDirectory,"parent-notifications");
        Directory.CreateDirectory(folder);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var path = Path.Combine(folder,"consent-v1.key");
        if (!File.Exists(path))
        {
            var generated = RandomNumberGenerator.GetBytes(32);
            try
            {
                using var file = LocalBackupProtection.CreatePrivate(path);
                file.Write(generated);
                file.Flush(true);
            }
            finally { CryptographicOperations.ZeroMemory(generated); }
        }
        if (new FileInfo(path).Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Clé de consentement invalide.");
        key = File.ReadAllBytes(path);
        if (key.Length != 32) throw new IOException("Clé de consentement invalide.");
        var db = Path.Combine(folder,"metadata.sqlite");
        var builder = new SqliteConnectionStringBuilder { DataSource=db };
        Outbox = new(builder.ConnectionString);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(db,UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    public string Proof(Guid school,Guid enrollment,string digits) => ParentNotificationOutbox.ContactProof(key,school,enrollment,digits);
    public void Dispose()
    {
        Outbox.Dispose();
        CryptographicOperations.ZeroMemory(key);
    }
}

public sealed class ParentPreparationService(IAppDbContext db, ReportService reports, DeliberationService deliberations,
    IClock clock, ParentPreparationStore store, IAuditLog audit)
{
    public sealed record PrepareInput(Guid EnrollmentId, string ExpectedParent, bool ConsentAttested, Guid? PromotionId = null, string? Period = null, DateTime? ClosedAtUtc = null);
    public sealed record PreparationResult(string Status, string Notice);

    internal static string? Digits(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var phone=raw.Trim();
        if (phone.StartsWith('+')) phone=phone[1..];
        if (phone.Length==10 && phone[0]=='0') phone="243"+phone[1..];
        return phone.Length==12 && phone.StartsWith("243",StringComparison.Ordinal) && phone[3]!='0' && phone.All(char.IsAsciiDigit) ? phone : null;
    }

    internal static string BulletinRevision(DateTime closed,string period) => closed.ToString("yyyyMMddHHmmssfffffff",System.Globalization.CultureInfo.InvariantCulture)+"-"+period;

    public async Task<PreparationResult> PrepareAsync(PrepareInput input,string purpose,CancellationToken ct)
    {
        if (!input.ConsentAttested) throw new DomainException("consentement","Le consentement du parent doit être attesté.");
        var school=await db.Schools.AsNoTracking().Select(s=>s.Id).SingleAsync(ct);
        string? actual;
        string revision;
        if (purpose=="arrears")
        {
            var rows=await reports.DebtorsAsync(new DebtorQuery(null,2,null,null),ct);
            var row=rows.FirstOrDefault(r=>r.EnrollmentId==input.EnrollmentId && r.OverdueMonths>=2 && r.Overdue>0)
                ?? throw new ConflictException("Cette inscription ne présente plus deux mois de retard.");
            actual=Digits(row.ParentContact);
            revision=clock.Today.ToString("yyyy-MM",System.Globalization.CultureInfo.InvariantCulture);
        }
        else if (purpose=="bulletin")
        {
            if (input.PromotionId is not { } promotion || input.Period is not { } period || input.ClosedAtUtc is not { } closed)
                throw new DomainException("bulletin","Publication clôturée requise.");
            var target=await deliberations.ParentBulletinContactAsync(promotion,period,input.EnrollmentId,ct);
            if (target.ClosedAtUtc!=closed) throw new ConflictException("La clôture a été modifiée.");
            actual=Digits(target.ParentPhone);
            revision=BulletinRevision(target.ClosedAtUtc,period);
        }
        else throw new DomainException("type","Type de notification inconnu.");
        if (actual is null || actual!=Digits(input.ExpectedParent))
            throw new ConflictException("Le contact parent a changé ou n’est pas valide.");
        var proof=store.Proof(school,input.EnrollmentId,actual);
        if (!store.Outbox.HasConsent(school,input.EnrollmentId,proof))
        {
            store.Outbox.Grant(school,input.EnrollmentId,proof);
            audit.Record("parents.whatsapp.consentement","Inscription",input.EnrollmentId.ToString("D"),"Consentement WhatsApp attesté par le secrétariat.");
        }
        if (!store.Outbox.Queue(school,input.EnrollmentId,purpose,revision,manual:true))
        {
            await db.SaveChangesAsync(ct);
            return new("already-" + (store.Outbox.Status(school,input.EnrollmentId,purpose,revision) ?? "cancelled"),"Dossier déjà préparé ou annulé. Aucun nouvel envoi automatique.");
        }
        audit.Record("parents.whatsapp.preparation","Inscription",input.EnrollmentId.ToString("D"),$"Préparation manuelle : {purpose}. Aucun envoi confirmé.");
        await db.SaveChangesAsync(ct);
        return new("manual-prepared","Préparé dans le journal; aucun message envoyé.");
    }

    public sealed record AutomaticConsentInput(Guid EnrollmentId, string ExpectedParent, string Purpose, bool ExplicitAutomaticConsent);
    public async Task<PreparationResult> AuthorizeAutomaticAsync(AutomaticConsentInput input,CancellationToken ct)
    {
        if (!input.ExplicitAutomaticConsent || input.Purpose is not ("arrears" or "bulletin"))
            throw new DomainException("consentement","L'autorisation explicite du parent et le type de notification sont requis.");
        var school=await db.Schools.AsNoTracking().Select(s=>s.Id).SingleAsync(ct);
        var year=await db.AcademicYears.AsNoTracking().Where(y=>y.IsCurrent).Select(y=>y.Id).SingleAsync(ct);
        var enrollment=await db.Enrollments.AsNoTracking().Include(e=>e.Student).SingleOrDefaultAsync(e=>e.Id==input.EnrollmentId && e.AcademicYearId==year,ct)
            ?? throw new NotFoundException("Inscription courante introuvable.");
        var parent=enrollment.Student;
        var actual=Digits(string.IsNullOrWhiteSpace(parent?.GuardianPhone)?parent?.GuardianPhone2:parent?.GuardianPhone);
        if (actual is null || actual!=Digits(input.ExpectedParent)) throw new ConflictException("Contact parent modifié.");
        store.Outbox.GrantAutomatic(school,enrollment.Id,input.Purpose,store.Proof(school,enrollment.Id,actual));
        audit.Record("parents.whatsapp.automatique","Inscription",enrollment.Id.ToString("D"),$"Consentement parental explicite attesté pour {input.Purpose}.");
        await db.SaveChangesAsync(ct);
        return new("consent-recorded","Consentement enregistré. Aucun envoi n’a été déclenché par cette action.");
    }

    public async Task RevokeAsync(Guid enrollment,CancellationToken ct)
    {
        var school=await db.Schools.AsNoTracking().Select(s=>s.Id).SingleAsync(ct);
        if (!await db.Enrollments.AsNoTracking().AnyAsync(e=>e.Id==enrollment,ct)) throw new NotFoundException("Inscription introuvable.");
        store.Outbox.Revoke(school,enrollment);
        audit.Record("parents.whatsapp.retrait","Inscription",enrollment.ToString("D"),"Consentement WhatsApp retiré.");
        await db.SaveChangesAsync(ct);
    }
}
