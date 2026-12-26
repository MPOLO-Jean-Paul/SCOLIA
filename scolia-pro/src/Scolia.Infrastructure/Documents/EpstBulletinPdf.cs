using System.Globalization;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Scolia.Application.Dtos;

namespace Scolia.Infrastructure.Documents;

/// <summary>Formulaire RDC imprimable, A4 portrait, structure commune au serveur téléphone.
/// Le document reprend les données validées, jamais une note ou un numéro officiel inventés.</summary>
public static class EpstBulletinPdf
{
    private const string Ink = "#000000";
    private const string Rule = "#111111";
    private const string Shade = "#D9D9D9";
    private const float BodyHeight = 11.5f;

    public static byte[] Build(EpstBulletinPrintDto document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return BuildLayouts(document.Pupils.Select(pupil => EpstBulletinLayout.For(document, pupil)));
    }

    public static byte[] BuildLayouts(IEnumerable<EpstBulletinLayout> layouts)
    {
        DocumentService.Initialize();
        return Document.Create(doc =>
        {
            foreach (var layout in layouts)
            {
                var sheets = layout.PageRows();
                for (var i = 0; i < sheets.Count; i++)
                {
                    var rows = sheets[i];
                    var last = i == sheets.Count - 1;
                    var number = i + 1;
                    doc.Page(page => Page(page, layout, rows, last, number, sheets.Count));
                }
            }
        }).GeneratePdf();
    }

    private static void BoxRow(RowDescriptor row, string value, int minimum)
    {
        foreach (var ch in EpstBulletinLayout.Boxes(value, minimum))
            row.RelativeItem().Height(12).Border(0.55f).BorderColor(Rule).AlignCenter().AlignMiddle()
                .ScaleToFit().Text(ch).FontSize(7.5f).Bold();
    }

    private static void Fields(ColumnDescriptor column, IReadOnlyList<(string Label, string Value)> fields)
    {
        foreach (var (label, value) in fields)
        {
            if (label == "DPS")
            {
                column.Item().Height(11.5f).AlignMiddle().ScaleToFit().Text($"DPS/{value}").FontSize(7.5f);
                continue;
            }
            column.Item().Height(11.5f).Row(row =>
            {
                row.ConstantItem(76).AlignMiddle().Text(label).FontSize(6.9f);
                row.ConstantItem(7).AlignMiddle().Text(":").FontSize(7);
                row.RelativeItem().BorderBottom(0.35f).BorderColor(Rule).AlignMiddle()
                    .ScaleToFit().Text(value).FontSize(7.5f);
            });
        }
    }

    private static void ItmBoxRow(RowDescriptor row, string value, int count, string label)
    {
        foreach (var ch in EpstBulletinLayout.ItmIdentityBoxes(value, count, label))
            row.RelativeItem().Height(12).Border(0.55f).BorderColor(Rule).AlignCenter().AlignMiddle()
                .ScaleToFit().Text(ch).FontSize(7.5f);
    }

    // Les identités ITM sont des valeurs imprimées, pas des lignes à compléter.
    // Seul le nom de l'élève est mis en gras ; le formulaire EPST reste inchangé.
    private static void ItmFields(ColumnDescriptor column, IReadOnlyList<(string Label, string Value)> fields)
    {
        foreach (var (label, value) in fields)
        {
            if (label == "N° PERMANENT")
            {
                column.Item().Height(12).Row(row =>
                {
                    row.ConstantItem(83).AlignMiddle().Text("N° PERMANENT :").FontSize(6.9f);
                    ItmBoxRow(row, value, EpstBulletinLayout.PermanentBoxes, "Numéro permanent");
                });
                continue;
            }
            column.Item().Height(11.5f).Row(row =>
            {
                row.ConstantItem(76).AlignMiddle().Text(label).FontSize(6.9f);
                row.ConstantItem(7).AlignMiddle().Text(":").FontSize(7);
                var text = row.RelativeItem().AlignMiddle().ScaleToFit().Text(value).FontSize(7.5f);
                if (label == "ÉLÈVE") text.Bold();
            });
        }
    }

    private static void GradeRow(RowDescriptor row, EpstBulletinLayout l, BulletinRow r, int columnCount)
    {
        var label = row.RelativeItem(l.Columns[0]).Height(BodyHeight).Border(0.5f).BorderColor(Rule)
            .PaddingHorizontal(3).AlignMiddle().ScaleToFit().Text(r.Label)
            .FontSize(r.Kind == BulletinRowKind.Subject ? 7.5f : 7.4f);
        if (r.Kind != BulletinRowKind.Subject) label.Bold();
        if (r.MergedValue is { } merged)
        {
            row.RelativeItem(l.Columns.Skip(1).Take(columnCount - 1).Sum()).Height(BodyHeight)
                .Border(0.5f).BorderColor(Rule).PaddingHorizontal(3).AlignMiddle().ScaleToFit()
                .Text(merged).FontSize(7.5f).Bold();
            return;
        }
        for (var i = 0; i < columnCount - 1; i++)
        {
            var cell = r.Cells[i];
            var box = row.RelativeItem(l.Columns[i + 1]).Height(BodyHeight).Border(0.5f).BorderColor(Rule)
                .Background(cell.Tone == BulletinTone.Blocked ? Shade : Colors.White);
            if (cell.Tone == BulletinTone.Diagonal)
                box.Svg(size => string.Create(CultureInfo.InvariantCulture,
                    $"<svg xmlns='http://www.w3.org/2000/svg' width='{size.Width}' height='{size.Height}'><path d='M0 {size.Height} L{size.Width} 0' stroke='#000' stroke-width='.6'/></svg>"));
            else
            {
                var value = box.PaddingHorizontal(1).AlignCenter().AlignMiddle().ScaleToFit().Text(cell.Text).FontSize(7.3f);
                if (cell.Bold) value.Bold();
            }
        }
    }

    private static void Page(PageDescriptor page, EpstBulletinLayout l, IReadOnlyList<BulletinRow> rows,
        bool last, int number, int count)
    {
        page.Size(PageSizes.A4);
        page.Margin(28);
        // Cadre continu du formulaire officiel, y compris entre la grille et les signatures.
        page.Background().Padding(28).Border(0.9f).BorderColor(Rule);
        page.DefaultTextStyle(style => style.FontFamily("Roboto").FontSize(7.5f).FontColor(Ink));

        page.Header().Border(0.9f).BorderColor(Rule).Column(header =>
        {
            header.Item().Height(64).BorderBottom(1).BorderColor(Rule).Padding(5).Row(row =>
            {
                row.ConstantItem(83).AlignMiddle().Image(RdcBulletinEmblems.Flag).FitArea();
                row.RelativeItem().AlignCenter().AlignMiddle().Column(mid =>
                {
                    mid.Item().AlignCenter().Text("REPUBLIQUE DEMOCRATIQUE DU CONGO").Bold().FontSize(10);
                    if (l.IsItm)
                    {
                        mid.Item().AlignCenter().Text(l.Ministry).Bold().FontSize(9);
                        mid.Item().AlignCenter().Text(EpstBulletinLayout.ItmEducation).Bold().FontSize(9);
                        mid.Item().AlignCenter().Text(l.ItmProvinceLine ?? "").Bold().FontSize(9);
                    }
                    else
                    {
                        mid.Item().PaddingTop(3).AlignCenter().Text(l.Ministry.ToUpper(CultureInfo.GetCultureInfo("fr-FR"))).FontSize(8.3f);
                        if (l.Division is { } division)
                            mid.Item().AlignCenter().Text(division).FontSize(7);
                    }
                });
                row.ConstantItem(75).AlignMiddle().Image(RdcBulletinEmblems.Arms).FitArea();
            });
            if (l.IsItm)
            {
                // Haut du bulletin ITM/IEM : identité de l'institut à gauche,
                // identité réelle de l'élève à droite. CODE porte son code anonyme.
                header.Item().BorderBottom(0.8f).BorderColor(Rule).Row(row =>
                {
                    row.RelativeItem().Padding(5).Column(left =>
                    {
                        ItmFields(left, l.SchoolFields);
                        left.Item().PaddingTop(2).Row(code =>
                        {
                            code.ConstantItem(42).AlignMiddle().Text("CODE :").FontSize(7.5f);
                            ItmBoxRow(code, l.StudentCode, EpstBulletinLayout.ItmCodeBoxes, "Code anonyme");
                        });
                    });
                    row.RelativeItem().BorderLeft(0.6f).BorderColor(Rule).Padding(5).Column(right => ItmFields(right, l.PupilFields));
                });
            }
            else
            {
                // N° ID est la référence interne persistée par l'établissement,
                // jamais le N° permanent ministériel ni un code anonyme de copie.
                header.Item().BorderBottom(0.8f).BorderColor(Rule).Row(row =>
                {
                    row.ConstantItem(55).AlignMiddle().Text("N° ID interne").FontSize(7.1f).Bold();
                    BoxRow(row, l.SchoolIdentifier, EpstBulletinLayout.IdentifierBoxes);
                });
                header.Item().BorderBottom(0.8f).BorderColor(Rule).Padding(5).Row(row =>
                {
                    row.RelativeItem().PaddingRight(8).Column(left =>
                    {
                        Fields(left, l.SchoolFields);
                        left.Item().PaddingTop(2).Row(code =>
                        {
                            code.ConstantItem(42).AlignMiddle().Text("CODE :").FontSize(7);
                            BoxRow(code, l.SchoolCode, EpstBulletinLayout.CodeBoxes);
                        });
                    });
                    row.RelativeItem().PaddingLeft(8).Column(right =>
                    {
                        // Dans le modèle, sexe et lieu/date sont sur les mêmes lignes.
                        var fields = l.PupilFields.ToDictionary(f => f.Label, f => f.Value);
                        right.Item().Height(11.5f).Row(r =>
                        {
                            r.RelativeItem(2).ScaleToFit().Text("ELEVE : " + fields["ÉLÈVE"]).FontSize(7.5f);
                            r.RelativeItem().ScaleToFit().Text("SEXE : " + fields["SEXE"]).FontSize(7.5f);
                        });
                        right.Item().Height(11.5f).Row(r =>
                        {
                            r.RelativeItem(2).ScaleToFit().Text("NE(E) A : " + fields["NÉ(E) À"]).FontSize(7.5f);
                            r.RelativeItem().ScaleToFit().Text("LE : " + fields["LE"]).FontSize(7.5f);
                        });
                        right.Item().Height(11.5f).ScaleToFit().Text("CLASSE : " + fields["CLASSE"]).FontSize(7.5f);
                        right.Item().PaddingTop(2).Row(perm =>
                        {
                            perm.ConstantItem(48).AlignMiddle().Text("N° PERM. :").FontSize(7);
                            BoxRow(perm, l.PermanentNumber, EpstBulletinLayout.PermanentBoxes);
                        });
                    });
                });
            }
            if (l.ContextNote is { } context)
                header.Item().Height(13).BorderBottom(0.8f).BorderColor(Rule).AlignCenter().AlignMiddle().ScaleToFit().Text(context).FontSize(7.5f);
            header.Item().Height(15).BorderBottom(0.8f).BorderColor(Rule).Row(row =>
            {
                row.RelativeItem(1.3f).AlignCenter().AlignMiddle().ScaleToFit().Text(l.Title).Bold().FontSize(9);
                row.RelativeItem().AlignCenter().AlignMiddle().ScaleToFit().Text(l.Subtitle).Bold().FontSize(9);
            });
        });

        // Les feuillets sont déjà découpés par le modèle partagé. Une grille
        // à coordonnées déterministes évite les contraintes de RowSpan de Table.
        page.Content().Column(content =>
        {
            const float gridWidth = 539f;
            var xs = new float[l.Columns.Count + 1];
            var total = l.Columns.Sum();
            for (var i = 0; i < l.Columns.Count; i++)
                xs[i + 1] = xs[i] + gridWidth * l.Columns[i] / total;
            xs[^1] = gridWidth;
            content.Item().Layers(layers =>
            {
                layers.PrimaryLayer().Height(36);
                foreach (var h in l.Head)
                {
                    var start = xs[h.Column];
                    var width = xs[h.Column + h.ColumnSpan] - start;
                    layers.Layer().PaddingLeft(start).PaddingTop(12 * h.Row)
                        .Width(width - 0.02f).Height(12 * h.RowSpan)
                        .Border(0.6f).BorderColor(Rule).Background(h.Black ? Shade : Colors.White)
                        .PaddingHorizontal(1).AlignCenter().AlignMiddle().ScaleToFit()
                        .Text(h.Text).Bold().FontSize(h.Column == 0 ? 9f : 7f);
                }
            });
            var summary = rows.Where(r => r.Kind == BulletinRowKind.Summary).ToList();
            foreach (var r in rows.Where(r => r.Kind != BulletinRowKind.Summary))
                content.Item().Row(row => GradeRow(row, l, r, l.Columns.Count));
            if (summary.Count > 0 && l.HasRepechage)
            {
                var numeric = l.Columns.Count - 2;
                content.Item().Row(row =>
                {
                    row.RelativeItem(l.Columns.Take(numeric).Sum()).Column(col =>
                    {
                        foreach (var summaryRow in summary)
                            col.Item().Row(r => GradeRow(r, l, summaryRow, numeric));
                    });
                    row.RelativeItem(l.Columns.Skip(numeric).Sum()).Height(summary.Count * BodyHeight)
                        .Border(0.5f).BorderColor(Rule).Padding(3).ScaleToFit().Column(col =>
                        {
                            foreach (var (decisionLabel, selected) in new[]
                            {
                                ("Passe (1)", l.Decision is "PASSE" or "PASSE APRÈS REPÊCHAGE"),
                                ("Double (1)", l.Decision == "DOUBLE"),
                                ("A échoué (1)", l.Decision?.StartsWith("A ÉCHOUÉ", StringComparison.Ordinal) == true),
                            })
                            {
                                var mention = col.Item().Text(decisionLabel).FontSize(7.5f);
                                if (l.Decision is not null and not "REPÊCHAGE" && !selected) mention.Strikethrough();
                                if (selected) mention.Bold();
                            }
                            col.Item().PaddingTop(1).Text("Le ……/……/………").FontSize(6.5f);
                            col.Item().PaddingTop(4).AlignCenter().Text("Le Chef d'Établissement").Bold().FontSize(7);
                            col.Item().PaddingTop(5).AlignCenter().Text("Sceau de l'école").FontSize(6);
                        });
                });
            }
            else
                foreach (var r in summary)
                    content.Item().Row(row => GradeRow(row, l, r, l.Columns.Count));
            if (count > 1)
                content.Item().AlignRight().Text($"Feuillet {number} / {count}").FontSize(7);
            if (last && l.Warning is { } warning)
                content.Item().Text(warning).FontSize(7).Bold();
        });

        page.Footer().Border(0.8f).BorderColor(Rule).Padding(5).Column(footer =>
        {
            if (last)
            {
                if (l.IsItm && l.AdditionalNote is { } note)
                    footer.Item().Height(30).ScaleToFit().Text(note).FontSize(7.3f);
                if (l.IsItm && l.VerificationUrl is { } url)
                    footer.Item().Row(row =>
                    {
                        row.ConstantItem(40).Height(40).Image(DocumentService.QrPng(url)).FitArea();
                        row.RelativeItem().PaddingLeft(5).AlignMiddle().Text("Vérifier ce bulletin : " + url).FontSize(7);
                    });
                // Ordre du formulaire : repêchage, passage, doublement, orientation.
                var ordered = l.HasRepechage ? l.Mentions.Skip(3).Concat(l.Mentions.Take(3)).ToList() : l.Mentions.ToList();
                for (var i = 0; i < ordered.Count; i++)
                {
                    var mention = ordered[i];
                    var text = footer.Item().Text($"({i + 1}) {mention.Text}").FontSize(7.3f);
                    if (mention.Struck) text.Strikethrough();
                }
                footer.Item().Row(row =>
                {
                    row.RelativeItem().PaddingTop(12).Text("Signature de l'élève").FontSize(7.2f).Bold();
                    row.RelativeItem().PaddingTop(9).AlignCenter().Text("Sceau de l'école").FontSize(7);
                    row.RelativeItem(1.3f).AlignCenter().Column(chief =>
                    {
                        chief.Item().AlignCenter().Text(l.PlaceAndDate).FontSize(7);
                        chief.Item().PaddingTop(7).AlignCenter().Text("Le Chef d'Établissement").FontSize(9).Bold();
                        chief.Item().PaddingTop(9).AlignCenter().Text("Noms et Signature").FontSize(7);
                    });
                });
                footer.Item().PaddingTop(2).Text(EpstBulletinLayout.Footnote).FontSize(7);
                footer.Item().Text(EpstBulletinLayout.Notice).FontSize(7).Bold();
            }
            else footer.Item().Text("Suite des branches et synthèse sur le feuillet suivant.").FontSize(7);
            footer.Item().Text(l.SystemNote).FontSize(6);
        });
    }
}

/// <summary>Drapeau de la RDC : champ bleu ciel, diagonale rouge bordée de jaune, étoile jaune.</summary>
public static class DrcFlag
{
    public const string Sky = "#007FFF";
    public const string Yellow = "#F7D618";
    public const string Red = "#CE1021";

    /// <summary>Sommets de l'étoile à cinq branches dans un repère 800 × 600.</summary>
    public static IReadOnlyList<(float X, float Y)> Star()
    {
        const float cx = 140, cy = 130, outer = 105, inner = 42;
        var points = new List<(float, float)>();
        for (var i = 0; i < 10; i++)
        {
            var radius = i % 2 == 0 ? outer : inner;
            var angle = -Math.PI / 2 + i * Math.PI / 5;
            points.Add(((float)(cx + radius * Math.Cos(angle)), (float)(cy + radius * Math.Sin(angle))));
        }
        return points;
    }

    public static readonly string Svg =
        "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 800 600\" width=\"800\" height=\"600\">" +
        "<defs><clipPath id=\"drc\"><rect width=\"800\" height=\"600\"/></clipPath></defs><g clip-path=\"url(#drc)\">" +
        $"<rect width=\"800\" height=\"600\" fill=\"{Sky}\"/>" +
        $"<line x1=\"-40\" y1=\"630\" x2=\"840\" y2=\"-30\" stroke=\"{Yellow}\" stroke-width=\"200\"/>" +
        $"<line x1=\"-40\" y1=\"630\" x2=\"840\" y2=\"-30\" stroke=\"{Red}\" stroke-width=\"140\"/>" +
        $"<polygon fill=\"{Yellow}\" points=\"" +
        string.Join(" ", Star().Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.X:0.#},{p.Y:0.#}"))) +
        "\"/></g></svg>";
}
