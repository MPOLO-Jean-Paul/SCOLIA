using Microsoft.EntityFrameworkCore;
using Scolia.Application.Abstractions;
using Scolia.Application.Common;
using Scolia.Application.Dtos;
using Scolia.Domain.Common;
using Scolia.Domain.Discipline;
using Scolia.Domain.School;
using Scolia.Domain.Security;
using Scolia.Domain.Students;

namespace Scolia.Application.Services;

/// <summary>Résultat d'un export de cartes : le fichier, son nom, et les compteurs affichés à l'utilisateur.</summary>
public sealed record CardExportResult(byte[] Bytes, string FileName, int Cards, int Pages, int Skipped);

/// <summary>
/// Cartes d'accès aux examens (version 79) : sélection des apprenants, diagnostic des identités, export PDF
/// et historique des lots. Les sortis et suspendus sont exclus par défaut.
/// </summary>
public sealed class CardService(IAppDbContext db, IWriteGate gate, IAuditLog audit, IClock clock, ICurrentUser user, IDocumentService documents)
{
    private sealed record CandidateRow(Guid EnrollmentId, Guid PromotionId, string Matricule, string LastName, string MiddleName, string FirstName, string Promotion,
        EnrollmentStatus Effective, bool Duplicate, bool HasAnonymousCode);

    public async Task<IReadOnlyList<CardCandidateDto>> CandidatesAsync(Guid? promotionId, string? search, bool includeLeft, CancellationToken ct = default)
    {
        var year = await YearContext.CurrentAsync(db, ct);
        var rows = await CandidateRowsAsync(year, promotionId, null, ct);
        var term = TextKey.Normalize(search);
        return rows
            .Where(r => term.Length == 0 || TextKey.Normalize($"{r.Matricule} {r.LastName} {r.MiddleName} {r.FirstName}").Contains(term, StringComparison.Ordinal))
            .OrderBy(r => r.Promotion).ThenBy(r => r.LastName).ThenBy(r => r.FirstName)
            .Select(r => new CardCandidateDto(r.EnrollmentId, r.Matricule, Name(r), r.Promotion, Labels.Of(r.Effective),
                StudentCardRules.Eligible(r.Effective, includeLeft),
                StudentCardRules.IdentityComplete(r.LastName, r.FirstName), r.Duplicate,
                r.HasAnonymousCode))
            .ToList();
    }

    /// <summary>
    /// Exporte les cartes des apprenants choisis. Les identités incomplètes, les matricules répétés et, sauf demande,
    /// les sortis et suspendus sont écartés et comptés. Un export réussi est inscrit dans l'historique.
    /// </summary>
    public Task<CardExportResult> ExportAsync(CardExportRequest input, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        var copies = StudentCardRules.Copies(input.Copies);
        var session = StudentCardRules.SessionLabel(input.Month, input.Year);
        var requested = input.EnrollmentIds.Distinct().ToList();
        if (requested.Count == 0) throw new DomainException("cartes", "Sélectionnez au moins un apprenant à imprimer.");

        var year = await YearContext.CurrentAsync(db, ct);
        var rows = await CandidateRowsAsync(year, null, requested, ct);
        var selected = rows
            // Sans code anonyme, la carte est imprimée avec la rubrique MATRICULE laissée vide ; le code est relu à
            // chaque export, si bien qu'une carte réimprimée après la génération des codes le porte automatiquement.
            .Where(r => StudentCardRules.Eligible(r.Effective, input.IncludeLeft) && StudentCardRules.IdentityComplete(r.LastName, r.FirstName) && !r.Duplicate)
            .OrderBy(r => r.Promotion).ThenBy(r => r.LastName).ThenBy(r => r.FirstName)
            .ToList();
        var skipped = requested.Count - selected.Count;
        if (selected.Count == 0)
            throw new DomainException("cartes", "Aucune carte à imprimer : les apprenants choisis sont sortis ou suspendus, ou leur identité est incomplète.");
        foreach (var r in selected)
        {
            StudentCardRules.EnsureFits(r.LastName, "nom");
            StudentCardRules.EnsureFits(r.MiddleName, "post-nom");
            StudentCardRules.EnsureFits(r.FirstName, "prénom");
        }

        var school = await db.Schools.AsNoTracking().OrderBy(x => x.CreatedAtUtc).FirstAsync(ct);
        if (school.Logo is not { Length: > 0 })
            throw new DomainException("cartes",
                "Le logo de votre établissement n'est pas configuré. Ajoutez-le dans Paramètres > Établissement avant d'imprimer les cartes d'accès.");
        // Couleur unique par identifiant de promotion, y compris pour
        // deux cycles qui reutilisent le meme code de classe (ex. P1).
        // La liste complete de l'annee stabilise les exports partiels.
        var promotionIds = await db.Promotions.AsNoTracking()
            .Where(p => p.AcademicYearId == year.Id).Select(p => p.Id).ToListAsync(ct);
        var bands = StudentCardRules.PromotionBandColors(
            promotionIds.Select(id => id.ToString("D")));
        // Les cartes reprennent l'identité et le logo propres à l'établissement actif. Le cachet n'est pas imprimé :
        // l'établissement appose son cachet original à la main sur la carte imprimée.
        var header = new SchoolCardHeader(
            school.Country ?? string.Empty,
            school.CardMinistry,
            school.CardDirection,
            school.CardDivision,
            school.CardZone ?? school.City,
            CardHeaderDefaults.Or(school.CardInstitute, school.Name),
            CardHeaderDefaults.Or(school.CardAddress, school.Address ?? school.City ?? string.Empty),
            school.Logo,
            school.Phone, school.Email, school.Website, school.Motto);
        var cards = new List<CardItem>();
        foreach (var r in selected)
        {
            var qr = $"{school.Name} | {session} | {year.Label} | {r.Matricule} | {Name(r)} | {r.Promotion}";
            for (var i = 0; i < copies; i++)
                cards.Add(new CardItem(r.LastName, r.MiddleName, r.FirstName, r.Promotion, bands.GetValueOrDefault(r.PromotionId.ToString("D"), StudentCardRules.BandPalette[0]), qr, r.Matricule));
        }

        var word = string.Equals(input.Format, "docx", StringComparison.OrdinalIgnoreCase);
        var document = new CardDocument(header, session, year.Label, cards);
        var bytes = word ? documents.StudentCardsWord(document) : documents.StudentCards(document);
        var promotions = selected.Select(r => r.Promotion).Distinct().ToList();
        var label = promotions.Count == 1 ? promotions[0] : "Plusieurs promotions";
        var pages = StudentCardRules.PagesFor(cards.Count);
        var extension = word ? "docx" : "pdf";
        var fileName = $"cartes-{input.Year}-{input.Month:00}-{label.Replace(' ', '-')}.{extension}";
        var batch = new CardBatch
        {
            Session = session, PromotionLabel = label, StudentCount = selected.Count, CardCount = cards.Count, PageCount = pages,
            Format = word ? "Word" : "PDF", FileName = fileName, CreatedByName = user.Name,
        };
        db.CardBatches.Add(batch);
        audit.Record("cartes.export", "CarteAcces", batch.Id.ToString(), $"{cards.Count} carte(s) sur {pages} page(s), session {session}, {label}.");
        await db.SaveChangesAsync(ct);
        return new CardExportResult(bytes, fileName, cards.Count, pages, skipped);
    }, ct);

    private sealed record IdentityRow(Guid EnrollmentId, Guid StudentId, Guid PromotionId, string LastName, string MiddleName,
        string FirstName, string Promotion, string PermanentNumber, EnrollmentStatus Effective, bool Duplicate, bool HasPhoto);

    private static string OfficialNumber(string? number) => string.IsNullOrWhiteSpace(number) ? "" : number.Trim();

    /// <summary>Cartes d'identité scolaire : le numéro permanent officiel est la seule référence imprimée.
    /// Le code anonyme d'examen et l'ancienne référence technique ne sont jamais consultés.</summary>
    public async Task<IReadOnlyList<IdentityCardCandidateDto>> IdentityCandidatesAsync(Guid? promotionId, string? search, CancellationToken ct = default)
    {
        var year = await YearContext.CurrentAsync(db, ct);
        var rows = await IdentityRowsAsync(year, ct);
        var term = TextKey.Normalize(search);
        return rows.Where(r => (promotionId is null || promotionId == r.PromotionId) &&
                (term.Length == 0 || TextKey.Normalize($"{r.LastName} {r.MiddleName} {r.FirstName} {r.PermanentNumber}").Contains(term, StringComparison.Ordinal)))
            .OrderBy(r => r.Promotion).ThenBy(r => r.LastName).ThenBy(r => r.FirstName)
            .Select(r => new IdentityCardCandidateDto(r.EnrollmentId, r.PermanentNumber,
                StudentCardRules.FullName(r.LastName, r.MiddleName, r.FirstName), r.Promotion, Labels.Of(r.Effective),
                r.Effective == EnrollmentStatus.Actif, StudentCardRules.IdentityComplete(r.LastName, r.FirstName),
                r.Duplicate, r.HasPhoto)).ToList();
    }

    public Task<CardExportResult> ExportIdentityAsync(IdentityCardExportRequest input, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        var copies = StudentCardRules.Copies(input.Copies);
        var requested = input.EnrollmentIds?.Distinct().ToHashSet() ?? [];
        if (requested.Count == 0) throw new DomainException("cartes", "Sélectionnez au moins un dossier actif.");
        if (requested.Count > 1000 || requested.Count * copies > 2000)
            throw new DomainException("cartes", "Ce lot est trop volumineux. Imprimez-le par promotion.");
        var year = await YearContext.CurrentAsync(db, ct);
        var selected = (await IdentityRowsAsync(year, ct)).Where(r => requested.Contains(r.EnrollmentId) &&
            r.Effective == EnrollmentStatus.Actif && StudentCardRules.IdentityComplete(r.LastName, r.FirstName) && !r.Duplicate)
            .OrderBy(r => r.Promotion).ThenBy(r => r.LastName).ThenBy(r => r.FirstName).ToList();
        if (selected.Count == 0) throw new DomainException("cartes", "Aucun dossier actif et complet ne peut être imprimé.");
        foreach (var r in selected)
        {
            StudentCardRules.EnsureFits(r.LastName, "nom");
            StudentCardRules.EnsureFits(r.MiddleName, "post-nom");
            StudentCardRules.EnsureFits(r.FirstName, "prénom");
            StudentCardRules.EnsureFits(r.PermanentNumber, "numéro permanent");
        }
        var school = await db.Schools.AsNoTracking().OrderBy(s => s.CreatedAtUtc).FirstAsync(ct);
        if (school.Logo is not { Length: > 0 }) throw new DomainException("cartes",
            "Ajoutez le logo de votre établissement dans les paramètres avant de créer les cartes d'identité scolaire.");
        var header = new SchoolCardHeader(
            school.Country ?? string.Empty, school.CardMinistry, school.CardDirection, school.CardDivision,
            school.CardZone ?? school.City, CardHeaderDefaults.Or(school.CardInstitute, school.Name),
            CardHeaderDefaults.Or(school.CardAddress, school.Address ?? school.City ?? string.Empty),
            school.Logo, school.Phone, school.Email, school.Website, school.Motto);
        var promotionIds = await db.Promotions.AsNoTracking().Where(p => p.AcademicYearId == year.Id).Select(p => p.Id).ToListAsync(ct);
        var bands = StudentCardRules.PromotionBandColors(promotionIds.Select(id => id.ToString("D")));
        var photos = new Dictionary<Guid, byte[]>();
        // La photo reste facultative. Lire seulement les dossiers sélectionnés, sans jamais retourner
        // les données binaires dans les candidats ni les écrire dans les journaux.
        if (input.IncludePhoto)
        {
            var photoIds = selected.Where(r => r.HasPhoto).Select(r => r.StudentId).Distinct().ToArray();
            var photoRows = await db.Students.AsNoTracking().Where(s => photoIds.Contains(s.Id) && s.Photo != null)
                .Select(s => new { s.Id, s.Photo }).ToListAsync(ct);
            long budget = 0;
            foreach (var r in photoRows)
            {
                if (r.Photo is not { Length: > 0 and <= 1_500_000 } photo || !IsIdentityPhoto(photo)) continue;
                budget += photo.Length;
                if (budget > 60_000_000) throw new DomainException("cartes", "Les photos de ce lot dépassent la capacité d'impression. Sélectionnez une promotion ou désactivez les photos.");
                photos[r.Id] = photo;
            }
        }
        var kind = InstitutionProfiles.Canonicalize(school.InstitutionType) == InstitutionProfiles.SuperieurLmd
            ? StudentCardKind.UniversityIdentity : StudentCardKind.PupilIdentity;
        var cards = new List<CardItem>();
        foreach (var r in selected)
            for (var i = 0; i < copies; i++)
                cards.Add(new CardItem(r.LastName, r.MiddleName, r.FirstName, r.Promotion,
                    bands.GetValueOrDefault(r.PromotionId.ToString("D"), StudentCardRules.BandPalette[0]),
                    string.Empty, PermanentNumber: r.PermanentNumber, IdentityPhoto: photos.GetValueOrDefault(r.StudentId)));
        var document = new CardDocument(header, string.Empty, year.Label, cards, kind);
        var bytes = documents.StudentCards(document);
        var pages = 2 * StudentCardRules.PagesFor(cards.Count);
        var fileName = $"cartes-{(kind == StudentCardKind.UniversityIdentity ? "etudiants" : "eleves")}-{year.Label}.pdf";
        // Un aperçu n'altère ni le dossier ni l'historique des cartes d'examen. L'export est journalisé sans noms.
        if (!input.Preview)
        {
            audit.Record("cartes.identite.export", "CarteIdentite", year.Id.ToString(), $"{cards.Count} carte(s), {pages} page(s).");
            await db.SaveChangesAsync(ct);
        }
        return new CardExportResult(bytes, fileName, cards.Count, pages, requested.Count - selected.Count);
    }, ct);

    private static bool IsIdentityPhoto(byte[] photo)
    {
        // Limiter aussi les dimensions décompressées : un petit fichier peut annoncer
        // une image énorme. Seuls PNG/JPEG existants et de taille plausible sont imprimés.
        static bool Fits(uint width, uint height) => width > 0 && height > 0 &&
            width <= 4096 && height <= 4096 && (ulong)width * height <= 8_000_000;
        static bool IsFrame(int marker) => marker is 0xc0 or 0xc1 or 0xc2 or 0xc3 or 0xc5 or 0xc6 or 0xc7 or 0xc9 or 0xca or 0xcb or 0xcd or 0xce or 0xcf;
        if (photo.Length >= 24 && photo.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a }) &&
            photo.AsSpan(12, 4).SequenceEqual("IHDR"u8))
            return Fits(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(photo.AsSpan(16, 4)),
                System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(photo.AsSpan(20, 4)));
        if (photo.Length < 4 || photo[0] != 0xff || photo[1] != 0xd8) return false;
        var position = 2;
        while (position + 3 < photo.Length)
        {
            if (photo[position++] != 0xff) return false;
            while (position < photo.Length && photo[position] == 0xff) position++;
            if (position >= photo.Length) return false;
            var marker = photo[position++];
            if (marker is 0xd9 or 0xda || position + 2 > photo.Length) return false;
            var length = (photo[position] << 8) | photo[position + 1];
            if (length < 2 || position + length > photo.Length) return false;
            if (IsFrame(marker))
                return length >= 7 && Fits((uint)((photo[position + 5] << 8) | photo[position + 6]),
                    (uint)((photo[position + 3] << 8) | photo[position + 4]));
            position += length;
        }
        return false;
    }

    private async Task<List<IdentityRow>> IdentityRowsAsync(AcademicYear year, CancellationToken ct)
    {
        // La base native est propre à l'établissement. Aucun identifiant hors année active ne peut entrer dans le lot.
        // Ne joindre ni AnonymousCodes ni la référence technique Student.Matricule.
        var source = await (from e in db.Enrollments.AsNoTracking()
                            join s in db.Students.AsNoTracking() on e.StudentId equals s.Id
                            join p in db.Promotions.AsNoTracking() on e.PromotionId equals p.Id
                            where e.AcademicYearId == year.Id && p.AcademicYearId == year.Id
                            select new { e.Id, e.StudentId, e.PromotionId, e.Status, s.LastName, s.MiddleName, s.FirstName,
                                s.PermanentNumber, Promotion = p.Code, HasPhoto = s.Photo != null && s.Photo.Length > 0 }).ToListAsync(ct);
        var ids = source.Select(r => r.Id).ToList();
        var decisions = (await db.DisciplineDecisions.AsNoTracking().Where(d => ids.Contains(d.EnrollmentId) &&
            d.State == DecisionState.Validee).ToListAsync(ct)).GroupBy(d => d.EnrollmentId).ToDictionary(g => g.Key, g => g.ToList());
        var repeated = StudentCardRules.DuplicateMatricules(source.Select(r => OfficialNumber(r.PermanentNumber)));
        return source.Select(r => new IdentityRow(r.Id, r.StudentId, r.PromotionId, r.LastName, r.MiddleName, r.FirstName,
            r.Promotion, OfficialNumber(r.PermanentNumber),
            DisciplineRules.EffectiveStatus(r.Status, decisions.TryGetValue(r.Id, out var mine) ? mine : [], clock.Today),
            repeated.Contains(OfficialNumber(r.PermanentNumber)), r.HasPhoto)).ToList();
    }

    /// <summary>Derniers exports réussis. L'historique ne contient pas la liste nominative.</summary>
    public async Task<IReadOnlyList<CardBatchDto>> BatchesAsync(CancellationToken ct = default) =>
        (await db.CardBatches.AsNoTracking().OrderByDescending(b => b.CreatedAtUtc).Take(50).ToListAsync(ct))
        .Select(b => new CardBatchDto(b.Id, b.CreatedAtUtc, b.Session, b.PromotionLabel, b.StudentCount, b.CardCount, b.PageCount, b.Format, b.FileName, b.CreatedByName))
        .ToList();

    /// <summary>Inscriptions de l'année avec leur statut effectif (la discipline compte) et le signalement des matricules répétés.</summary>
    private async Task<List<CandidateRow>> CandidateRowsAsync(AcademicYear year, Guid? promotionId, IReadOnlyCollection<Guid>? only, CancellationToken ct)
    {
        // Le contrôle des matricules est global sur l'année : un filtre de promotion ou
        // une sélection d'export ne doit jamais dissimuler un doublon situé ailleurs.
        var yearRows = await (from e in db.Enrollments.AsNoTracking()
                              join s in db.Students.AsNoTracking() on e.StudentId equals s.Id
                              join p in db.Promotions.AsNoTracking() on e.PromotionId equals p.Id
                              where e.AcademicYearId == year.Id
                              select new { e.Id, e.PromotionId, e.Status, s.Matricule, s.LastName,
                                           s.MiddleName, s.FirstName, Promotion = p.Code, Section = p.Section != null ? p.Section.Code : null })
                             .ToListAsync(ct);
        var allIds = yearRows.Select(x => x.Id).ToList();
        var codes = await db.AnonymousCodes.AsNoTracking()
            .Where(c => c.AcademicYearId == year.Id && c.IsActive && allIds.Contains(c.EnrollmentId))
            .Select(c => new { c.EnrollmentId, c.Code })
            .ToDictionaryAsync(c => c.EnrollmentId, c => c.Code, ct);
        // Le code anonyme ACTIF prime sur l'ancien matricule interne.
        var repeated = StudentCardRules.DuplicateMatricules(
            yearRows.Select(x => codes.GetValueOrDefault(x.Id) ?? string.Empty));
        var items = yearRows
            .Where(x => (promotionId is null || x.PromotionId == promotionId)
                        && (only is null || only.Contains(x.Id)))
            .ToList();
        var ids = items.Select(x => x.Id).ToList();
        var decisions = (await db.DisciplineDecisions.AsNoTracking()
            .Where(d => ids.Contains(d.EnrollmentId) && d.State == DecisionState.Validee).ToListAsync(ct))
            .GroupBy(d => d.EnrollmentId).ToDictionary(g => g.Key, g => g.ToList());
        var today = clock.Today;
        return items.Select(x => new CandidateRow(
            // Code anonyme actif, ou rien : la référence technique (INF101…) n'apparaît jamais sur une carte.
            x.Id, x.PromotionId, codes.GetValueOrDefault(x.Id) ?? string.Empty,
            x.LastName, x.MiddleName, x.FirstName, x.Promotion,
            DisciplineRules.EffectiveStatus(x.Status, decisions.TryGetValue(x.Id, out var mine) ? mine : [], today),
            repeated.Contains(codes.GetValueOrDefault(x.Id) ?? string.Empty),
            codes.ContainsKey(x.Id))).ToList();
    }

    private static string Name(CandidateRow r) => string.Join(' ', new[] { r.LastName, r.MiddleName, r.FirstName }.Where(x => !string.IsNullOrWhiteSpace(x)));

    private static string JoinNonEmpty(params string?[] values) => string.Join(" · ", values.Where(v => !string.IsNullOrWhiteSpace(v)));
}
