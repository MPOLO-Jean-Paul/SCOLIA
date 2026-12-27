using Microsoft.EntityFrameworkCore;
using Scolia.Application.Abstractions;
using Scolia.Application.Common;
using Scolia.Domain.Common;
using Scolia.Domain.Students;
using Scolia.Domain.School;

namespace Scolia.Application.Services;

public sealed record DocumentIssueOptions(string? Signatory = null, string? Purpose = null);
public sealed record IssuedSchoolDocument(byte[] Pdf, string Reference, string FileName);
public sealed record SchoolDocumentVerification(bool Found, string? Type = null, DateTime? IssuedUtc = null);

/// <summary>Attestations et certificats, sur les données réellement présentes de l'inscription.</summary>
public sealed class EnrollmentDocumentService(IAppDbContext db, IWriteGate gate, IAuditLog audit,
    IClock clock, IDocumentService documents)
{
    private const string EntityType = "DocumentScolaire";
    private const string RegistrationAction = "document.inscription.emis";
    private const string AttendanceAction = "document.scolarite.emis";

    private static string Digest(string code) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(code)));

    public Task<IssuedSchoolDocument> IssueAsync(Guid enrollmentId, string kind, string publicBase, CancellationToken ct = default) => IssueAsync(enrollmentId, kind, publicBase, null, ct);

    public Task<IssuedSchoolDocument> IssueAsync(Guid enrollmentId, string kind, string publicBase, DocumentIssueOptions? options, CancellationToken ct = default)
        => gate.RunAsync(async () =>
    {
        bool certificate = kind == "certificat";
        if (!certificate && kind != "attestation") throw new DomainException("document", "Type de document inconnu.");
        if (!Uri.TryCreate(publicBase, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new DomainException("document", "Adresse de vérification de l’établissement invalide.");
        var enrollment = await db.Enrollments.AsNoTracking().Include(e => e.Student)
            .FirstOrDefaultAsync(e => e.Id == enrollmentId, ct) ?? throw new NotFoundException("Inscription introuvable.");
        var student = enrollment.Student ?? throw new NotFoundException("Apprenant introuvable.");
        var year = await YearContext.GetAsync(db, enrollment.AcademicYearId, ct);
        var promotion = await db.Promotions.AsNoTracking().FirstOrDefaultAsync(p => p.Id == enrollment.PromotionId &&
            p.AcademicYearId == enrollment.AcademicYearId, ct) ?? throw new NotFoundException("Promotion introuvable.");
        if (certificate && (enrollment.Status != EnrollmentStatus.Actif || enrollment.AcademicYearId != (await YearContext.CurrentAsync(db, ct)).Id))
            throw new DomainException("document", "Le certificat de scolarité est réservé à une inscription active de l'année courante ; utilisez l'attestation d'inscription pour un historique.");

        var school = await YearContext.SchoolAsync(db, ct);
        var profile = school.InstitutionType;
        var signatory = SchoolDocumentPresentation.Signatory(profile, options?.Signatory);
        var purpose = SchoolDocumentPresentation.Purpose(options?.Purpose);
        var terminology = InstitutionTerminology.For(profile);
        var token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        var digest = Digest(token);
        var verificationUrl = $"{publicBase.TrimEnd('/')}/api/verifier-document/{token}";
        var culture = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");
        var kindLabel = certificate ? "Certificat de scolarité" : "Attestation d'inscription";
        List<IReadOnlyList<string>> rows =
        [
            ["Nom complet", student.FullName],
            [SchoolDocumentPresentation.YearLabel(profile), year.Label],
            [SchoolDocumentPresentation.ClassLabel(profile), $"{promotion.Code} — {promotion.Name}"],
            ["Inscription enregistrée le", enrollment.EnrolledOn.ToString("dd/MM/yyyy", culture)],
            ["Statut au dossier", enrollment.Status.ToString()],
        ];
        if (promotion.SchoolCycleId is { } cycleId && InstitutionProfiles.UsesSchoolCycles(profile))
        {
            var cycle = await db.SchoolCycles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == cycleId && x.SchoolId == school.Id, ct);
            if (cycle is not null) rows.Add(["Cycle", cycle.Name]);
        }
        if (!string.IsNullOrWhiteSpace(school.OfficialCode)) rows.Add(["Code officiel de l'établissement", school.OfficialCode]);
        rows.Add(["Destination du document", purpose]);
        if (!string.IsNullOrWhiteSpace(student.PermanentNumber)) rows.Add(["Numéro permanent", student.PermanentNumber]);
        if (enrollment.ExitDate is { } exit) rows.Add(["Sortie enregistrée le", exit.ToString("dd/MM/yyyy", culture)]);
        var sentence = certificate
            ? $"L'établissement certifie que {terminology.Elided} identifié ci-dessus possède une inscription active pour l'année indiquée."
            : $"L'établissement atteste que l'inscription de {terminology.Elided} identifié ci-dessus figure dans ses dossiers pour l'année indiquée.";
        var location = string.IsNullOrWhiteSpace(school.City) ? "" : $" à {school.City}";
        var note = $"{sentence} Fait{location}, le {clock.Today.ToString("dd/MM/yyyy", culture)}. {signatory} : nom, signature et cachet à apposer. Le QR permet de vérifier l'émission de la référence, pas le contenu du papier ni sa signature.";
        var bytes = documents.Report(new ReportDocument(PaymentService.Header(school), kindLabel, "Document administratif",
            [], [new ReportSection("Identification et inscription", ["Rubrique", "Information"], rows)],
            Note: note, OnePage: true, VerificationUrl: verificationUrl));
        // Le secret de vérification n'est pas enregistré en clair. L'identifiant interne
        // de l'inscription reste dans le journal réservé à l'administration, pas dans la réponse publique.
        audit.Record(certificate ? AttendanceAction : RegistrationAction, EntityType, digest,
            $"{kindLabel} émis pour une inscription de l'année {year.Label}.", new { enrollmentId, signatory, purpose });
        await db.SaveChangesAsync(ct);
        return new IssuedSchoolDocument(bytes, token, certificate ? "certificat-scolarite.pdf" : "attestation-inscription.pdf");
    }, ct);

    public async Task<SchoolDocumentVerification> VerifyAsync(string code, CancellationToken ct = default)
    {
        var normalized = code.Trim().ToUpperInvariant();
        if (normalized.Length != 32 || normalized.Any(c => !Uri.IsHexDigit(c))) return new(false);
        var digest = Digest(normalized);
        var row = await db.AuditEntries.AsNoTracking().FirstOrDefaultAsync(x => x.EntityType == EntityType &&
            x.EntityId == digest && (x.Action == RegistrationAction || x.Action == AttendanceAction), ct);
        if (row is null || !string.Equals(row.Hash, row.ComputeHash(), StringComparison.Ordinal)) return new(false);
        return new(true, row.Action == AttendanceAction ? "Certificat de scolarité" : "Attestation d'inscription", row.AtUtc);
    }
}
