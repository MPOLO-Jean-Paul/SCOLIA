using System.IO.Compression;
using System.Text;
using Scolia.Application.Abstractions;
using Scolia.Infrastructure.Documents;
using Xunit;

namespace Scolia.Tests;

/// <summary>Cartes d'accès : format ID-1, en-tête personnalisé, session soulignée, identité et QR en Word et PDF.</summary>
public class CardDesignTests
{
    private static CardDocument Sample() => new(
        new SchoolCardHeader("République démocratique du Congo", null, null, null, null, "École de démonstration", null, DocumentService.DefaultLogo()),
        "NOVEMBRE 2026", "2026-2027",
        [new CardItem("MUKENDI", "KABEYA", "Grâce", "INF1", "#F5C518", "qr", "INF101"), new CardItem("NGOY", "KAZADI", "Paul", "TLM1", "#1D4ED8", "qr2", "TLM104")]);

    private static string WordXml(CardDocument document)
    {
        using var zip = new ZipArchive(new MemoryStream(CardWordWriter.Write(document)));
        using var reader = new StreamReader(zip.GetEntry("word/document.xml")!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static string Esc(string text) => System.Security.SecurityElement.Escape(text);

    [Fact]
    public void La_carte_Word_reprend_le_modele_Session_et_les_trois_champs_d_identite()
    {
        var xml = WordXml(Sample());
        foreach (var label in new[] { "Session 2026", "MATRICULE : INF101", "NOMS : MUKENDI KABEYA Grâce", "PROMOTION : INF1", "ÉCOLE DE DÉMONSTRATION" })
            Assert.Contains(Esc(label), xml, StringComparison.Ordinal);
        // Session soulignée ; par carte : logo en haut, QR, second logo et bande de filière. Aucun cachet imprimé.
        Assert.Contains("<w:u w:val=\"single\"", xml, StringComparison.Ordinal);
        Assert.Equal(4 * Sample().Cards.Count, System.Text.RegularExpressions.Regex.Count(xml, "<w:drawing>"));
        Assert.DoesNotContain("INSTITUT TECHNIQUE MÉDICAL CŒUR DE DIEU", xml, StringComparison.Ordinal);
    }

    [Fact]
    public void L_en_tete_place_le_pays_sous_le_nom_avant_les_autres_mentions()
    {
        var configured = Sample() with
        {
            Header = new SchoolCardHeader(
                "République démocratique du Congo", "Ministère de l'Enseignement", "Direction des études", "Division du budget",
                "Lubumbashi", "Université de démonstration", "Avenue de l'Exemple 12", DocumentService.DefaultLogo(),
                "+243 812 345 678", "secretariat@ecole.example", "www.ecole.example", "Servir et soigner")
        };
        var xml = WordXml(configured);
        var texts = System.Xml.Linq.XDocument.Parse(xml)
            .Descendants(System.Xml.Linq.XName.Get("t", "http://schemas.openxmlformats.org/wordprocessingml/2006/main"))
            .Select(element => element.Value).ToArray();
        Assert.Equal(
            ["UNIVERSITÉ DE DÉMONSTRATION", "République démocratique du Congo", "Ministère de l'Enseignement",
                "Direction des études", "Division du budget", "Tél. +243 812 345 678  ·  secretariat@ecole.example  ·  www.ecole.example",
                "Avenue de l'Exemple 12, Lubumbashi", "Session 2026"],
            texts.Take(8));
        Assert.Equal(["République démocratique du Congo", "Division du budget"],
            CardDesign.AdministrativeLines(configured.Header with { Ministry = " ", Direction = null }));

        var pdf = new DocumentService().StudentCards(configured);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdf, 0, 4));
    }

    [Fact]
    public void Les_noms_suivent_la_carte_modele_et_restent_dans_la_carte()
    {
        var card = new CardItem("MUKENDI", "TSHIDIBI", "DANNY", "L3 MSI", "#000000", "qr", "23MT355SI");
        Assert.Equal("MUKENDI TSHIDIBI Danny", CardDesign.DisplayName(card));
        Assert.Equal(CardDesign.IdentityMaxPt, CardDesign.IdentityPt(card));
        var longName = card with { LastName = "KALOMBO WA NKONGOLO", MiddleName = "MUTOMBO KABEYA", FirstName = "Jean-Pierre Emmanuel" };
        Assert.True(CardDesign.IdentityPt(longName) < CardDesign.IdentityMaxPt);
        Assert.True(CardDesign.IdentityPt(longName) >= CardDesign.IdentityMinPt);
    }

    [Fact]
    public void Grille_A4_et_taille_physique_des_inserts_sont_exacts()
    {
        Assert.Equal(85.6f, Scolia.Domain.Students.StudentCardRules.CardWidthMm);
        Assert.Equal(53.98f, Scolia.Domain.Students.StudentCardRules.CardHeightMm);
        Assert.True(Scolia.Domain.Students.StudentCardRules.FitsOnPage());
        Assert.True(CardDesign.HeaderTextLeftMm + CardDesign.HeaderTextMm <= CardDesign.QrLeftMm - CardDesign.HeaderQrGapMm + 0.001f);
        Assert.True(CardDesign.HeaderTopMm + CardDesign.HeaderHeightMm < CardDesign.SessionTopMm);
        Assert.True(CardDesign.IdentityLeftMm + CardDesign.IdentityWidthMm <= CardDesign.BottomLogoLeftMm - 2f + 0.001f);
        Assert.True(CardDesign.BottomLogoTopMm + CardDesign.BottomLogoMm < CardDesign.BandTopMm);
        Assert.True(CardDesign.BottomLogoLeftMm + CardDesign.BottomLogoMm <= Scolia.Domain.Students.StudentCardRules.CardWidthMm);
        Assert.Equal("2026", Scolia.Domain.Students.StudentCardRules.SessionYear("NOVEMBRE 2026"));
        Assert.Equal("MUKENDI KABEYA GRÂCE",
            Scolia.Domain.Students.StudentCardRules.FullName("Mukendi", "Kabeya", "Grâce"));

        using var zip = new ZipArchive(new MemoryStream(CardWordWriter.Write(Sample())));
        using var reader = new StreamReader(zip.GetEntry("word/document.xml")!.Open(), Encoding.UTF8);
        var xml = reader.ReadToEnd();
        Assert.Contains("w:gridCol w:w=\"4853\"", xml, StringComparison.Ordinal);
        Assert.Contains("w:trHeight w:val=\"3060\"", xml, StringComparison.Ordinal);
        Assert.Contains("w:top=\"907\"", xml, StringComparison.Ordinal);
    }

    [Fact]
    public void Un_entete_long_est_reduit_dans_Word_pour_tenir_dans_la_hauteur_exacte()
    {
        var w = System.Xml.Linq.XNamespace.Get("http://schemas.openxmlformats.org/wordprocessingml/2006/main");
        var doc = Sample() with
        {
            Header = new SchoolCardHeader(
                "République démocratique du Congo",
                "Ministère de l'Enseignement public, Hygiène et Prévoyance sociale",
                "Direction de l'Enseignement des Sciences de santé",
                "Division provinciale du Haut-Katanga",
                "Ville de Lubumbashi / Zone de santé de Lubumbashi",
                "Institut supérieur de démonstration des métiers de la santé et du développement communautaire",
                "Avenue des Écoles 123, bâtiment administratif C, deuxième entrée du campus, quartier de démonstration",
                DocumentService.DefaultLogo(),
                "+243 810 000 000",
                "secretariat.administratif-et-academique@etablissement-de-demonstration.example",
                "www.etablissement-de-demonstration.example")
        };

        var xdoc = System.Xml.Linq.XDocument.Parse(WordXml(doc));
        var headerRow = xdoc.Descendants(w + "tr")
            .First(tr => tr.Element(w + "trPr")?.Element(w + "trHeight")?.Attribute(w + "val")?.Value == "879");
        var textCell = headerRow.Elements(w + "tc").ElementAt(1);
        var paragraphs = textCell.Elements(w + "p").ToList();
        Assert.Equal(7, paragraphs.Count);

        var maxHeightTwip = (int)Math.Round(CardDesign.HeaderHeightMm * 1440 / 25.4f);
        var estimatedHeight = 0;
        var sizes = new List<int>();
        foreach (var p in paragraphs)
        {
            var spacing = p.Element(w + "pPr")!.Element(w + "spacing")!;
            var before = int.Parse(spacing.Attribute(w + "before")?.Value ?? "0");
            var after = int.Parse(spacing.Attribute(w + "after")?.Value ?? "0");
            var lineTwip = int.Parse(spacing.Attribute(w + "line")!.Value);
            var hp = int.Parse(p.Element(w + "r")!.Element(w + "rPr")!.Element(w + "sz")!.Attribute(w + "val")!.Value);
            sizes.Add(hp);
            var text = p.Element(w + "r")!.Element(w + "t")!.Value;
            var lines = EstimateWordLines(text, hp / 2f, CardDesign.HeaderTextMm);
            estimatedHeight += before + after + lines * lineTwip;
            if (p.Element(w + "pPr")?.Element(w + "pBdr") is not null) estimatedHeight += 15;
        }

        Assert.True(estimatedHeight <= maxHeightTwip, $"Hauteur Word estimée {estimatedHeight} twip > {maxHeightTwip} twip.");
        // Vérifie que la mise à l'échelle s'est déclenchée (au lieu de rester à 8/7 demi-points).
        Assert.True(sizes[1] < 8 && sizes[5] < 7, $"Tailles attendues réduites, obtenu : {string.Join(", ", sizes)}");
    }

    [Fact]
    public void CardWordWriter_normalise_les_retours_ligne_et_caracteres_de_controle()
    {
        var w = System.Xml.Linq.XNamespace.Get("http://schemas.openxmlformats.org/wordprocessingml/2006/main");
        var doc = Sample() with
        {
            Header = Sample().Header with
            {
                Institute = "École A & B\r\nSection <Santé>\t\"Nord\"\u0000\u000B",
                Address = "Av. 1\nQ. 2\u000C",
            }
        };
        var xdoc = System.Xml.Linq.XDocument.Parse(WordXml(doc));
        var texts = xdoc.Descendants(w + "t").Select(e => e.Value).ToList();
        Assert.Contains("ÉCOLE A & B SECTION <SANTÉ> \"NORD\"", texts);
        Assert.Contains("Av. 1 Q. 2", texts);
    }

    [Fact]
    public void CardDesign_Ems_traite_une_paire_de_substitution_Unicode_comme_un_seul_caractere()
    {
        var single = CardDesign.Ems("🎓", tracking: 0.06f);
        Assert.Equal(0.70f, single, 3);
        Assert.True(CardDesign.Ems("A🎓B", tracking: 0.06f) < CardDesign.Ems("AABB", tracking: 0.06f));
    }

    private static int EstimateWordLines(string text, float fontPt, float maxWidthMm)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return 0;
        var lines = 1;
        var current = 0f;
        var space = CardDesign.Ems(" ") * 1.05f * fontPt * CardDesign.PtToMm;
        foreach (var word in words)
        {
            var wordWidth = CardDesign.Ems(word) * 1.05f * fontPt * CardDesign.PtToMm;
            if (current == 0f || current + space + wordWidth > maxWidthMm)
            {
                if (current > 0f) lines++;
                var wrapped = wordWidth > maxWidthMm ? (int)Math.Ceiling(wordWidth / maxWidthMm) : 1;
                lines += wrapped - 1;
                current = wordWidth - (wrapped - 1) * maxWidthMm;
            }
            else current += space + wordWidth;
        }
        return lines;
    }

    [Fact]
    public void La_carte_PDF_est_produite_avec_le_nouveau_dessin()
    {
        var pdf = new DocumentService().StudentCards(Sample());
        Assert.True(pdf.Length > 1000);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdf, 0, 4));
    }

    [Fact]
    public void Les_cartes_ne_substituent_jamais_un_logo_generique_a_celui_de_l_ecole()
    {
        var doc = Sample() with { Header = Sample().Header with { Logo = null } };
        Assert.Throws<InvalidOperationException>(() => new DocumentService().StudentCards(doc));
        Assert.Throws<InvalidOperationException>(() => CardWordWriter.Write(doc));
    }

    [Fact]
    public void Le_logo_configure_et_la_bande_de_filiere_sont_dans_les_cartes_word()
    {
        var logo = DocumentService.DefaultLogo(); // Uniquement une image de test, pas un fallback de production.
        using var zip = new ZipArchive(new MemoryStream(CardWordWriter.Write(Sample())));
        using (var image = zip.GetEntry("word/media/rImg1.png")!.Open())
        {
            using var memory = new MemoryStream();
            image.CopyTo(memory);
            Assert.Equal(logo, memory.ToArray());
        }
        // Une bande par couleur de filière : deux cartes de filières différentes, deux bandes.
        Assert.Equal(CardWordWriter.SolidPng("F5C518"), Read(zip, "word/media/rImg3.png"));
        Assert.Equal(CardWordWriter.SolidPng("1D4ED8"), Read(zip, "word/media/rImg5.png"));
    }

    private static byte[] Read(ZipArchive zip, string name)
    {
        using var stream = zip.GetEntry(name)!.Open();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    [Fact]
    public void Les_documents_generaux_gardent_leur_mise_en_page()
    {
        var logo = DocumentService.DefaultLogo();
        Assert.Equal(0x89, logo[0]); // PNG
        var table = new TableDocument(new SchoolHeader("Institut", null, null, null, null, null, "FC", null), "Liste", null, ["A"], [["1"]]);
        Assert.True(new DocumentService().Table(table).Length > 1000);
        Assert.True(new SpreadsheetService().Export(table).Length > 1000);
    }
}
