using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scolia.Infrastructure.Persistence;
using Scolia.Domain.Common;
using Scolia.Domain.Students;

namespace Scolia.Tests;

/// <summary>Règles des cartes d'accès : format A4, pagination, exemplaires, session, couleurs et exclusions.</summary>
public sealed class StudentCardRulesTests
{
    [Fact]
    public void Eight_cards_fit_per_page_and_the_grid_stays_on_the_sheet()
    {
        Assert.Equal(0, StudentCardRules.PagesFor(0));
        Assert.Equal(1, StudentCardRules.PagesFor(8));
        Assert.Equal(2, StudentCardRules.PagesFor(9));
        Assert.Equal(126, StudentCardRules.PagesFor(1001));
        Assert.True(StudentCardRules.FitsOnPage());
    }

    [Fact]
    public void Copies_go_from_one_to_five()
    {
        Assert.Throws<DomainException>(() => StudentCardRules.Copies(0));
        Assert.Throws<DomainException>(() => StudentCardRules.Copies(6));
        Assert.Equal(5, StudentCardRules.Copies(5));
    }

    [Fact]
    public void Session_is_written_in_capitals_with_the_month_and_year()
    {
        Assert.Equal("SEPTEMBRE 2026", StudentCardRules.SessionLabel(9, 2026));
        Assert.Throws<DomainException>(() => StudentCardRules.SessionLabel(13, 2026));
    }

    [Fact]
    public void Promotion_colours_match_the_v79_band_and_others_are_neutral()
    {
        // Une même filière, une même bande : ACC1, ACC2 et ACC3 ensemble, INF à part ; la section prime sur le code.
        Assert.Equal(StudentCardRules.FiliereKey(null, "ACC1"), StudentCardRules.FiliereKey(null, "ACC3"));
        Assert.NotEqual(StudentCardRules.FiliereKey(null, "ACC1"), StudentCardRules.FiliereKey(null, "INF1"));
        Assert.Equal(StudentCardRules.FiliereKey("SI", "INF1"), StudentCardRules.FiliereKey("si", "L3 MSI"));
        var keys = new[] { "ACC1", "ACC2", "ACC3", "INF1", "INF2", "INF3", "TLM1" }.Select(c => StudentCardRules.FiliereKey(null, c)).ToList();
        var bands = StudentCardRules.BandColors(keys);
        Assert.Equal(3, bands.Count);
        Assert.Equal(3, bands.Values.Distinct().Count());
        Assert.Equal(bands, StudentCardRules.BandColors(keys.AsEnumerable().Reverse()));
    }

    [Fact]
    public void Chaque_promotion_a_une_couleur_unique_y_compris_dans_une_meme_filiere()
    {
        var promotions = new[] { "ACC1", "ACC2", "ACC3", "INF1", "INF2", "INF3" };
        var bands = StudentCardRules.PromotionBandColors(promotions);
        Assert.Equal(6, bands.Count);
        Assert.Equal(6, bands.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.NotEqual(bands["ACC1"], bands["ACC2"]);
        Assert.NotEqual(bands["INF1"], bands["INF3"]);
        Assert.Equal(bands.OrderBy(x => x.Key).Select(x => x.Value),
            StudentCardRules.PromotionBandColors(promotions.Reverse())
                .OrderBy(x => x.Key).Select(x => x.Value));
        Assert.All(bands.Values, color => Assert.Matches("^#[0-9A-F]{6}$", color));

        // Deux promotions pouvant porter un code visible identique dans
        // deux cycles sont identifiees par leur ID unique.
        var ids = new[] { Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D") };
        var sameVisibleCode = StudentCardRules.PromotionBandColors(ids);
        Assert.NotEqual(sameVisibleCode[ids[0]], sameVisibleCode[ids[1]]);
    }

    [Fact]
    public void Palette_extensible_ne_repete_pas_la_bande_apres_douze_promotions()
    {
        var promotions = Enumerable.Range(1, 60).Select(i => $"CL{i:00}").ToList();
        var bands = StudentCardRules.PromotionBandColors(promotions);
        Assert.Equal(60, bands.Count);
        Assert.Equal(60, bands.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Only_active_students_are_eligible_unless_left_ones_are_requested()
    {
        Assert.True(StudentCardRules.Eligible(EnrollmentStatus.Actif, includeLeft: false));
        Assert.False(StudentCardRules.Eligible(EnrollmentStatus.Suspendu, includeLeft: false));
        Assert.False(StudentCardRules.Eligible(EnrollmentStatus.Sorti, includeLeft: false));
        Assert.True(StudentCardRules.Eligible(EnrollmentStatus.Sorti, includeLeft: true));
    }

    [Fact]
    public void Matricule_repeté_dans_une_autre_promotion_reste_bloqué_après_filtrage()
    {
        // Le filtrage ne doit jamais masquer un dossier ayant le même matricule.
        var yearMatricules = new[] { "INF293", "ACC102", "inf293", "INF294" };
        var repeats = StudentCardRules.DuplicateMatricules(yearMatricules);
        Assert.Contains("INF293", repeats);
        Assert.DoesNotContain("ACC102", repeats);
        Assert.Single(repeats);
    }

    [Fact]
    public void A_name_too_long_for_the_card_is_refused_not_truncated()
    {
        Assert.Throws<DomainException>(() => StudentCardRules.EnsureFits(new string('A', 61), "nom"));
        StudentCardRules.EnsureFits(new string('A', 60), "nom");
    }
}

/// <summary>Cartes par l'API : sélection, exclusion des sortis, écartement signalé et pagination.</summary>
public sealed class StudentCardsApiTests : IDisposable
{
    private readonly ScoliaApp app = new();
    public void Dispose() => app.Dispose();

    private static async Task ConfigureSchoolLogoAsync(HttpClient admin)
    {
        // Les tests installent un logo de l'établissement simulé au lieu d'utiliser
        // un sceau intégré automatiquement par le générateur de cartes.
        using var form = new MultipartFormDataContent();
        using var image = new ByteArrayContent(Scolia.Infrastructure.Documents.DocumentService.DefaultLogo());
        image.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        form.Add(image, "fichier", "ecole-test.png");
        using var response = await admin.PutAsync("/api/etablissement/logo", form);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<string> PromotionAsync(HttpClient admin)
    {
        var promotion = await admin.Post("/api/etablissement/promotions", new
        {
            code = "INF1", name = "Première année", level = 1, isActive = true, monthlyFee = 55000m, oneTimeFees = Array.Empty<object>(),
        }).Ok();
        return promotion.GetProperty("id").GetString()!;
    }

    private static async Task<string> StudentAsync(HttpClient admin, string promotionId, string lastName)
    {
        var student = await admin.Post("/api/apprenants", new
        {
            identity = new { lastName, middleName = "Kabeya", firstName = "Grace", birthPlace = "Lubumbashi", birthDate = new DateOnly(2007, 3, 14), gender = "F", guardianPhone = "0812345678", guardianName = "Parent" },
            promotionId, confirmDuplicate = false,
        }).Ok();
        // Une carte n'affiche jamais le matricule technique : elle requiert
        // le code deja attribue dans le registre de deliberation.
        await admin.Post("/api/deliberation/codes/attribution",
            new { promotionId }).Ok();
        return student.GetProperty("enrollments")[0].GetProperty("id").GetString()!;
    }

    private static async Task<string> LeaveAsync(HttpClient admin, string enrollmentId)
    {
        await admin.Post("/api/scolarite/discipline/registre", new
        {
            enrollmentId, measure = "RenvoiDefinitif", reason = "Faute grave", decisionDate = DateOnly.FromDateTime(DateTime.Today), confirmDefinitive = true,
        }).Ok();
        return enrollmentId;
    }

    [Fact]
    public async Task Left_students_are_not_eligible_by_default_and_appear_only_when_requested()
    {
        var admin = await app.InstalledAdmin();
        var promotion = await PromotionAsync(admin);
        var active = await StudentAsync(admin, promotion, "MUKENDI");
        var left = await LeaveAsync(admin, await StudentAsync(admin, promotion, "KABEYA"));

        var defaults = (await admin.GetAsync($"/api/cartes/candidats?promotionId={promotion}").Ok()).EnumerateArray().ToList();
        Assert.True(defaults.Single(c => c.GetProperty("enrollmentId").GetString() == active).GetProperty("eligible").GetBoolean());
        var sortie = defaults.Single(c => c.GetProperty("enrollmentId").GetString() == left);
        Assert.False(sortie.GetProperty("eligible").GetBoolean());
        Assert.Equal("Sorti", sortie.GetProperty("status").GetString());

        var all = (await admin.GetAsync($"/api/cartes/candidats?promotionId={promotion}&sortis=true").Ok()).EnumerateArray().ToList();
        Assert.True(all.Single(c => c.GetProperty("enrollmentId").GetString() == left).GetProperty("eligible").GetBoolean());
    }

    [Fact]
    public async Task Export_sans_logo_de_l_ecole_est_refuse_plutot_que_d_imprimer_un_logo_etranger()
    {
        var admin = await app.InstalledAdmin();
        var promotion = await PromotionAsync(admin);
        var student = await StudentAsync(admin, promotion, "MUKENDI");
        var invalid = await admin.Post("/api/cartes/export",
            new { enrollmentIds = new[] { student }, month = 9, year = 2026, copies = 1, includeLeft = false }).Fail();
        Assert.Equal(HttpStatusCode.BadRequest, invalid.Status);
        Assert.Contains("logo", invalid.Body.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Champs_matricule_et_carte_suivent_le_code_anonyme_actif_sans_alterer_le_dossier()
    {
        var admin = await app.InstalledAdmin();
        await ConfigureSchoolLogoAsync(admin);
        var promotion = await PromotionAsync(admin);
        var student = await admin.Post("/api/apprenants", new
        {
            identity = new
            {
                lastName = "MUKENDI", middleName = "KABEYA",
                firstName = "Grace", gender = "F",
                birthDate = new DateOnly(2007, 3, 14),
                birthPlace = "Lubumbashi", guardianPhone = "0812345678",
            },
            promotionId = promotion, confirmDuplicate = false,
        }).Ok();
        var studentId = student.GetProperty("id").GetString()!;
        var enrollmentId = student.GetProperty("enrollments")[0].GetProperty("id").GetString()!;

        // L'ancien matricule reste interne ; aucun code n'est invente en GET.
        Assert.Equal(string.Empty, student.GetProperty("matricule").GetString());
        var before = (await admin.GetAsync($"/api/cartes/candidats?promotionId={promotion}").Ok())
            .EnumerateArray().Single();
        Assert.False(before.GetProperty("hasAnonymousCode").GetBoolean());
        // Sans code anonyme, la carte reste imprimable : la rubrique MATRICULE est laissée vide.
        Assert.True(before.GetProperty("eligible").GetBoolean());
        Assert.Equal(string.Empty, before.GetProperty("matricule").GetString());
        using (var blank = await admin.Post("/api/cartes/export",
            new { enrollmentIds = new[] { enrollmentId }, month = 9,
                year = 2026, copies = 1, includeLeft = false, format = "docx" }))
        {
            Assert.True(blank.IsSuccessStatusCode, await blank.Content.ReadAsStringAsync());
            using var blankZip = new System.IO.Compression.ZipArchive(
                new MemoryStream(await blank.Content.ReadAsByteArrayAsync()));
            using var blankReader = new StreamReader(blankZip.GetEntry("word/document.xml")!.Open());
            var blankXml = await blankReader.ReadToEndAsync();
            Assert.Contains("MATRICULE :", blankXml, StringComparison.Ordinal);
            Assert.DoesNotContain("INF101", blankXml, StringComparison.Ordinal);
            Assert.Contains("PROMOTION : INF1", blankXml, StringComparison.Ordinal);
            Assert.DoesNotContain("ATTRIBUER", blankXml, StringComparison.Ordinal);
        }

        // Le code officiel est saisi à la première attribution, sans remplacement annuel.
        await admin.Put($"/api/deliberation/codes/{enrollmentId}",
            new { code = "itm-26-ab12", reason = "Code officiel de l'etablissement" }).Ok();

        var codes = (await admin.GetAsync($"/api/deliberation/codes?promotionId={promotion}").Ok())
            .EnumerateArray().Single();
        Assert.Equal("ITM-26-AB12", codes.GetProperty("code").GetString());
        var after = (await admin.GetAsync($"/api/cartes/candidats?promotionId={promotion}").Ok())
            .EnumerateArray().Single();
        Assert.True(after.GetProperty("hasAnonymousCode").GetBoolean());
        Assert.True(after.GetProperty("eligible").GetBoolean());
        Assert.Equal("ITM-26-AB12", after.GetProperty("matricule").GetString());
        var detail = await admin.GetAsync($"/api/apprenants/{studentId}").Ok();
        Assert.Equal("ITM-26-AB12", detail.GetProperty("matricule").GetString());
        var search = await admin.GetAsync("/api/apprenants?q=ITM-26-AB12").Ok();
        Assert.Contains(search.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("matricule").GetString() == "ITM-26-AB12");

        // Le compte financier affiche lui aussi le code anonyme ; la référence technique reste interne.
        var account = await admin.GetAsync($"/api/inscriptions/{enrollmentId}/compte").Ok();
        Assert.Equal("ITM-26-AB12", account.GetProperty("matricule").GetString());

        using var response = await admin.Post("/api/cartes/export",
            new { enrollmentIds = new[] { enrollmentId }, month = 9,
                year = 2026, copies = 1, includeLeft = false, format = "docx" });
        Assert.True(response.IsSuccessStatusCode);
        using var zip = new System.IO.Compression.ZipArchive(
            new MemoryStream(await response.Content.ReadAsByteArrayAsync()));
        var word = zip.GetEntry("word/document.xml")!;
        using var reader = new StreamReader(word.Open());
        var xml = await reader.ReadToEndAsync();
        Assert.Contains("MATRICULE : ITM-26-AB12", xml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Tous_les_ecrans_affichent_le_code_anonyme_et_jamais_la_reference_technique()
    {
        var admin = await app.InstalledAdmin();
        var promotion = await PromotionAsync(admin);
        var student = await admin.Post("/api/apprenants", new
        {
            identity = new { lastName = "KABILA", middleName = "MBUYI", firstName = "Josue", gender = "M",
                birthDate = new DateOnly(2007, 5, 2), birthPlace = "Kinshasa", guardianPhone = "0812345670", guardianName = "Parent" },
            promotionId = promotion, confirmDuplicate = false,
        }).Ok();
        var enrollmentId = student.GetProperty("enrollments")[0].GetProperty("id").GetString()!;
        var today = DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd");

        async Task<string> AttendanceMatricule() =>
            (await admin.GetAsync($"/api/scolarite/presences?promotionId={promotion}&date={today}").Ok())
                .GetProperty("rows").EnumerateArray().Single().GetProperty("matricule").GetString()!;
        async Task<string> BatchMatricule() =>
            (await admin.GetAsync($"/api/paiements/lot/candidats?promotionId={promotion}").Ok())
                .EnumerateArray().Single().GetProperty("matricule").GetString()!;

        // Avant l'attribution : la mention, jamais la référence technique INF101.
        Assert.Equal(string.Empty, await AttendanceMatricule());
        Assert.Equal(string.Empty, await BatchMatricule());

        // Le code officiel est saisi à la première attribution, sans remplacement annuel.
        await admin.Put($"/api/deliberation/codes/{enrollmentId}",
            new { code = "itm-26-zz99", reason = "Code officiel de l'etablissement" }).Ok();

        // Après : le code est repris automatiquement dans chaque écran administratif.
        Assert.Equal("ITM-26-ZZ99", await AttendanceMatricule());
        Assert.Equal("ITM-26-ZZ99", await BatchMatricule());
        var monthly = await admin.GetAsync("/api/rapports/suivi-mensuel").Ok();
        Assert.Contains(monthly.GetProperty("rows").EnumerateArray(),
            r => r.GetProperty("matricule").GetString() == "ITM-26-ZZ99");
        // Code anonyme partout : compte financier et liste des reçus compris.
        var account = await admin.GetAsync($"/api/inscriptions/{enrollmentId}/compte").Ok();
        Assert.Equal("ITM-26-ZZ99", account.GetProperty("matricule").GetString());
    }

    [Fact]
    public async Task Export_returns_a_pdf_and_records_the_batch()
    {
        var admin = await app.InstalledAdmin();
        await ConfigureSchoolLogoAsync(admin);
        var promotion = await PromotionAsync(admin);
        var student = await StudentAsync(admin, promotion, "MUKENDI");

        var response = await admin.Post("/api/cartes/export", new { enrollmentIds = new[] { student }, month = 9, year = 2026, copies = 2, includeLeft = false });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(await response.Content.ReadAsByteArrayAsync())[..4], StringComparison.Ordinal);
        Assert.Equal("0", response.Headers.GetValues("X-Cartes-Ecartees").Single());

        var batch = (await admin.GetAsync("/api/cartes/lots").Ok()).EnumerateArray().Single();
        Assert.Equal("SEPTEMBRE 2026", batch.GetProperty("session").GetString());
        Assert.Equal(2, batch.GetProperty("cardCount").GetInt32());
        Assert.Equal(1, batch.GetProperty("pageCount").GetInt32());
        Assert.Equal("PDF", batch.GetProperty("format").GetString());
    }

    [Fact]
    public async Task Word_export_is_a_well_formed_package_recorded_as_word()
    {
        var admin = await app.InstalledAdmin();
        await ConfigureSchoolLogoAsync(admin);
        var promotion = await PromotionAsync(admin);
        var student = await StudentAsync(admin, promotion, "MUKENDI");

        var response = await admin.Post("/api/cartes/export", new { enrollmentIds = new[] { student }, month = 9, year = 2026, copies = 3, includeLeft = false, format = "docx" });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        Assert.Equal("application/vnd.openxmlformats-officedocument.wordprocessingml.document", response.Content.Headers.ContentType?.MediaType);

        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(await response.Content.ReadAsByteArrayAsync()), System.IO.Compression.ZipArchiveMode.Read);
        var document = zip.GetEntry("word/document.xml") ?? throw new Xunit.Sdk.XunitException("word/document.xml absent");
        using (var stream = document.Open())
        {
            var xml = System.Xml.Linq.XDocument.Load(stream);
            // Trois cartes : logo en haut, QR, second logo et bande de filière par exemplaire ; aucun cachet.
            Assert.Equal(12, xml.Descendants().Count(e => e.Name.LocalName == "drawing"));
            var printed = string.Join(" ", xml.Descendants()
                .Where(e => e.Name.LocalName == "t").Select(e => e.Value));
            Assert.Contains("INSTITUT DE TEST", printed, StringComparison.Ordinal);
            Assert.Contains("MUKENDI KABEYA Grace", printed, StringComparison.Ordinal);
            Assert.Contains("MATRICULE : ", printed, StringComparison.Ordinal);
            Assert.Contains("PROMOTION : ", printed, StringComparison.Ordinal);
            Assert.DoesNotContain("INSTITUT TECHNIQUE MÉDICAL CŒUR DE DIEU", printed, StringComparison.Ordinal);
        }
        Assert.NotNull(zip.GetEntry("word/_rels/document.xml.rels"));
        Assert.Contains(zip.Entries, e => e.FullName.StartsWith("word/media/", StringComparison.Ordinal));

        var batch = (await admin.GetAsync("/api/cartes/lots").Ok()).EnumerateArray().Single();
        Assert.Equal("Word", batch.GetProperty("format").GetString());
        Assert.Equal(3, batch.GetProperty("cardCount").GetInt32());
    }

    [Fact]
    public async Task Cartes_identite_separent_numero_permanent_code_anonyme_et_historique()
    {
        var admin = await app.InstalledAdmin();
        await ConfigureSchoolLogoAsync(admin);
        var promotion = await PromotionAsync(admin);
        var student = await admin.Post("/api/apprenants", new
        {
            identity = new { lastName = "MODELE", middleName = "FICTIF", firstName = "Grace",
                birthDate = new DateOnly(2007, 3, 14), birthPlace = "Lubumbashi", gender = "F", guardianPhone = "0812345678", guardianName = "Parent fictif",
                permanentNumber = "00000000001234" },
            promotionId = promotion, confirmDuplicate = false,
        }).Ok();
        var enrollmentId = student.GetProperty("enrollments")[0].GetProperty("id").GetString()!;
        await admin.Put($"/api/deliberation/codes/{enrollmentId}", new { code = "EXAM-SECRET-26", reason = "Recette fictive" }).Ok();
        var left = await LeaveAsync(admin, await StudentAsync(admin, promotion, "SORTI"));
        var candidates = await admin.GetAsync($"/api/cartes/identite/candidats?promotionId={promotion}").Ok();
        var identity = candidates.EnumerateArray().Single(c => c.GetProperty("enrollmentId").GetString() == enrollmentId);
        Assert.Equal("00000000001234", identity.GetProperty("permanentNumber").GetString());
        Assert.DoesNotContain("EXAM-SECRET-26", candidates.GetRawText());
        Assert.DoesNotContain("hasAnonymousCode", candidates.GetRawText());
        Assert.False(candidates.EnumerateArray().Single(c => c.GetProperty("enrollmentId").GetString() == left).GetProperty("eligible").GetBoolean());
        using var preview = await admin.Post("/api/cartes/identite/export", new { enrollmentIds = new[] { enrollmentId }, copies = 1, preview = true });
        Assert.True(preview.IsSuccessStatusCode, await preview.Content.ReadAsStringAsync());
        Assert.Equal("application/pdf", preview.Content.Headers.ContentType?.MediaType);
        using var export = await admin.Post("/api/cartes/identite/export",
            new { enrollmentIds = new[] { enrollmentId, left, Guid.NewGuid().ToString() }, copies = 1, includePhoto = false });
        Assert.True(export.IsSuccessStatusCode, await export.Content.ReadAsStringAsync());
        Assert.Equal("2", export.Headers.GetValues("X-Cartes-Ecartees").Single());
        Assert.Equal("application/pdf", export.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString((await export.Content.ReadAsByteArrayAsync()).Take(4).ToArray()));
        Assert.Empty((await admin.GetAsync("/api/cartes/lots").Ok()).EnumerateArray());
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
            var audit = await db.AuditEntries.Where(e => e.Action == "cartes.identite.export").ToListAsync();
            Assert.Single(audit); // l'aperçu n'écrit pas de lot, seul l'export est journalisé.
            Assert.DoesNotContain("MODELE", audit[0].Summary + audit[0].Data);
            Assert.DoesNotContain("EXAM-SECRET-26", audit[0].Summary + audit[0].Data);
        }
        var anonymous = app.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/cartes/identite/candidats")).StatusCode);
        await admin.Post("/api/utilisateurs", new { userName = "testcomptablecartes", displayName = "Comptable fictif",
            role = "Comptabilite", password = "Provisoire1" }).Ok();
        var accountant = await app.FirstLogin("testcomptablecartes", "Provisoire1", "Compta2026!");
        Assert.Equal(HttpStatusCode.Forbidden, (await accountant.GetAsync("/api/cartes/identite/candidats")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await accountant.Post("/api/cartes/identite/export",
            new { enrollmentIds = new[] { enrollmentId }, copies = 1 })).StatusCode);
        // Le document d'examen reste inchangé et affiche son propre code.
        var examCandidates = await admin.GetAsync("/api/cartes/candidats").Ok();
        Assert.Equal("EXAM-SECRET-26", examCandidates.EnumerateArray().Single(c => c.GetProperty("enrollmentId").GetString() == enrollmentId)
            .GetProperty("matricule").GetString());
    }

    [Fact]
    public async Task Left_students_are_counted_as_skipped_and_ten_cards_make_two_pages()
    {
        var admin = await app.InstalledAdmin();
        await ConfigureSchoolLogoAsync(admin);
        var promotion = await PromotionAsync(admin);
        var first = await StudentAsync(admin, promotion, "MUKENDI");
        var second = await StudentAsync(admin, promotion, "NGANDU");
        var left = await LeaveAsync(admin, await StudentAsync(admin, promotion, "KABEYA"));

        var mixed = await admin.Post("/api/cartes/export", new { enrollmentIds = new[] { first, left }, month = 9, year = 2026, copies = 1, includeLeft = false });
        Assert.True(mixed.IsSuccessStatusCode);
        Assert.Equal("1", mixed.Headers.GetValues("X-Cartes-Ecartees").Single());

        var onlyLeft = await admin.Post("/api/cartes/export", new { enrollmentIds = new[] { left }, month = 9, year = 2026, copies = 1, includeLeft = false }).Fail();
        Assert.Equal(HttpStatusCode.BadRequest, onlyLeft.Status);

        var ten = await admin.Post("/api/cartes/export", new { enrollmentIds = new[] { first, second }, month = 9, year = 2026, copies = 5, includeLeft = false });
        Assert.True(ten.IsSuccessStatusCode);
        var batch = (await admin.GetAsync("/api/cartes/lots").Ok()).EnumerateArray().First();
        Assert.Equal(10, batch.GetProperty("cardCount").GetInt32());
        Assert.Equal(2, batch.GetProperty("pageCount").GetInt32());
    }
}
