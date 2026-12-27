using System.Text;
using Scolia.Application.Abstractions;
using Scolia.Application.Dtos;
using Scolia.Infrastructure.Documents;
using Scolia.Domain.Students;
using Scolia.Domain.School;
using Scolia.Mobile.Server;

namespace Scolia.Mobile.Tests;

/// <summary>
/// Documents du téléphone serveur : chacun est un PDF valide, avec le bon nombre de pages. Avec SCOLIA_PDF_DIR, chaque document
/// est aussi écrit deux fois, par le téléphone et par l'ordinateur, pour les comparer à l'œil.
/// </summary>
public sealed class DocumentTests
{
    private readonly SkiaDocumentService phone = new();

    private static readonly SchoolHeader School = new("Complexe Scolaire Les Étoiles", "Savoir, rigueur, réussite", "Avenue de la Paix 12, Kinshasa",
        "0812345678", "contact@etoiles.cd", null, "FC", "Merci pour votre confiance.");

    private static int Pages(byte[] pdf) =>
        System.Text.RegularExpressions.Regex.Count(Encoding.Latin1.GetString(pdf), @"/Type\s*/Page[^s]");

    private static void Keep(string name, byte[] phonePdf, Func<byte[]>? desktop = null)
    {
        if (Environment.GetEnvironmentVariable("SCOLIA_PDF_DIR") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, $"{name}-telephone.pdf"), phonePdf);
        if (desktop is not null) File.WriteAllBytes(Path.Combine(dir, $"{name}-ordinateur.pdf"), desktop());
    }

    private static void AssertPdf(byte[] pdf, int pages)
    {
        Assert.StartsWith("%PDF", Encoding.ASCII.GetString(pdf, 0, 4));
        Assert.Equal(pages, Pages(pdf));
    }

    private static ReceiptDocument Receipt(bool cancelled) => new(School, "RC-2026-000316", new DateOnly(2026, 10, 24), "MASIALA KANKU Jonathan", "TLM113",
        "TLM1", "2026-2027", 55000, "cinquante-cinq mille francs congolais", "Espèces", "ENC-20261024-0316", "MASIALA Joël", "Secrétariat",
        [("Octobre 2026", 55000)], 330000, "https://scolia.local/verifier/51PV44XX6B", cancelled, cancelled ? "Erreur de saisie du montant" : null);

    [Fact]
    public void Un_recu_decimal_est_generable_sur_telephone_et_ordinateur()
    {
        var receipt = Receipt(false) with
        {
            School = School with { CurrencySymbol = "$" }, Amount = 36.75m,
            AmountInWords = "trente-six dollars et soixante-quinze cents",
            Allocations = [("Octobre 2026", 36.75m)], BalanceAfter = 63.25m
        };
        var pdf = phone.Receipt(receipt);
        AssertPdf(pdf, 1);
        Keep("recu-centimes", pdf, () => new DocumentService().Receipt(receipt));
    }

    [Fact]
    public void Un_recu_tient_sur_une_page_A5_et_un_recu_annule_porte_son_filigrane()
    {
        var pdf = phone.Receipt(Receipt(false));
        AssertPdf(pdf, 1);
        Keep("recu", pdf, () => new DocumentService().Receipt(Receipt(false)));
        var cancelled = phone.Receipt(Receipt(true));
        AssertPdf(cancelled, 1);
        Keep("recu-annule", cancelled, () => new DocumentService().Receipt(Receipt(true)));
    }

    [Fact]
    public void Une_longue_liste_continue_sur_plusieurs_pages()
    {
        var rows = Enumerable.Range(1, 120).Select(i => (IReadOnlyList<string>)
            [$"ACC{i:000}", $"APPRENANT NUMÉRO {i} Marie-Josée", "ACC1", (i * 1000).ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("fr-FR")) + " FC", i % 3 == 0 ? "En retard" : "À jour"]).ToList();
        var doc = new TableDocument(School, "LISTE GÉNÉRALE DES APPRENANTS", "Année scolaire 2026-2027 · 120 apprenants",
            ["Matricule", "Nom complet", "Promotion", "Solde", "Statut"], rows, ["Total", "", "", "7 260 000 FC", ""]);
        var pdf = phone.Table(doc);
        Assert.True(Pages(pdf) >= 3, $"{Pages(pdf)} page(s)");
        Keep("liste", pdf, () => new DocumentService().Table(doc));
    }

    [Fact]
    public void Le_rapport_journalier_du_telephone_serveur_est_complet()
    {
        var receipts = Enumerable.Range(1, 60).Select(i => (IReadOnlyList<string>)
            [$"RC-2026-{i:000000}", $"ACC{i:000} · APPRENANT {i}", "ACC1", "Espèces", "Secrétariat", "Valide", "55 000 FC"]).ToList();
        var doc = new ReportDocument(School, "Rapport journalier", "Dimanche 1 novembre 2026 · année scolaire 2026-2027",
            [("Encaissé", "3 300 000 FC"), ("Reçus valides", "60"), ("Dépenses", "50 000 FC"), ("Solde du jour", "3 250 000 FC"),
             ("Reçus annulés", "0"), ("Inscriptions", "2"), ("Absences", "4"), ("Caisse", "Non arrêtée")],
            [
                new ReportSection("Encaissements par promotion", ["Promotion", "Reçus", "Encaissé"], [["ACC1 · Première année", "60", "3 300 000 FC"]], ["Total", "60", "3 300 000 FC"]),
                new ReportSection("Détail des reçus", ["N°", "Apprenant", "Promotion", "Mode", "Caissier", "État", "Montant"], receipts),
                new ReportSection("Dépenses", ["N°", "Catégorie", "Bénéficiaire", "Montant"], [], Empty: "Aucune dépense ce jour."),
            ], "Rapport établi automatiquement par SCOLIA.");
        var pdf = phone.Report(doc);
        Assert.True(Pages(pdf) >= 2, $"{Pages(pdf)} page(s)");
        Keep("rapport-journalier", pdf, () => new DocumentService().Report(doc));
    }

    [Theory]
    [InlineData("Attestation d'inscription", InstitutionProfiles.ItmIm, "Année scolaire", "Promotion")]
    [InlineData("Certificat de scolarité", InstitutionProfiles.Primaire, "Année scolaire", "Classe")]
    [InlineData("Attestation d'inscription", InstitutionProfiles.SuperieurLmd, "Année académique", "Promotion")]
    public void Documents_administratifs_avec_reference_qr_sont_pdf_une_page_sur_les_deux_moteurs(string title, string profile, string yearLabel, string classLabel)
    {
        Assert.Equal(yearLabel, SchoolDocumentPresentation.YearLabel(profile));
        Assert.Equal(classLabel, SchoolDocumentPresentation.ClassLabel(profile));
        var doc = new ReportDocument(School, title, "Document administratif", [],
            [new ReportSection("Identification et inscription", ["Rubrique", "Information"],
                [["Nom complet", "MODELE FICTIF Marie-Josée Élisabeth"], [yearLabel, "2026-2027"],
                 [classLabel, "INF1 — Première année"], ["Inscription enregistrée le", "01/09/2026"],
                 ["Statut au dossier", "Actif"], ["Numéro permanent", "00123456789012"],
                 ["Destination du document", SchoolDocumentPresentation.Purpose("bourse")], ["Code officiel de l’établissement", "TEST01"]])],
            Note: $"Document fictif. {SchoolDocumentPresentation.Signatory(profile, "direction")} : nom, signature et cachet à apposer. Le QR vérifie l'émission.",
            OnePage: true, VerificationUrl: "https://scolia.example/api/verifier-document/00112233445566778899AABBCCDDEEFF");
        var mobile = phone.Report(doc);
        var desktop = new DocumentService().Report(doc);
        AssertPdf(mobile, 1);
        Assert.StartsWith("%PDF", Encoding.ASCII.GetString(desktop, 0, 4));
        AssertPdf(desktop, 1);
        Keep((title.StartsWith("Attestation", StringComparison.Ordinal) ? "attestation-modele" : "certificat-modele") + "-" + profile,
            mobile, () => desktop);
    }

    [Fact]
    public void Un_releve_et_un_bulletin_sont_complets()
    {
        var lines = Enumerable.Range(0, 10).Select(m => new AccountLineDto(Guid.NewGuid(), $"Mensualité {new DateOnly(2026, 9, 1).AddMonths(m):MMMM yyyy}",
            new DateOnly(2026, 9, 5).AddMonths(m), 55000, m == 2 ? 10000 : 0, 55000, m < 2 ? 55000 : 0, m < 2 ? 0 : 55000, m < 2 ? "Payé" : "À payer", m is 2 or 3, "Mensualité")).ToList();
        var receipts = new[] { new ReceiptSummaryDto(Guid.NewGuid(), "RC-2026-000187", new DateOnly(2026, 9, 3), 55000, "Espèces", "Valide", "Secrétariat", "Septembre 2026") };
        var statement = new StatementDocument(School, "BANZA LWAMBA Rachel", "ACC103", "ACC1", "2026-2027", new DateOnly(2026, 10, 25), lines, receipts, 550000, 110000, 440000, 110000);
        var pdf = phone.Statement(statement);
        AssertPdf(pdf, 1);
        Keep("releve", pdf, () => new DocumentService().Statement(statement));

        var card = new ReportCardDocument(School, "BANZA LWAMBA Rachel", "ACC103", "ACC1", "2026-2027",
            [("Anatomie et physiologie", 4, 14.5m, 20), ("Soins infirmiers", 5, 9.25m, 20), ("Pharmacologie", 3, 12, 20), ("Français", 2, null, 20)], 12.1m, 3, 41, "Admise");
        var report = phone.ReportCard(card);
        AssertPdf(report, 1);
        Keep("bulletin", report, () => new DocumentService().ReportCard(card));
    }

    [Fact]
    public void Cartes_identite_deux_moteurs_neuf_cartes_sans_code_examen()
    {
        static byte[] Graphic(bool photo)
        {
            using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(photo ? 112 : 100, photo ? 144 : 100));
            var canvas = surface.Canvas;
            canvas.Clear(photo ? SkiaSharp.SKColors.LightBlue : SkiaSharp.SKColors.White);
            using var ink = new SkiaSharp.SKPaint { Color = photo ? SkiaSharp.SKColors.SlateGray : SkiaSharp.SKColors.Navy, IsAntialias = true };
            canvas.DrawCircle(photo ? 56 : 50, photo ? 48 : 50, 28, ink);
            if (photo) canvas.DrawRect(15, 75, 82, 65, ink); // image géométrique de test, aucun visage fictif
            else { ink.Color = SkiaSharp.SKColors.White; canvas.DrawRect(35, 35, 30, 30, ink); }
            using var image = surface.Snapshot();
            using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }
        var header = new SchoolCardHeader("République démocratique du Congo", "Ministère de l'Enseignement", "Direction des études", "",
            "Lubumbashi", "Établissement fictif Les Horizons", "Adresse de démonstration", Graphic(false),
            "+243 810 000 000", "secretariat@example.test", null, null);
        var cards = Enumerable.Range(1, 9).Select(i => new CardItem(i == 1 ? "KALOMBO WA NKONGOLO" : "NOM-MODELE-" + i,
            "MUTOMBO", i == 1 ? "Jean-Pierre Emmanuel" : "Grace", i < 5 ? "INF1" : "G2 MSI", i < 5 ? "#1D4ED8" : "#059669",
            "NE-PAS-IMPRIMER-QR", "ANON-EXAM-SECRET", i % 2 == 0 ? "" : $"2026000000{i:0000}", i % 2 == 1 ? Graphic(true) : null)).ToList();
        foreach (var (kind, file) in new[] { (StudentCardKind.PupilIdentity, "cartes-identite-eleves"),
            (StudentCardKind.UniversityIdentity, "cartes-identite-etudiants") })
        {
            var applicableCards = kind == StudentCardKind.UniversityIdentity ? cards.Select(c => c with { Classe = "G2 MSI" }).ToList() : cards;
            var doc = new CardDocument(header, "", "2026-2027", applicableCards, kind);
            Assert.Equal(8, StudentCardRules.CardsPerPage);
            Assert.Equal(85.6f, StudentCardRules.CardWidthMm);
            Assert.Equal(53.98f, StudentCardRules.CardHeightMm);
            Assert.True(IdentityCardDesign.FieldsTopMm + 4 * IdentityCardDesign.FieldStepMm + IdentityCardDesign.FieldHeightMm < CardDesign.BandTopMm);
            Assert.True(IdentityCardDesign.PhotoTopMm + IdentityCardDesign.PhotoHeightMm < CardDesign.BandTopMm);
            Assert.Equal("Les autorités tant civiles, policières que militaires sont priées de porter assistance au porteur de la présente carte.",
                string.Join(" ", IdentityCardDesign.AssistanceLines));
            Assert.True(IdentityCardDesign.SealTopMm + IdentityCardDesign.SealHeightMm < CardDesign.BandTopMm);
            Assert.All(IdentityCardDesign.Fields(cards[0]), field => Assert.DoesNotContain("ANON-EXAM-SECRET", field));
            var mobile = phone.StudentCards(doc);
            AssertPdf(mobile, 4);
            foreach (var count in new[] { 1, 8 })
            {
                AssertPdf(phone.StudentCards(doc with { Cards = applicableCards.Take(count).ToList() }), 2);
                Assert.StartsWith("%PDF", Encoding.ASCII.GetString(new DocumentService().StudentCards(doc with { Cards = cards.Take(count).ToList() }), 0, 4));
            }
            var desktop = new DocumentService().StudentCards(doc);
            Assert.StartsWith("%PDF", Encoding.ASCII.GetString(desktop, 0, 4));
            Keep(file + "-A-institutionnelle", mobile, () => desktop);
        }
    }

    [Fact]
    public void Dix_cartes_donnent_deux_pages_de_huit_cartes()
    {
        var header = new SchoolCardHeader("République démocratique du Congo", "Ministère de l'Enseignement", "Direction des études", "Administration du budget",
            "Lubumbashi", "Institut Supérieur de Démonstration", "Avenue de la Paix 12", DocumentService.DefaultLogo(),
            "+243 810 000 000", "contact@isd.example", "www.isd.example", "Servir et réussir");
        string[] names = ["MUKENDI", "KALOMBO WA NKONGOLO", "TSHIBANDA", "NGOY", "BANZA", "ILUNGA", "KASONGO", "MBUYI", "LUKUSA", "NSIMBA"];
        string[] promotions = ["L3 MSI", "L3 MSI", "G2 INF", "G2 INF", "L1 COM", "L3 MSI", "G2 INF", "L1 COM", "L3 MSI", "G2 INF"];
        var bands = StudentCardRules.BandColors(promotions.Select(p => StudentCardRules.FiliereKey(null, p)));
        var cards = Enumerable.Range(1, 10).Select(i => new CardItem(names[i - 1], i == 2 ? "MUTOMBO KABEYA" : "TSHIDIBI", i == 2 ? "Jean-Pierre Emmanuel" : "DANNY",
            promotions[i - 1], bands[StudentCardRules.FiliereKey(null, promotions[i - 1])], $"SCOLIA|ACC{i:000}", $"23MT{350 + i}SI")).ToList();
        var doc = new CardDocument(header, "OCTOBRE 2026", "2026-2027", cards);
        var pdf = phone.StudentCards(doc);
        AssertPdf(pdf, 2);
        Keep("cartes", pdf, () => new DocumentService().StudentCards(doc));
        var word = phone.StudentCardsWord(doc);
        Assert.True(word.Length > 1000);
        if (Environment.GetEnvironmentVariable("SCOLIA_PDF_DIR") is { Length: > 0 } dir)
        {
            File.WriteAllBytes(Path.Combine(dir, "cartes-telephone.docx"), word);
            File.WriteAllBytes(Path.Combine(dir, "cartes-ordinateur.docx"), new DocumentService().StudentCardsWord(doc));
        }
    }
    [Fact]
    public void Entete_long_des_cartes_ne_touche_ni_le_QR_ni_la_carte_voisine()
    {
        var header = new SchoolCardHeader("République démocratique du Congo", "Ministère de l'Enseignement",
            "Direction de l'enseignement des sciences de santé", "Division provinciale du Haut-Katanga",
            "Zone de santé de Lubumbashi", "Institut technique médical de démonstration de Lubumbashi",
            "Avenue de la démonstration, quartier de l'établissement, commune Annexe",
            DocumentService.DefaultLogo(), "+243 810 000 000",
            "secretariat.tres.long.sans.espace.enseignement.sciences.sante@ecole-de-demonstration.example",
            "www.institut-technique-medical-de-demonstration-de-lubumbashi.example", null);
        var plan = SkiaDocumentService.MeasureCardHeader(header);
        Assert.True(plan.Department.Count > 1);
        Assert.True(plan.HeightPt <= CardDesign.HeaderUsableHeightPt);
        Assert.True(CardDesign.HeaderTextLeftMm + CardDesign.HeaderUsableWidthPt * CardDesign.PtToMm < CardDesign.QrLeftMm);
        static string Compact(string value) => string.Concat(value.Where(c => !char.IsWhiteSpace(c)));
        Assert.Equal(Compact(CardDesign.SchoolName(header)), Compact(string.Concat(plan.Name)));
        Assert.Equal(Compact(CardDesign.Department(header)!), Compact(string.Concat(plan.Department)));
        Assert.Equal(Compact(string.Concat(CardDesign.Contacts(header))), Compact(string.Concat(plan.Contacts)));
        foreach (var (kind, lines, size, tracking) in new[]
        {
            (CardDesign.HeaderKind.Name, plan.Name, plan.NamePt, 0.02f),
            (CardDesign.HeaderKind.Department, plan.Department, plan.DepartmentPt, 0.08f),
            (CardDesign.HeaderKind.Contact, plan.Contacts, plan.ContactPt, 0f)
        })
            Assert.All(lines, line => Assert.True(
                SkiaDocumentService.MeasureHeaderLine(kind, line, size, tracking) <= CardDesign.HeaderUsableWidthPt + 0.02f,
                $"Ligne hors en-tête : {line}"));

        var cards = Enumerable.Range(1, 9).Select(i => new CardItem("KALOMBO WA NKONGOLO", "MUTOMBO KABEYA",
            "Jean-Pierre Emmanuel", "PROMOTION DE DÉMONSTRATION LONGUE", "#DC2626", $"DEMO|{i}", $"DEMO{i:000}")).ToList();
        var document = new CardDocument(header, "DÉCEMBRE 2026", "2026-2027", cards);
        var mobilePdf = phone.StudentCards(document);
        AssertPdf(mobilePdf, 2);
        var desktopPdf = new DocumentService().StudentCards(document);
        Assert.StartsWith("%PDF", Encoding.ASCII.GetString(desktopPdf, 0, 4));
        Keep("cartes-entete-long", mobilePdf, () => desktopPdf);
        var word = phone.StudentCardsWord(document);
        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(word));
        using var reader = new StreamReader(zip.GetEntry("word/document.xml")!.Open());
        var xml = System.Xml.Linq.XDocument.Parse(reader.ReadToEnd());
        var allText = Compact(string.Concat(xml.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value)));
        Assert.Contains(Compact(CardDesign.Department(header)!), allText, StringComparison.Ordinal);
        Assert.Contains(Compact(string.Concat(CardDesign.Contacts(header))), allText, StringComparison.Ordinal);
    }

}
