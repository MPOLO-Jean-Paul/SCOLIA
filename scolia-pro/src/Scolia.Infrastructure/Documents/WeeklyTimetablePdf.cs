using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Scolia.Application.Abstractions;

namespace Scolia.Infrastructure.Documents;

/// <summary>Horaire officiel hebdomadaire : grille paysage, journées, récréations et sortie fusionnées,
/// deux emplacements de signature. Aucune identité ou signature n'est inventée.</summary>
public static class WeeklyTimetablePdf
{
    public static byte[] Build(TableDocument d)
    {
        DocumentService.Initialize();
        var metadata=(d.Subtitle??"").Split(" · ",StringSplitOptions.TrimEntries);
        var dateLine=metadata.LastOrDefault(x=>x.StartsWith("Fait à ",StringComparison.Ordinal))??"";
        var head=metadata.Where(x=>!x.StartsWith("Fait à ",StringComparison.Ordinal)).ToArray();
        return Document.Create(doc=>doc.Page(page=>
        {
            page.Size(PageSizes.A4.Landscape());
            page.Margin(22);
            page.DefaultTextStyle(s=>s.FontFamily("Roboto").FontSize(9).FontColor(Colors.Black));
            page.Header().Column(col=>
            {
                col.Item().AlignCenter().Text(d.School.Name.ToUpperInvariant()).FontSize(10).SemiBold();
                col.Item().PaddingTop(3).AlignCenter().Text("HORAIRE DE COURS").FontSize(17).Bold();
                foreach(var item in head)col.Item().PaddingTop(2).AlignCenter().Text(item).FontSize(10).SemiBold();
            });
            page.Content().PaddingTop(7).Table(table=>
            {
                var count=Math.Max(1,d.Columns.Count);
                table.ColumnsDefinition(c=>{c.ConstantColumn(75);for(var i=1;i<count;i++)c.RelativeColumn();});
                table.Header(h=>
                {
                    foreach(var label in d.Columns)h.Cell().Border(1).Padding(5).AlignMiddle().AlignCenter().Text(label).Bold().FontSize(9);
                });
                var occupied=new HashSet<(int Row,int Col)>();
                string At(int row,int col)=>col<d.Rows[row].Count?d.Rows[row][col]:"";
                for(var r=0;r<d.Rows.Count;r++)
                {
                    for(var c=0;c<count;c++)
                    {
                        if(occupied.Contains((r,c)))continue;
                        var value=At(r,c);
                        var spanAcross=c==1&&value=="RÉCRÉATION"&&Enumerable.Range(1,count-1).All(i=>At(r,i)==value);
                        var rows=1;
                        if(value=="SORTIE"&&c>0)
                        {
                            while(r+rows<d.Rows.Count&&At(r+rows,c)==value)rows++;
                            for(var a=1;a<rows;a++)occupied.Add((r+a,c));
                        }
                        if(spanAcross)for(var a=2;a<count;a++)occupied.Add((r,a));
                        var cell=table.Cell().Row((uint)r+1).Column((uint)c+1);
                        if(spanAcross)cell=cell.ColumnSpan((uint)(count-1));
                        if(rows>1)cell=cell.RowSpan((uint)rows);
                        var bar=value is "RÉCRÉATION" or "SORTIE";
                        var box=cell.Border(1).MinHeight(bar?22:36).Padding(3).AlignMiddle().AlignCenter();
                        if(bar||c==0)box.Text(value).SemiBold();
                        else
                        {
                            // Le nom du cours se distingue de celui de l'enseignant, sans tronquer les noms.
                            var parts=value.Split('\n');
                            box.Column(col=>
                            {
                                for(int i=0;i<parts.Length;i++)
                                {
                                    var label=col.Item().AlignCenter().Text(parts[i]).FontSize(i==0?9:8.5f);
                                    if(i==0)label.SemiBold();
                                }
                            });
                        }
                    }
                }
            });
            page.Footer().PaddingTop(7).Column(col=>
            {
                if(dateLine.Length>0)col.Item().AlignCenter().Text(dateLine).FontSize(9);
                col.Item().PaddingTop(4).Row(r=>
                {
                    r.RelativeItem().Column(c=>
                    {
                        c.Item().AlignCenter().Text("Le Préfet des études").Bold();
                        c.Item().Height(26);
                        c.Item().AlignCenter().Text("Signature : ______________________");
                    });
                    r.RelativeItem().Column(c=>
                    {
                        c.Item().AlignCenter().Text("Le Proviseur").Bold();
                        c.Item().Height(26);
                        c.Item().AlignCenter().Text("Signature : ______________________");
                    });
                });
            });
        })).GeneratePdf();
    }
}
