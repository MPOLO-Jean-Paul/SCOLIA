using Microsoft.EntityFrameworkCore;
using Scolia.Application.Abstractions;
using Scolia.Application.Common;
using Scolia.Application.Dtos;
using Scolia.Domain.Common;
using Scolia.Domain.Finance;
using Scolia.Domain.School;
using Scolia.Domain.Security;
using Scolia.Domain.Students;

namespace Scolia.Application.Services;

/// <summary>Un homonyme existe : l'utilisateur doit confirmer qu'il s'agit d'une autre personne.</summary>
public sealed class DuplicateStudentException(IReadOnlyList<DuplicateCandidate> candidates)
    : DomainException("doublon", "Un apprenant portant la même identité existe déjà. Vérifiez qu'il ne s'agit pas de la même personne.")
{
    public IReadOnlyList<DuplicateCandidate> Candidates { get; } = candidates;
}

public sealed class StudentService(IAppDbContext db, IWriteGate gate, IAuditLog audit, IClock clock, AccountService accounts, ICurrentUser user)
{
    private static readonly (EnrollmentStatus, string)[] StatusLabels =
        [(EnrollmentStatus.Diplome, "Diplômé"), (EnrollmentStatus.Transfere, "Transféré")];

    /// <param name="gender">« M » ou « F » : apprenants de ce sexe seulement.</param>
    /// <param name="payment">Situation de paiement, avec « a_verse » pour tout versement enregistré.
    /// Avec <paramref name="periodId"/>, elle porte sur l'échéance de ce mois.</param>
    public async Task<PagedResult<StudentListItem>> SearchAsync(string? search, Guid? promotionId, string? status, Guid? yearId, int page, int pageSize,
        Guid? sectionId = null, string? gender = null, string? payment = null, Guid? periodId = null, DateOnly? enrolledMonth = null, bool includePromotionCounts = false, CancellationToken ct = default)
    {
        var year = await YearContext.GetAsync(db, yearId, ct);
        pageSize = Math.Clamp(pageSize, 1, 500);
        page = Math.Max(1, page);
        var enrollments = EnrolledInMonth(db.Enrollments.AsNoTracking(), enrolledMonth);
        var query = from e in enrollments
                    join s in db.Students.AsNoTracking() on e.StudentId equals s.Id
                    join p in db.Promotions.AsNoTracking() on e.PromotionId equals p.Id
                    where e.AcademicYearId == year.Id
                    select new { e, s, p };
        if (promotionId is not null) query = query.Where(x => x.e.PromotionId == promotionId);
        if (sectionId is not null) query = query.Where(x => x.p.SectionId == sectionId);
        if (!string.IsNullOrWhiteSpace(status))
        {
            var st = EnumText.Parse(status, "status", StatusLabels);
            query = query.Where(x => x.e.Status == st);
        }
        if (!string.IsNullOrWhiteSpace(gender))
        {
            var g = gender.Trim().ToUpperInvariant() switch
            {
                "M" or "MASCULIN" or "GARCON" or "GARÇON" => Gender.M,
                "F" or "FEMININ" or "FÉMININ" or "FILLE" => Gender.F,
                _ => throw new DomainException("gender", "Sexe inconnu : utilisez M ou F.")
            };
            query = query.Where(x => x.s.Gender == g);
        }
        foreach (var term in TextKey.Normalize(search).Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var t = term;
            query = query.Where(x => x.s.SearchText.Contains(t) ||
                db.AnonymousCodes.Any(c => c.EnrollmentId == x.e.Id &&
                    c.AcademicYearId == year.Id && c.IsActive && c.Code.Contains(t)));
        }
        var byPromotion = query.OrderBy(x => x.p.Code);
        var byMonth = enrolledMonth is not null ? byPromotion.ThenBy(x => x.e.EnrolledOn) : byPromotion;
        var ordered = byMonth.ThenBy(x => x.s.LastName).ThenBy(x => x.s.MiddleName).ThenBy(x => x.s.FirstName).ThenBy(x => x.e.Id);
        var filter = PaymentFilter.Parse(payment);
        var canReadPayments = user.HasPermission(Permissions.PaymentsRead);
        if (filter == PaymentSituation.AVerse && !canReadPayments)
            throw new ForbiddenException("Votre compte ne peut pas consulter les versements.");
        if (filter is null && periodId is not null)
            throw new DomainException("payment", "Choisissez la situation de paiement à vérifier pour ce mois.");

        int total;
        IReadOnlyList<PromotionCount>? counts = null;
        List<(Enrollment e, Student s, Promotion p)> rows;
        IReadOnlyDictionary<Guid, AccountService.EnrollmentAccount> map;
        if (filter is null)
        {
            if (includePromotionCounts)
            {
                counts = await query.GroupBy(x => x.p.Code).OrderBy(g => g.Key)
                    .Select(g => new PromotionCount(g.Key, g.Count())).ToListAsync(ct);
            }
            total = counts?.Sum(g => g.Count) ?? await query.CountAsync(ct);
            // Lorsque la dernière ligne d'une page a été transférée ou supprimée,
            // revenir sur la dernière page réellement existante plutôt qu'afficher une liste vide.
            page = Math.Min(page, Math.Max(1, (int)Math.Ceiling(total / (double)pageSize)));
            rows = (await ordered.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct)).Select(x => (x.e, x.s, x.p)).ToList();
            map = await accounts.ComputeAsync(year.Id, rows.Select(r => r.e.Id).ToList(), null, ct);
        }
        else
        {
            // La situation de paiement se calcule sur le compte : tous les inscrits retenus, puis la page.
            if (periodId is { } pid && !await db.Periods.AsNoTracking().AnyAsync(x => x.Id == pid && x.AcademicYearId == year.Id, ct))
                throw new NotFoundException("Mois introuvable pour cette année scolaire.");
            var all = (await ordered.ToListAsync(ct)).Select(x => (x.e, x.s, x.p)).ToList();
            map = await accounts.ComputeAsync(year.Id, all.Select(r => r.e.Id).ToList(), null, ct);
            var kept = all.Where(r => map.GetValueOrDefault(r.e.Id) is { } entry && PaymentFilter.Matches(filter.Value, entry, periodId)).ToList();
            total = kept.Count;
            if (includePromotionCounts)
                counts = kept.GroupBy(x => x.p.Code).Select(g => new PromotionCount(g.Key, g.Count())).ToList();
            page = Math.Min(page, Math.Max(1, (int)Math.Ceiling(total / (double)pageSize)));
            rows = kept.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        }
        // Le code anonyme actif de cette inscription est l'identifiant affiche
        // dans les champs « Matricule ». La reference interne historique reste
        // preservee pour les paiements, recus et autres annees scolaires.
        var enrollmentIds = rows.Select(r => r.e.Id).ToList();
        var activeCodes = await db.AnonymousCodes.AsNoTracking()
            .Where(c => c.AcademicYearId == year.Id && c.IsActive && enrollmentIds.Contains(c.EnrollmentId))
            .Select(c => new { c.EnrollmentId, c.Code })
            .ToDictionaryAsync(c => c.EnrollmentId, c => c.Code, ct);
        var items = rows.Select(r =>
        {
            var entry = map.GetValueOrDefault(r.e.Id);
            var account = entry?.Account;
            var monthly = canReadPayments && periodId is { } month && account is not null
                ? PaymentFilter.MonthlyLines(account, month).ToList() : null;
            return new StudentListItem(r.s.Id, r.e.Id,
                activeCodes.GetValueOrDefault(r.e.Id) ?? string.Empty, r.s.LastName, r.s.MiddleName, r.s.FirstName, r.s.Gender.ToString(), r.p.Code,
                Labels.Of(r.e.Status), r.s.GuardianPhone, account?.Balance ?? 0, account?.Overdue ?? 0,
                entry is null ? null : CoverageText.Of(entry.Coverage), r.e.EnrolledOn)
            {
                MonthlyPayment = monthly is { Count: > 0 }
                    ? new MonthlyStudentPayment(monthly.Sum(line => line.Paid), monthly.Sum(line => line.Remaining)) : null,
            };
        }).ToList();
        return new PagedResult<StudentListItem>(items, total, page, pageSize) { PromotionCounts = counts };
    }

    /// <summary>Mêmes bornes calendaires pour la liste et le classeur du registre.</summary>
    public static IQueryable<Enrollment> EnrolledInMonth(IQueryable<Enrollment> query, DateOnly? month)
    {
        if (month is not { } start) return query;
        if (start.Day != 1 || start == new DateOnly(9999, 12, 1))
            throw new DomainException("inscritMois", "Le mois d’inscription doit être indiqué par son premier jour.");
        var end = start.AddMonths(1);
        return query.Where(e => e.EnrolledOn >= start && e.EnrolledOn < end);
    }

    public async Task<StudentDto> GetAsync(Guid id, CancellationToken ct = default)
    {
        var s = await db.Students.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Apprenant introuvable.");
        var enrollments = await (from e in db.Enrollments.AsNoTracking()
                                 join y in db.AcademicYears.AsNoTracking() on e.AcademicYearId equals y.Id
                                 join p in db.Promotions.AsNoTracking() on e.PromotionId equals p.Id
                                 where e.StudentId == id
                                 orderby y.StartDate descending
                                 select new EnrollmentDto(e.Id, y.Id, y.Label, p.Id, p.Code, p.Name, e.EnrolledOn, Labels.Of(e.Status), e.ExitDate, e.ExitReason, e.IsReEnrollment))
                                 .ToListAsync(ct);
        var latestEnrollment = enrollments.FirstOrDefault();
        var activeCode = latestEnrollment is null ? null :
            await db.AnonymousCodes.AsNoTracking()
                .Where(c => c.EnrollmentId == latestEnrollment.Id && c.IsActive)
                .Select(c => c.Code).FirstOrDefaultAsync(ct);
        return new StudentDto(s.Id, activeCode ?? string.Empty, s.LastName, s.MiddleName, s.FirstName, s.Gender.ToString(), s.BirthDate, s.BirthPlace, s.Nationality,
            s.Address, s.Phone, s.Email, s.GuardianName, s.GuardianRelation, s.GuardianPhone, s.GuardianPhone2, s.Notes, s.Photo is { Length: > 0 },
            enrollments, s.Version, s.PermanentNumber);
    }

    private void Apply(Student s, StudentUpsert input)
    {
        var v = new ValidationBuilder()
            .Require(IdentityRules.IsValidName(input.LastName), "lastName", "Nom obligatoire : lettres, espaces, apostrophes ou tirets.")
            .Require(IdentityRules.IsValidName(input.MiddleName), "middleName", "Post-nom obligatoire : lettres, espaces, apostrophes ou tirets.")
            .Require(IdentityRules.IsValidName(input.FirstName), "firstName", "Prénom obligatoire : lettres, espaces, apostrophes ou tirets.")
            // Comme dans SCOLIA V79 : date et lieu de naissance, et le contact du parent qui sert aux relances.
            .Require(input.BirthDate is not null, "birthDate", "Date de naissance obligatoire.")
            .Require(input.BirthDate is null || (input.BirthDate <= clock.Today && input.BirthDate > clock.Today.AddYears(-100)), "birthDate", "Date de naissance invalide.")
            .Require(!string.IsNullOrWhiteSpace(input.BirthPlace), "birthPlace", "Lieu de naissance obligatoire.")
            .Require(!string.IsNullOrWhiteSpace(input.GuardianPhone), "guardianPhone", "Contact parent obligatoire : 10 chiffres, par exemple 0812345678.")
            .Require(input.Email is null || input.Email.Length == 0 || (input.Email.Contains('@') && input.Email.Length <= 160), "email", "Adresse e-mail invalide.")
            .Require(IsValidPermanentNumber(input.PermanentNumber), "permanentNumber", "N° permanent : 20 caractères au plus, chiffres, lettres, points, barres ou tirets.");
        Gender gender = Gender.M;
        try { gender = EnumText.Parse<Gender>(input.Gender, "gender", [(Gender.M, "Masculin"), (Gender.F, "Féminin")]); }
        catch (DomainException) { v.Add("gender", "Choisissez le sexe."); }
        string? phone = null, guardianPhone = null, guardianPhone2 = null;
        try { phone = IdentityRules.NormalizePhone(input.Phone); } catch (DomainException e) { v.Add("phone", e.Message); }
        try { guardianPhone = IdentityRules.NormalizePhone(input.GuardianPhone); } catch (DomainException e) { v.Add("guardianPhone", e.Message); }
        try { guardianPhone2 = IdentityRules.NormalizePhone(input.GuardianPhone2); } catch (DomainException e) { v.Add("guardianPhone2", e.Message); }
        if (guardianPhone is not null && guardianPhone == guardianPhone2) v.Add("guardianPhone2", "Le contact parent 2 reprend le contact 1 : laissez-le vide ou saisissez un autre numéro.");
        v.ThrowIfInvalid();

        s.LastName = input.LastName.Trim().ToUpperInvariant();
        s.MiddleName = input.MiddleName.Trim().ToUpperInvariant();
        s.FirstName = TextKey.ProperName(input.FirstName);
        s.Gender = gender;
        s.BirthDate = input.BirthDate;
        s.BirthPlace = Clean(input.BirthPlace);
        s.Nationality = Clean(input.Nationality);
        s.PermanentNumber = Clean(input.PermanentNumber)?.ToUpperInvariant();
        s.Address = Clean(input.Address);
        s.Phone = phone;
        s.Email = Clean(input.Email);
        s.GuardianName = Clean(input.GuardianName);
        s.GuardianRelation = Clean(input.GuardianRelation);
        s.GuardianPhone = guardianPhone;
        s.GuardianPhone2 = guardianPhone2;
        s.Notes = Clean(input.Notes);
        s.RefreshKeys();
    }

    /// <summary>N° permanent EPST : facultatif, recopié tel qu'il figure sur les documents officiels.</summary>
    public static bool IsValidPermanentNumber(string? value) =>
        string.IsNullOrWhiteSpace(value) ||
        (value.Trim().Length <= 20 && value.Trim().All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '/' or '-' or ' '));

    public async Task<IReadOnlyList<DuplicateCandidate>> FindDuplicatesAsync(string lastName, string middleName, string firstName, Guid? excludeId, CancellationToken ct = default)
    {
        var key = Student.BuildIdentityKey(lastName, middleName, firstName);
        var candidates = await db.Students.AsNoTracking().Where(s => s.IdentityKey == key && s.Id != excludeId).ToListAsync(ct);
        var result = new List<DuplicateCandidate>();
        foreach (var c in candidates)
        {
            var latest = await (from e in db.Enrollments.AsNoTracking()
                                join p in db.Promotions.AsNoTracking() on e.PromotionId equals p.Id
                                join y in db.AcademicYears.AsNoTracking() on e.AcademicYearId equals y.Id
                                where e.StudentId == c.Id
                                orderby y.StartDate descending
                                select new { e.Id, p.Code }).FirstOrDefaultAsync(ct);
            // Comme partout ailleurs, l'homonyme est présenté par son code anonyme actif, jamais par la
            // référence technique (INF101…).
            var anonymous = latest is null ? null : await db.AnonymousCodes.AsNoTracking()
                .Where(a => a.EnrollmentId == latest.Id && a.IsActive).Select(a => a.Code).FirstOrDefaultAsync(ct);
            result.Add(new DuplicateCandidate(c.Id, anonymous ?? string.Empty, c.FullName, latest?.Code));
        }
        return result;
    }

    public Task<StudentDto> CreateAsync(StudentCreate input, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        var student = new Student();
        Apply(student, input.Identity);
        var year = await YearContext.CurrentAsync(db, ct);
        if (year.Status == AcademicYearStatus.Closed)
            throw new DomainException("annee", "Cette année scolaire est clôturée : aucune inscription n’est possible.");
        var promotion = await db.Promotions.FirstOrDefaultAsync(p => p.Id == input.PromotionId && p.AcademicYearId == year.Id, ct)
            ?? throw new DomainException("promotionId", "Choisissez une promotion de l'année scolaire courante.");
        if (!promotion.IsActive) throw new DomainException("promotionId", "Cette promotion est désactivée.");
        if (input.EnrolledOn is { } enrolledOn && enrolledOn > clock.Today)
            throw new DomainException("enrolledOn", "La date d'inscription ne peut pas être dans le futur.");
        await EnsureCapacityAsync(promotion, ct);
        if (!input.ConfirmDuplicate)
        {
            var duplicates = await FindDuplicatesAsync(student.LastName, student.MiddleName, student.FirstName, null, ct);
            if (duplicates.Count > 0) throw new DuplicateStudentException(duplicates);
        }
        // Conserver la référence technique historique : reçus et paiements
        // continuent de s'y rattacher. Les écrans utilisent le code anonyme
        // actif de l'inscription plutôt que de révéler cette référence.
        var prefix = promotion.Code;
        var taken = await db.Students.Where(s => s.Matricule.StartsWith(prefix)).Select(s => s.Matricule).ToListAsync(ct);
        student.Matricule = MatriculeGenerator.Next(prefix, taken);
        student.RefreshKeys();
        db.Students.Add(student);
        var enrollment = new Enrollment
        {
            StudentId = student.Id, AcademicYearId = year.Id, PromotionId = promotion.Id, EnrolledOn = input.EnrolledOn ?? clock.Today,
        };
        db.Enrollments.Add(enrollment);
        audit.Record("apprenant.inscrit", "Apprenant", student.Id.ToString(), $"{student.Matricule} {student.FullName} inscrit en {promotion.Code} ({year.Label}).");
        await db.SaveChangesAsync(ct);
        return await GetAsync(student.Id, ct);
    }, ct);

    private async Task EnsureCapacityAsync(Promotion promotion, CancellationToken ct)
    {
        if (promotion.Capacity is null) return;
        var count = await db.Enrollments.CountAsync(e => e.PromotionId == promotion.Id && e.Status == EnrollmentStatus.Actif, ct);
        if (count >= promotion.Capacity) throw new DomainException("promotionId", $"La promotion {promotion.Code} est complète ({promotion.Capacity} places).");
    }

    public Task<StudentDto> UpdateAsync(Guid id, StudentUpsert input, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        var student = await db.Students.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Apprenant introuvable.");
        if (input.Version is not null && input.Version != student.Version)
            throw new ConflictException("Ce dossier a été modifié sur un autre poste. Rechargez-le avant d'enregistrer.");
        var before = $"{student.FullName} | {student.GuardianPhone}";
        var oldName = student.FullName;
        var oldIdentity = student.IdentityKey;
        Apply(student, input);
        // Éviter qu'un renommage fabrique silencieusement un second dossier identique.
        // Un homonyme déjà confirmé peut continuer à être modifié tant que son identité reste inchangée.
        if (student.IdentityKey != oldIdentity &&
            await db.Students.AsNoTracking().AnyAsync(other => other.Id != id && other.IdentityKey == student.IdentityKey, ct))
            throw new ConflictException("Un autre apprenant porte déjà cette identité. Vérifiez le dossier avant de modifier le nom.");
        // Un changement de nom se lit tel quel au journal : ancien et nouveau nom.
        var summary = oldName == student.FullName ? $"Dossier {student.Matricule} modifié." : $"Dossier {student.Matricule} renommé : {oldName} → {student.FullName}.";
        audit.Record(oldName == student.FullName ? "apprenant.modifie" : "apprenant.renomme", "Apprenant", id.ToString(), summary,
            new { avant = before, apres = $"{student.FullName} | {student.GuardianPhone}" });
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }, ct);

    public Task SetPhotoAsync(Guid id, byte[]? content, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        if (content is { Length: > 1_500_000 }) throw new DomainException("photo", "La photo ne doit pas dépasser 1,5 Mo.");
        var student = await db.Students.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Apprenant introuvable.");
        student.Photo = content;
        audit.Record("apprenant.photo", "Apprenant", id.ToString(), $"Photo de {student.Matricule} {(content is null ? "retirée" : "mise à jour")}.");
        await db.SaveChangesAsync(ct);
        return true;
    }, ct);

    public async Task<byte[]?> GetPhotoAsync(Guid id, CancellationToken ct = default) =>
        await db.Students.AsNoTracking().Where(s => s.Id == id).Select(s => s.Photo).FirstOrDefaultAsync(ct);

    public Task<StudentDto> EnrollAsync(Guid studentId, EnrollRequest input, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        var student = await db.Students.FirstOrDefaultAsync(s => s.Id == studentId, ct) ?? throw new NotFoundException("Apprenant introuvable.");
        var promotion = await db.Promotions.FirstOrDefaultAsync(p => p.Id == input.PromotionId, ct) ?? throw new NotFoundException("Promotion introuvable.");
        var year = await YearContext.GetAsync(db, promotion.AcademicYearId, ct);
        if (year.Status == AcademicYearStatus.Closed)
            throw new DomainException("annee", "Cette année scolaire est clôturée : aucune réinscription n’est possible.");
        if (await db.Enrollments.AnyAsync(e => e.StudentId == studentId && e.AcademicYearId == promotion.AcademicYearId, ct))
            throw new ConflictException("Cet apprenant est déjà inscrit pour cette année scolaire.");
        if (!promotion.IsActive)
            throw new DomainException("promotionId", "Cette promotion est désactivée : choisissez une promotion active.");
        if (input.EnrolledOn is { } enrolledOn && enrolledOn > clock.Today)
            throw new DomainException("enrolledOn", "La date d'inscription ne peut pas être dans le futur.");
        await EnsureCapacityAsync(promotion, ct);
        var hadPrevious = await db.Enrollments.AnyAsync(e => e.StudentId == studentId, ct);
        db.Enrollments.Add(new Enrollment
        {
            StudentId = studentId, AcademicYearId = promotion.AcademicYearId, PromotionId = promotion.Id,
            EnrolledOn = input.EnrolledOn ?? clock.Today, IsReEnrollment = hadPrevious,
        });
        audit.Record("apprenant.reinscrit", "Apprenant", studentId.ToString(), $"{student.Matricule} inscrit en {promotion.Code}.");
        await db.SaveChangesAsync(ct);
        return await GetAsync(studentId, ct);
    }, ct);

    public Task ChangeStatusAsync(Guid enrollmentId, StatusChange input, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        var enrollment = await db.Enrollments.Include(e => e.Student).FirstOrDefaultAsync(e => e.Id == enrollmentId, ct) ?? throw new NotFoundException("Inscription introuvable.");
        var year = await YearContext.GetAsync(db, enrollment.AcademicYearId, ct);
        if (year.Status == AcademicYearStatus.Closed)
            throw new DomainException("annee", "Cette inscription appartient à une année clôturée : son statut est archivé.");
        var status = EnumText.Parse(input.Status, "status", StatusLabels);
        if (status != EnrollmentStatus.Actif && string.IsNullOrWhiteSpace(input.Reason))
            throw new DomainException("reason", "Précisez le motif du changement de statut.");
        if (input.Date is { } changeDate && changeDate > clock.Today)
            throw new DomainException("date", "La date du changement de statut ne peut pas être dans le futur.");
        if (input.Date is { } statusDate && statusDate < enrollment.EnrolledOn)
            throw new DomainException("date", "La date du changement de statut ne peut pas précéder l'inscription.");
        if (status == EnrollmentStatus.Actif && enrollment.Status != EnrollmentStatus.Actif)
        {
            var promotion = await db.Promotions.FirstAsync(p => p.Id == enrollment.PromotionId, ct);
            if (!promotion.IsActive)
                throw new DomainException("promotionId", "Cette promotion est désactivée.");
            await EnsureCapacityAsync(promotion, ct);
        }
        var old = enrollment.Status;
        enrollment.Status = status;
        enrollment.ExitDate = status is EnrollmentStatus.Actif or EnrollmentStatus.Suspendu ? null : input.Date ?? clock.Today;
        enrollment.ExitReason = Clean(input.Reason);
        audit.Record("inscription.statut", "Inscription", enrollmentId.ToString(),
            $"{enrollment.Student!.Matricule} : {Labels.Of(old)} → {Labels.Of(status)}.", new { motif = input.Reason });
        await db.SaveChangesAsync(ct);
        return true;
    }, ct);

    /// <summary>Change la promotion d'une inscription. Les paiements déjà affectés sont reportés sur la
    /// rubrique équivalente (même mois ou même frais) de la nouvelle promotion : rien n'est perdu.</summary>
    public Task ChangePromotionAsync(Guid enrollmentId, Guid promotionId, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        var enrollment = await db.Enrollments.Include(e => e.Student).FirstOrDefaultAsync(e => e.Id == enrollmentId, ct) ?? throw new NotFoundException("Inscription introuvable.");
        if (enrollment.PromotionId == promotionId) return true;
        var year = await YearContext.GetAsync(db, enrollment.AcademicYearId, ct);
        if (year.Status == AcademicYearStatus.Closed)
            throw new DomainException("annee", "Cette inscription appartient à une année clôturée : sa promotion est archivée.");
        var target = await db.Promotions.Include(p => p.Fees).FirstOrDefaultAsync(p => p.Id == promotionId, ct) ?? throw new NotFoundException("Promotion introuvable.");
        if (target.AcademicYearId != enrollment.AcademicYearId) throw new DomainException("promotionId", "La nouvelle promotion doit appartenir à la même année scolaire.");
        if (!target.IsActive) throw new DomainException("promotionId", "La promotion de destination est désactivée.");
        await EnsureCapacityAsync(target, ct);
        // Les cotes et décisions sont rattachées aux cours de la promotion originale.
        // Un simple changement administratif de promotion ne doit jamais les masquer.
        if (await db.Grades.AnyAsync(g => g.EnrollmentId == enrollmentId, ct)
            || await db.CourseMarks.AnyAsync(m => m.EnrollmentId == enrollmentId, ct)
            || await db.JuryDecisions.AnyAsync(d => d.EnrollmentId == enrollmentId, ct)
            || await db.DeliberationResults.AnyAsync(d => d.EnrollmentId == enrollmentId, ct)
            || await db.SchoolCycleAssessments.AnyAsync(a => a.EnrollmentId == enrollmentId, ct)
            || await db.EpstConductMarks.AnyAsync(a => a.EnrollmentId == enrollmentId, ct)
            || await db.EpstDecisions.AnyAsync(a => a.EnrollmentId == enrollmentId, ct)
            || await db.EpstRepechageMarks.AnyAsync(a => a.EnrollmentId == enrollmentId, ct)
            || await db.NationalExamResults.AnyAsync(a => a.EnrollmentId == enrollmentId, ct)
            || await db.LmdMarks.AnyAsync(a => a.EnrollmentId == enrollmentId, ct)
            || await db.LmdDecisions.AnyAsync(a => a.EnrollmentId == enrollmentId, ct))
            throw new DomainException("promotionId", "Ce dossier contient des cotes ou résultats. Un transfert pédagogique explicite est nécessaire pour conserver son historique.");
        var source = await db.Promotions.AsNoTracking().Include(p => p.Fees).FirstAsync(p => p.Id == enrollment.PromotionId, ct);
        if (await db.Sponsorships.AnyAsync(s => s.EnrollmentId == enrollmentId && s.IsActive, ct))
            throw new DomainException("promotionId", "Une prise en charge active existe : terminez-la avant de changer de promotion.");

        var allocations = await (from a in db.ReceiptAllocations
                                 join r in db.Receipts on a.ReceiptId equals r.Id
                                 where r.EnrollmentId == enrollmentId
                                 select a).ToListAsync(ct);
        var mapping = new Dictionary<Guid, FeeItem>();
        foreach (var fee in source.Fees)
        {
            var match = fee.Kind == FeeKind.Mensualite
                ? target.Fees.FirstOrDefault(f => f.Kind == FeeKind.Mensualite && f.PeriodId == fee.PeriodId)
                : target.Fees.FirstOrDefault(f => f.Kind == fee.Kind && TextKey.Normalize(f.Label) == TextKey.Normalize(fee.Label));
            if (match is not null) mapping[fee.Id] = match;
        }
        var validReceiptIds = await db.Receipts.Where(r => r.EnrollmentId == enrollmentId && r.Status == OperationStatus.Valide).Select(r => r.Id).ToListAsync(ct);
        foreach (var group in allocations.GroupBy(a => a.FeeItemId))
        {
            var label = source.Fees.FirstOrDefault(f => f.Id == group.Key)?.Label ?? "?";
            if (!mapping.TryGetValue(group.Key, out var newItem))
                throw new DomainException("promotionId", $"Le paiement « {label} » n'a pas d'équivalent dans {target.Code}. Ajoutez ce frais à la promotion ou annulez le reçu.");
            var paidValid = group.Where(a => validReceiptIds.Contains(a.ReceiptId)).Sum(a => a.Amount);
            if (paidValid > newItem.Amount)
                throw new DomainException("promotionId", $"« {label} » : {Money.Number(paidValid)} déjà versé dépasse le montant prévu en {target.Code} ({Money.Number(newItem.Amount)}).");
            foreach (var a in group) a.FeeItemId = newItem.Id;
        }
        // Les réductions déjà acquises d'un forfait terminé suivent la même échéance que les reçus.
        var acquiredCoverage = await (from line in db.SponsorshipLines
                                      join sponsor in db.Sponsorships on line.SponsorshipId equals sponsor.Id
                                      where sponsor.EnrollmentId == enrollmentId && !sponsor.IsActive &&
                                            sponsor.Mode == SponsorshipMode.PartielleResteMensuel
                                      select line).ToListAsync(ct);
        foreach (var line in acquiredCoverage)
        {
            if (!mapping.TryGetValue(line.FeeItemId, out var item))
                throw new DomainException("promotionId", "Une mensualité bénéficiant d'une prise en charge acquise n'a pas d'équivalent dans la destination.");
            line.FeeItemId = item.Id;
        }
        var old = source.Code;
        enrollment.PromotionId = target.Id;
        enrollment.Student!.UpdatedAtUtc = clock.UtcNow;
        audit.Record("inscription.promotion", "Inscription", enrollmentId.ToString(), $"{enrollment.Student.Matricule} : promotion {old} → {target.Code}, paiements reportés.");
        await db.SaveChangesAsync(ct);
        return true;
    }, ct);

    public Task DeleteAsync(Guid id, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        var student = await db.Students.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Apprenant introuvable.");
        if (await db.Receipts.AnyAsync(r => r.StudentId == id, ct))
            throw new DomainException("apprenant", "Ce dossier a des reçus : il ne peut pas être supprimé. Changez son statut en « Sorti ».");
        var enrollments = await db.Enrollments.Where(e => e.StudentId == id).ToListAsync(ct);
        var enrollmentIds = enrollments.Select(e => e.Id).ToList();
        var years = enrollments.Select(e => e.AcademicYearId).Distinct().ToList();
        if (await db.AcademicYears.AnyAsync(y => years.Contains(y.Id) && y.Status == AcademicYearStatus.Closed, ct))
            throw new DomainException("apprenant", "Ce dossier appartient à une année clôturée : son historique doit être conservé.");
        if (await db.Grades.AnyAsync(g => enrollmentIds.Contains(g.EnrollmentId), ct) || await db.Attendance.AnyAsync(a => enrollmentIds.Contains(a.EnrollmentId), ct)
            || await db.CourseMarks.AnyAsync(m => enrollmentIds.Contains(m.EnrollmentId), ct)
            || await db.JuryDecisions.AnyAsync(d => enrollmentIds.Contains(d.EnrollmentId), ct)
            || await db.DeliberationResults.AnyAsync(d => enrollmentIds.Contains(d.EnrollmentId), ct)
            || await db.SchoolCycleAssessments.AnyAsync(a => enrollmentIds.Contains(a.EnrollmentId), ct)
            || await db.EpstConductMarks.AnyAsync(a => enrollmentIds.Contains(a.EnrollmentId), ct)
            || await db.EpstDecisions.AnyAsync(a => enrollmentIds.Contains(a.EnrollmentId), ct)
            || await db.EpstRepechageMarks.AnyAsync(a => enrollmentIds.Contains(a.EnrollmentId), ct)
            || await db.NationalExamResults.AnyAsync(a => enrollmentIds.Contains(a.EnrollmentId), ct)
            || await db.LmdMarks.AnyAsync(a => enrollmentIds.Contains(a.EnrollmentId), ct)
            || await db.LmdDecisions.AnyAsync(a => enrollmentIds.Contains(a.EnrollmentId), ct)
            || await db.LmdDebts.AnyAsync(a => a.StudentId == id, ct)
            || await db.DisciplineDecisions.AnyAsync(a => enrollmentIds.Contains(a.EnrollmentId), ct))
            throw new DomainException("apprenant", "Ce dossier possède un historique pédagogique ou disciplinaire : changez son statut au lieu de le supprimer.");
        // Un code anonyme sans cote ne retient pas le dossier : il part avec lui.
        db.AnonymousCodes.RemoveRange(await db.AnonymousCodes.Where(c => enrollmentIds.Contains(c.EnrollmentId)).ToListAsync(ct));
        var sponsorships = await db.Sponsorships.Include(s => s.Lines).Where(s => enrollmentIds.Contains(s.EnrollmentId)).ToListAsync(ct);
        db.Sponsorships.RemoveRange(sponsorships);
        db.Enrollments.RemoveRange(enrollments);
        // L'accès en ligne d'un étudiant disparaît avec son dossier.
        db.Users.RemoveRange(await db.Users.Where(u => u.StudentId == id).ToListAsync(ct));
        db.Students.Remove(student);
        audit.Record("apprenant.supprime", "Apprenant", id.ToString(), $"Dossier {student.Matricule} {student.FullName} supprimé (aucune opération financière).");
        await db.SaveChangesAsync(ct);
        return true;
    }, ct);

    /// <summary>Groupes d'apprenants partageant la même identité normalisée.</summary>
    public async Task<IReadOnlyList<IReadOnlyList<DuplicateCandidate>>> DuplicateGroupsAsync(CancellationToken ct = default)
    {
        var keys = await db.Students.AsNoTracking().GroupBy(s => s.IdentityKey).Where(g => g.Count() > 1).Select(g => g.Key).ToListAsync(ct);
        var result = new List<IReadOnlyList<DuplicateCandidate>>();
        foreach (var key in keys)
        {
            var students = await db.Students.AsNoTracking().Where(s => s.IdentityKey == key).ToListAsync(ct);
            var ids = students.Select(s => s.Id).ToList();
            // Chaque dossier est présenté par le code anonyme de sa dernière inscription.
            var latest = (await db.Enrollments.AsNoTracking().Where(e => ids.Contains(e.StudentId))
                    .Select(e => new { e.StudentId, e.Id, e.EnrolledOn }).ToListAsync(ct))
                .GroupBy(e => e.StudentId).ToDictionary(g => g.Key, g => g.OrderByDescending(e => e.EnrolledOn).First().Id);
            var codes = await AnonymousDisplay.CodesAsync(db, latest.Values, ct);
            result.Add(students.Select(s => new DuplicateCandidate(s.Id,
                latest.TryGetValue(s.Id, out var e) ? AnonymousDisplay.Of(codes, e) : AnonymousDisplay.Pending, s.FullName, null)).ToList());
        }
        return result;
    }

    // ---------- Réinscriptions ----------
    private static string ExpectedPromotionCode(Promotion source) =>
        Promotion.NormalizeCode(string.IsNullOrWhiteSpace(source.NextPromotionCode)
            ? source.Code : source.NextPromotionCode);

    /// <summary>
    /// Le plan annonce également les promotions manquantes : elles seront créées
    /// au moment de valider, jamais par une simple consultation de l'écran.
    /// En absence de promotion suivante paramétrée, on conserve la promotion actuelle.
    /// </summary>
    public async Task<IReadOnlyList<ReEnrollmentPlanItem>> ReEnrollmentPlanAsync(Guid targetYearId, CancellationToken ct = default)
    {
        var target = await YearContext.GetAsync(db, targetYearId, ct);
        if (target.Status == AcademicYearStatus.Closed)
            throw new DomainException("annee", "L'année cible est clôturée : choisissez une année ouverte pour préparer les réinscriptions.");
        var source = await db.AcademicYears.AsNoTracking().Where(y => y.StartDate < target.StartDate)
            .OrderByDescending(y => y.StartDate).FirstOrDefaultAsync(ct)
            ?? throw new DomainException("annee", "Aucune année précédente à partir de laquelle réinscrire.");
        var targetPromotions = await db.Promotions.AsNoTracking()
            .Where(p => p.AcademicYearId == target.Id).ToListAsync(ct);
        var already = (await db.Enrollments.AsNoTracking().Where(e => e.AcademicYearId == target.Id)
            .Select(e => e.StudentId).ToListAsync(ct)).ToHashSet();
        var map = await accounts.ComputeAsync(source.Id, null, null, ct);
        // Passage de classe d'ITMCD : un jury annuel clôturé décide ; ajourné, l'apprenant reste dans sa promotion (redoublement).
        var jury = await (from r in db.DeliberationResults.AsNoTracking()
                          join session in db.DeliberationSessions.AsNoTracking() on r.SessionId equals session.Id
                          where session.AcademicYearId == source.Id && session.Period == Domain.Deliberation.DeliberationPeriod.Annuel
                              && session.Status == Domain.Deliberation.SessionStatus.Cloturee
                          select new { r.EnrollmentId, r.Final }).ToDictionaryAsync(x => x.EnrollmentId, x => x.Final, ct);
        // Primaire et secondaire : seule une délibération de fin d'année clôturée décide du passage.
        var epst = await (from decision in db.EpstDecisions.AsNoTracking()
                          join session in db.EpstDeliberations.AsNoTracking() on decision.DeliberationId equals session.Id
                          where session.AcademicYearId == source.Id && session.Status == EpstSessionStatus.Cloturee
                              && decision.Final != null
                          select new { decision.EnrollmentId, Final = decision.Final!.Value })
            .ToDictionaryAsync(x => x.EnrollmentId, x => x.Final, ct);
        // Université LMD : décision définitive de l'année (admis, admis avec dettes, ajourné).
        var lmd = await (from decision in db.LmdDecisions.AsNoTracking()
                         join session in db.LmdDeliberations.AsNoTracking() on decision.DeliberationId equals session.Id
                         where session.AcademicYearId == source.Id && session.Status == LmdSessionStatus.Cloturee
                             && decision.Final != null
                         select new { decision.EnrollmentId, Final = decision.Final!.Value })
            .ToDictionaryAsync(x => x.EnrollmentId, x => x.Final, ct);
        var planCodes = await AnonymousDisplay.CodesAsync(db, map.Values.Select(x => x.Enrollment.Id), ct);
        var occupied = await db.Enrollments.AsNoTracking()
            .Where(e => e.AcademicYearId == target.Id && e.Status == EnrollmentStatus.Actif)
            .GroupBy(e => e.PromotionId).Select(g => new { Id = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Id, x => x.Count, ct);
        var proposed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        return map.Values.Where(x => x.Enrollment.Status == EnrollmentStatus.Actif && !already.Contains(x.Enrollment.StudentId))
            .OrderBy(x => x.Promotion.Code).ThenBy(x => x.Enrollment.Student!.LastName)
            .Select(x =>
            {
                var decided = jury.TryGetValue(x.Enrollment.Id, out var final) ? final : (Domain.Deliberation.Outcome?)null;
                var school = epst.TryGetValue(x.Enrollment.Id, out var schoolFinal) ? schoolFinal : (EpstOutcome?)null;
                var university = lmd.TryGetValue(x.Enrollment.Id, out var lmdFinal) ? lmdFinal : (LmdOutcome?)null;
                var stays = decided == Domain.Deliberation.Outcome.Ajourne ||
                            school is { } o && !EpstDeliberationRules.Promotes(o) ||
                            university is { } u && !LmdResultsCalculator.Promotes(u);
                var next = stays ? x.Promotion.Code : ExpectedPromotionCode(x.Promotion);
                // Sans jury annuel, la classe est une suggestion et non une décision de passage.
                // Les places proposées tiennent compte des inscriptions et des autres lignes présélectionnées.
                var destination = targetPromotions.FirstOrDefault(p => p.Code == next);
                var capacity = destination is null ? x.Promotion.Capacity : destination.Capacity;
                var used = destination is null ? 0 : occupied.GetValueOrDefault(destination.Id);
                var reserved = proposed.GetValueOrDefault(next);
                bool sameProgram = destination is null ? ItmConfiguration.CanCreateDestination(x.Promotion, next)
                    : ItmConfiguration.CompatibleDestination(x.Promotion, destination);
                bool available = sameProgram && destination?.IsActive != false && (capacity is null || used + reserved < capacity.Value);
                bool hasDecision = decided.HasValue || school.HasValue || university.HasValue;
                bool selected = available && hasDecision;
                if (selected) proposed[next] = reserved + 1;
                return new ReEnrollmentPlanItem(x.Enrollment.StudentId, AnonymousDisplay.Of(planCodes, x.Enrollment.Id),
                    x.Enrollment.Student!.FullName, x.Promotion.Code, next, x.Account.Balance, selected,
                    decided is { } outcome ? Domain.Deliberation.DeliberationEngine.Label(outcome)
                        : school is { } epstOutcome ? EpstDeliberationRules.Label(epstOutcome)
                        : university is { } lmdOutcome ? LmdResultsCalculator.Label(lmdOutcome) : null);
            }).ToList();
    }

    /// <summary>Conserve la désignation scolaire quand la progression d'année est reconnaissable.</summary>
    private static string SuggestedPromotionName(Promotion source, string code)
    {
        if (string.Equals(source.Code, code, StringComparison.OrdinalIgnoreCase)) return source.Name;
        string[] levels = ["Première", "Deuxième", "Troisième", "Quatrième", "Cinquième", "Sixième"];
        int nextLevel = char.IsAsciiDigit(code[^1]) ? code[^1] - '0' : 0;
        if (source.Level >= 1 && source.Level <= levels.Length && nextLevel >= 1 && nextLevel <= levels.Length)
        {
            var previous = levels[source.Level - 1];
            if (source.Name.StartsWith(previous + " ", StringComparison.OrdinalIgnoreCase))
                return levels[nextLevel - 1] + source.Name[previous.Length..];
        }
        return $"Promotion {code}";
    }

    /// <summary>
    /// Création atomique d'une promotion absente dans l'année cible.
    /// Les frais sont repris comme paramètres initiaux de la classe d'origine.
    /// Le calendrier est toujours celui de l'année cible, jamais celui des anciens mois.
    /// </summary>
    private static Promotion CopyPromotionForYear(Promotion sourcePromotion, AcademicYear sourceYear,
        AcademicYear targetYear, string code, IReadOnlyDictionary<Guid, FeeCategory> categories)
    {
        var sameLevel = string.Equals(code, sourcePromotion.Code, StringComparison.OrdinalIgnoreCase);
        if (!ItmConfiguration.CanCreateDestination(sourcePromotion, code))
            throw new DomainException("choices", "Créez explicitement la prochaine promotion ITM/IEM avec la même section et approche avant de réinscrire.");
        var created = new Promotion
        {
            AcademicYearId = targetYear.Id,
            Code = code,
            Name = SuggestedPromotionName(sourcePromotion, code),
            SectionId = sourcePromotion.SectionId,
            // Une classe du primaire ou du secondaire reste dans son cycle scolaire.
            SchoolCycleId = sourcePromotion.SchoolCycleId,
            AcademicUnitId = sourcePromotion.AcademicUnitId,
            ItmSectionCode = sourcePromotion.ItmSectionCode, ItmApproach = sourcePromotion.ItmApproach,
            Level = sameLevel ? sourcePromotion.Level : char.IsAsciiDigit(code[^1])
                ? code[^1] - '0' : sourcePromotion.Level,
            Capacity = sourcePromotion.Capacity,
            IsActive = true,
            NextPromotionCode = sameLevel ? sourcePromotion.NextPromotionCode : null,
        };
        if (!sameLevel && created.ItmSectionCode is { } section && created.ItmApproach is { } method)
            created.Name = ItmConfiguration.PromotionName(section, created.Level, method);
        PromotionFeeCopy.Into(sourcePromotion, sourceYear, created, targetYear, categories);
        return created;
    }

    public Task<int> ReEnrollAsync(ReEnrollmentRequest input, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        var target = await YearContext.GetAsync(db, input.TargetYearId, ct);
        if (target.Status == AcademicYearStatus.Closed)
            throw new DomainException("annee", "L'année cible est clôturée : aucune réinscription n'est possible.");
        var sourceYear = await db.AcademicYears.AsNoTracking()
            .Where(y => y.StartDate < target.StartDate).OrderByDescending(y => y.StartDate)
            .FirstOrDefaultAsync(ct) ?? throw new DomainException("annee", "Aucune année précédente pour ces réinscriptions.");
        var sourceEnrollments = await db.Enrollments.AsNoTracking()
            .Where(e => e.AcademicYearId == sourceYear.Id && e.Status == EnrollmentStatus.Actif)
            .ToDictionaryAsync(e => e.StudentId, ct);
        var templates = await db.Promotions.AsNoTracking().Include(p => p.Fees)
            .Where(p => p.AcademicYearId == sourceYear.Id).ToDictionaryAsync(p => p.Id, ct);
        var destinations = await db.Promotions.Where(p => p.AcademicYearId == target.Id).ToListAsync(ct);
        var categories = await db.FeeCategories.AsNoTracking().ToDictionaryAsync(c => c.Id, ct);
        var byId = destinations.ToDictionary(p => p.Id);
        var enrolled = (await db.Enrollments.AsNoTracking().Where(e => e.AcademicYearId == target.Id)
            .Select(e => e.StudentId).ToListAsync(ct)).ToHashSet();
        var capacities = await db.Enrollments.AsNoTracking()
            .Where(e => e.AcademicYearId == target.Id && e.Status == EnrollmentStatus.Actif)
            .GroupBy(e => e.PromotionId).Select(g => new { Id = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Id, x => x.Count, ct);
        var processed = new HashSet<Guid>();
        var count = 0;
        foreach (var choice in input.Choices)
        {
            if (!processed.Add(choice.StudentId))
                throw new DomainException("choices", "Un apprenant apparaît plusieurs fois dans le même lot.");
            if (enrolled.Contains(choice.StudentId)) continue; // répétition sans doublon
            if (!sourceEnrollments.TryGetValue(choice.StudentId, out var previous)
                || !templates.TryGetValue(previous.PromotionId, out var sourcePromotion))
                throw new DomainException("choices", "Un apprenant sélectionné n'a pas d'inscription active dans l'année précédente.");

            Promotion promotion;
            if (choice.PromotionId is { } promotionId && promotionId != Guid.Empty)
            {
                if (!byId.TryGetValue(promotionId, out var existingPromotion))
                    throw new DomainException("choices", "Promotion cible invalide pour cette année.");
                promotion = existingPromotion;
            }
            else
            {
                var code = Promotion.NormalizeCode(choice.PromotionCode);
                // Progression normale, ou redoublement décidé par le jury (même code de promotion).
                if (code.Length == 0 || (code != ExpectedPromotionCode(sourcePromotion) && code != sourcePromotion.Code))
                    throw new DomainException("choices", "La promotion à créer ne correspond pas à la progression scolaire configurée.");
                promotion = destinations.FirstOrDefault(p => p.Code == code)!;
                if (promotion is null)
                {
                    promotion = CopyPromotionForYear(sourcePromotion, sourceYear, target, code, categories);
                    db.Promotions.Add(promotion);
                    if (ItmPrograms.Find(promotion.ItmSectionCode, promotion.Level, promotion.ItmApproach) is { } official)
                    {
                        db.Courses.AddRange(ItmPrograms.Build(promotion, official));
                        promotion.ItmProgramReference = official.Version + " · " + official.Source;
                    }
                    destinations.Add(promotion);
                    byId.Add(promotion.Id, promotion);
                    audit.Record("promotion.creee.reinscription", "Promotion", promotion.Id.ToString(),
                        $"Promotion {code} créée automatiquement pour {target.Label}, frais repris de {sourcePromotion.Code}.");
                }
            }
            if (!ItmConfiguration.CompatibleDestination(sourcePromotion, promotion))
                throw new DomainException("choices", "La réinscription automatique ne peut pas mélanger les sections ou approches APC/APO. Vérifiez la promotion cible.");
            if (!promotion.IsActive)
                throw new DomainException("choices", $"La promotion {promotion.Code} existe mais est désactivée. Activez-la avant la réinscription.");
            var occupied = capacities.GetValueOrDefault(promotion.Id);
            if (promotion.Capacity is { } limit && occupied >= limit)
                throw new DomainException("choices", $"La promotion {promotion.Code} est complète ({limit} places).");
            capacities[promotion.Id] = occupied + 1;
            db.Enrollments.Add(new Enrollment
            {
                StudentId = choice.StudentId, AcademicYearId = target.Id, PromotionId = promotion.Id,
                EnrolledOn = clock.Today, IsReEnrollment = true,
            });
            count++;
        }
        audit.Record("reinscription.lot", "Inscription", null, $"{count} réinscription(s) pour {target.Label}.");
        await db.SaveChangesAsync(ct);
        return count;
    }, ct);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
