using System.Text.Json;
using Scolia.Bureau.Api;

namespace Scolia.Bureau.Infrastructure;

/// <summary>Réunit les feuilles autorisées, à partir des copies locales projetées par ScoliaClient.
/// La file locale durable reste intacte : le transfert n'est ni un reçu de remise ni une synchronisation confirmée.</summary>
internal static class TeacherMarkTransfer
{
    internal static string[] Kinds(string semester) => semester switch
    {
        "JuryEpreuve" or "JuryBloc" => ["Jury"],
        "S1" => ["S1", "Appui"],
        "S2" => ["S2", "Appui"],
        "Annuel" => ["S1", "S2", "Appui"],
        _ => throw new InvalidDataException("Un cours possède un régime de cotes inconnu. Actualisez vos cours.")
    };

    internal static IEnumerable<MarkTransferRow> Graded(TeacherCourseDto assigned, string kind, MarkSheetDto sheet)
    {
        if (sheet is null || sheet.Rows is null || !sheet.Anonymous || sheet.CourseId != assigned.Course.Id
            || sheet.Kind != kind || sheet.Semester != assigned.Course.Semester
            || sheet.MaxScore != assigned.Course.MaxScore || sheet.Rows.Any(r => !string.IsNullOrWhiteSpace(r.FullName) || !string.IsNullOrWhiteSpace(r.Matricule)))
            throw new InvalidDataException("Une feuille locale ne correspond plus au cours anonyme autorisé. Actualisez-la.");
        var max = kind == "Appui" ? 10m : sheet.MaxScore;
        var ids = new HashSet<Guid>();
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in sheet.Rows)
        {
            if (!ids.Add(r.EnrollmentId)) throw new InvalidDataException("La feuille contient deux lignes pour une même inscription.");
            if (!string.IsNullOrWhiteSpace(r.Code) && r.Code != "—" && !codes.Add(r.Code))
                throw new InvalidDataException("La feuille contient deux copies portant le même code anonyme.");
            if (r.Value is not { } value) continue; // zéro est une vraie cote ; null seul est exclu.
            var row = new MarkTransferRow(assigned.PromotionId, assigned.Course.Id, r.EnrollmentId,
                r.Code ?? "", kind, value, max, assigned.Promotion, sheet.Course);
            MarkTransferWorkbook.ValidateRow(row); // jamais substituer le nom, le matricule ni une chaîne vide au code.
            yield return row;
        }
    }

    internal static void RequirePendingIncluded(IReadOnlyList<OutboxItem> pending, IReadOnlyList<MarkTransferRow> rows)
    {
        var actual = rows.ToDictionary(r => (r.CourseId, r.Kind, r.Code), r => r.Value);
        var expected = new Dictionary<(Guid, string, string), decimal>();
        foreach (var item in pending.Where(p => p.Method == "POST" && p.Path == "api/deliberation/cotes-par-code"))
        {
            using var document = JsonDocument.Parse(item.Body);
            var body = document.RootElement;
            if (!body.TryGetProperty("courseId", out var course) || !course.TryGetGuid(out var courseId)
                || !body.TryGetProperty("kind", out var kind) || kind.GetString() is not { } kindValue
                || !body.TryGetProperty("code", out var code) || code.GetString() is not { } codeValue
                || !body.TryGetProperty("value", out var value) || !value.TryGetDecimal(out var number))
                throw new InvalidDataException("Une opération de cote locale n'a pas pu être relue.");
            expected[(courseId, kindValue, codeValue)] = number;
        }
        foreach (var (key, value) in expected)
            if (!actual.TryGetValue(key, out var included) || included != value)
                throw new InvalidDataException("Une cote sauvegardée localement manque dans les feuilles disponibles. Actualisez vos cours avant le transfert ; aucune cote ne sera oubliée silencieusement.");
    }
}
