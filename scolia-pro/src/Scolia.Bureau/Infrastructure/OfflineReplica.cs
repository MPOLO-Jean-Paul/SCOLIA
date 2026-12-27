using System.Text.Json;
using System.Text.Json.Nodes;
using Scolia.Bureau.Api;

namespace Scolia.Bureau.Infrastructure;

/// <summary>
/// Read-your-writes dans une réplique locale : la copie du serveur reste intacte,
/// les opérations non confirmées sont superposées à l'affichage dans leur ordre.
/// Un refus ou un abandon retire automatiquement sa projection ; aucune opération
/// ne devient une écriture serveur sans acquittement.
/// </summary>
public static class OfflineReplica
{
    private static readonly string[] StudentFields =
    [
        "lastName", "middleName", "firstName", "gender", "birthDate", "birthPlace",
        "nationality", "address", "phone", "email", "guardianName", "guardianRelation",
        "guardianPhone", "guardianPhone2", "notes",
    ];

    /// <summary>Retourne la dernière vue de travail à partir d'un cliché et de l'outbox.</summary>
    public static string? Project(string path, string? snapshot, OfflineStore store, bool allowNewAttendanceDate = false)
    {
        if (IsDailyAttendancePath(path) && snapshot is not null)
        {
            var dailySheet = JsonSerializer.Deserialize<DailyAttendanceSheetDto>(snapshot, Json.Options);
            if (dailySheet is null) return snapshot;
            var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(2));
            if (allowNewAttendanceDate && dailySheet.Date < today) dailySheet = NewAttendanceDay(dailySheet, today);
            foreach (var pendingItem in store.Outbox().Where(o => o.Method == "PUT" && o.Path == path))
            {
                var input = JsonSerializer.Deserialize<DailyAttendanceInputDto>(pendingItem.Body, Json.Options);
                if (input is null || input.Date != dailySheet.Date) continue;
                dailySheet = Matches(dailySheet, input) ? ApplyChanges(dailySheet,input) with { Pending = true, CanWrite = false }
                    : dailySheet with { Pending = true, CanWrite = false };
            }
            return JsonSerializer.Serialize(dailySheet, Json.Options);
        }

        // Un compte reste utilisable pendant la coupure : déduire de son
        // cliché les échéances déjà encaissées localement, y compris partiellement.
        if (path.StartsWith("api/inscriptions/", StringComparison.Ordinal) &&
            path.EndsWith("/compte", StringComparison.Ordinal) && snapshot is not null)
        {
            if (JsonSerializer.Deserialize<AccountDto>(snapshot, Json.Options) is { } account)
            {
                var projected = OfflineFinance.ProjectAccount(account, store);
                return ReferenceEquals(projected, account) ? snapshot : JsonSerializer.Serialize(projected, Json.Options);
            }
        }

        // Accusés locaux : ne créent ni numéro de reçu officiel ni code QR valide.
        if (path.StartsWith("api/paiements/", StringComparison.Ordinal) &&
            Guid.TryParse(path["api/paiements/".Length..], out var receiptId) &&
            OfflineFinance.PendingReceipt(store, receiptId) is { } localReceipt)
            return JsonSerializer.Serialize(localReceipt, Json.Options);

        // La majorité des GET (accueil, journal, listes et paramètres) n'ont
        // aucune projection locale. Éviter de relire/déchiffrer l'outbox pour eux.
        var isAnonymousSheet = path.StartsWith("api/deliberation/feuille?", StringComparison.Ordinal);
        var isStudent = TryStudentId(path, out var studentId);
        var isGradeSheet = path.StartsWith("api/scolarite/evaluations/", StringComparison.Ordinal)
            && path.EndsWith("/notes", StringComparison.Ordinal);
        var isAttendanceSheet = path.StartsWith("api/scolarite/presences?", StringComparison.Ordinal);
        if (!isStudent && (!isAnonymousSheet && !isGradeSheet && !isAttendanceSheet || snapshot is null))
            return snapshot;
        var pending = store.Outbox();
        if (pending.Count == 0) return snapshot;

        // Feuilles anonymes de l'enseignant : superposer uniquement les notes
        // de ce cours/nature déjà en attente, sans créer de note officielle.
        // Le serveur revérifie les autorisations et le maxima au retour réseau.
        if (isAnonymousSheet && snapshot is not null)
            return ProjectAnonymousMarks(path, snapshot, pending);

        if (isStudent)
        {
            JsonObject? student = snapshot is null ? PendingRegistration(store, pending, studentId)
                : JsonNode.Parse(snapshot) as JsonObject;
            if (student is null) return snapshot;
            foreach (var operation in pending)
            {
                if (operation.Method != "PUT" || !string.Equals(operation.Path, path, StringComparison.Ordinal))
                    continue;
                if (JsonNode.Parse(operation.Body) is JsonObject fields)
                    CopyStudentFields(student, fields);
            }
            return student.ToJsonString(Json.Options);
        }

        // Les saisies de notes et de présences ont les mêmes clés métier que les
        // lignes de la copie reçue. Ne jamais synthétiser des dossiers absents.
        if (snapshot is null || (!isGradeSheet && !isAttendanceSheet)) return snapshot;

        if (JsonNode.Parse(snapshot) is not JsonObject sheet || sheet["rows"] is not JsonArray rows)
            return snapshot;

        foreach (var operation in pending)
        {
            if (operation.Method != "PUT" || !string.Equals(operation.Path, path, StringComparison.Ordinal))
                continue;
            if (JsonNode.Parse(operation.Body) is not JsonArray changes) continue;
            foreach (var change in changes.OfType<JsonObject>())
            {
                if (change["enrollmentId"]?.ToString() is not { Length: > 0 } id) continue;
                var row = rows.OfType<JsonObject>().FirstOrDefault(r =>
                    string.Equals(r["enrollmentId"]?.ToString(), id, StringComparison.OrdinalIgnoreCase));
                if (row is null) continue;
                if (isGradeSheet)
                {
                    if (change.ContainsKey("score")) row["score"] = change["score"]?.DeepClone();
                    if (change.ContainsKey("comment")) row["comment"] = change["comment"]?.DeepClone();
                }
                else
                {
                    if (change.ContainsKey("status")) row["status"] = change["status"]?.DeepClone();
                    if (change.ContainsKey("note")) row["note"] = change["note"]?.DeepClone();
                }
            }
        }
        return sheet.ToJsonString(Json.Options);
    }

    public static bool IsDailyAttendancePath(string path)
    {
        const string prefix = "api/enseignant/presences/";
        return path.StartsWith(prefix,StringComparison.Ordinal) && Guid.TryParseExact(path[prefix.Length..],"D",out _);
    }

    internal static DailyAttendanceSheetDto NewAttendanceDay(DailyAttendanceSheetDto cached, DateOnly date) =>
        cached with { Date = date, DayId = null, Revision = 0, Finalized = false, CanWrite = cached.YearOpen,
            Pending = false, OfflineTemplate = true, SourceDate = cached.SourceDate ?? cached.Date,
            Rows = cached.Rows.Select(row => row with { Status = null }).ToArray() };

    private static bool Matches(DailyAttendanceSheetDto sheet, DailyAttendanceInputDto input) =>
        sheet.SchoolId == input.SchoolId && sheet.AcademicYearId == input.AcademicYearId && sheet.Date == input.Date &&
        sheet.DayId == input.ExpectedDayId && sheet.Revision == input.ExpectedRevision &&
        sheet.RosterFingerprint == input.RosterFingerprint && !sheet.Finalized;

    private static DailyAttendanceSheetDto ApplyChanges(DailyAttendanceSheetDto sheet, DailyAttendanceInputDto input)
    {
        var changes = input.Changes.ToDictionary(c => c.RowToken, c => c.Status, StringComparer.OrdinalIgnoreCase);
        return sheet with { Rows = sheet.Rows.Select(r => changes.TryGetValue(r.RowToken, out var status)
            ? r with { Status = status } : r).ToArray() };
    }

    /// <summary>Le reçu du serveur confirme la projection locale ; jamais un simple HTTP 202.</summary>
    internal static string? ConfirmDailyAttendance(string? snapshot, DailyAttendanceInputDto input, DailyAttendanceReceiptDto receipt)
    {
        if (snapshot is null || receipt.OperationId != input.OperationId || receipt.Date != input.Date ||
            receipt.Revision != input.ExpectedRevision + 1 || receipt.DayId == Guid.Empty || receipt.Finalized != input.Finalize) return null;
        var sheet = JsonSerializer.Deserialize<DailyAttendanceSheetDto>(snapshot, Json.Options);
        if (sheet is null || sheet.SchoolId != input.SchoolId || sheet.AcademicYearId != input.AcademicYearId) return null;
        if (sheet.Date > input.Date) return snapshot;
        if (sheet.Date < input.Date) sheet = NewAttendanceDay(sheet,input.Date);
        if (sheet.Revision == receipt.Revision && sheet.DayId == receipt.DayId && sheet.Finalized == receipt.Finalized) return snapshot;
        if (!Matches(sheet,input)) return null;
        sheet = ApplyChanges(sheet,input) with { DayId = receipt.DayId, Revision = receipt.Revision, Finalized = receipt.Finalized,
            CanWrite = sheet.YearOpen && !receipt.Finalized, Pending = false, OfflineTemplate = false, SourceDate = null };
        return JsonSerializer.Serialize(sheet,Json.Options);
    }

    private static string ProjectAnonymousMarks(string path, string snapshot, IReadOnlyList<OutboxItem> pending)
    {
        var query = path[(path.IndexOf('?') + 1)..].Split('&')
            .Select(part => part.Split('=', 2))
            .Where(part => part.Length == 2)
            .ToDictionary(part => Uri.UnescapeDataString(part[0]), part => Uri.UnescapeDataString(part[1]),
                StringComparer.OrdinalIgnoreCase);
        if (!query.TryGetValue("coursId", out var courseId) ||
            !query.TryGetValue("nature", out var kind) ||
            !query.TryGetValue("anonyme", out var isAnonymous) ||
            !string.Equals(isAnonymous, "true", StringComparison.OrdinalIgnoreCase))
            return snapshot;
        if (JsonNode.Parse(snapshot) is not JsonObject sheet || sheet["rows"] is not JsonArray rows)
            return snapshot;

        foreach (var item in pending.Where(p => p.Method == "POST" &&
                     p.Path == "api/deliberation/cotes-par-code"))
        {
            if (JsonNode.Parse(item.Body) is not JsonObject body ||
                !string.Equals(body["courseId"]?.ToString(), courseId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(body["kind"]?.ToString(), kind, StringComparison.OrdinalIgnoreCase) ||
                body["code"]?.ToString() is not { Length: > 0 } code)
                continue;
            var row = rows.OfType<JsonObject>().FirstOrDefault(r =>
                string.Equals(r["code"]?.ToString(), code, StringComparison.OrdinalIgnoreCase));
            if (row is not null)
                row["value"] = body["value"]?.DeepClone();
        }
        return sheet.ToJsonString(Json.Options);
    }

    /// <summary>
    /// Projection efficace des modifications nominatives dans le registre :
    /// tous les changements du journal sont déjà chargés en mémoire.
    /// </summary>
    public static StudentListItem ApplyStudentEdits(StudentListItem row, IReadOnlyList<OutboxItem> pending)
    {
        JsonObject? view = null;
        foreach (var item in pending)
        {
            if (item.Method != "PUT" || item.Path != $"api/apprenants/{row.Id}")
                continue;
            if (JsonNode.Parse(item.Body) is not JsonObject change) continue;
            view ??= JsonSerializer.SerializeToNode(row, Json.Options)!.AsObject();
            CopyStudentFields(view, change);
        }
        return view is null ? row : view.Deserialize<StudentListItem>(Json.Options) ?? row;
    }

    /// <summary>
    /// Inscriptions encore locales : matricule provisoire clairement distinct d'un
    /// matricule officiel, jamais de reçu ni d'inscription serveur fabriqués.
    /// </summary>
    public static IReadOnlyList<StudentListItem> PendingRegistrationRows(OfflineStore store,
        IReadOnlyList<OutboxItem>? pending = null)
    {
        var promotions = Promotions(store);
        var rows = new List<StudentListItem>();
        foreach (var item in pending ?? store.Outbox())
        {
            if (item.Method != "POST" || item.Path != "api/apprenants" ||
                !Guid.TryParse(item.Id, out var localId)) continue;
            if (JsonNode.Parse(item.Body) is not JsonObject body ||
                body["identity"] is not JsonObject identity) continue;
            var promotionId = Guid.TryParse(body["promotionId"]?.ToString(), out var id) ? id : Guid.Empty;
            var promotionCode = promotions.FirstOrDefault(p => p.Id == promotionId)?.Code;
            var enrolledOn = DateOnly.TryParseExact(body["enrolledOn"]?.ToString(), "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date)
                ? (DateOnly?)date : null;
            rows.Add(new StudentListItem(localId, null, ProvisionalMatricule(item),
                Value(identity, "lastName"), Value(identity, "middleName"),
                Value(identity, "firstName"), Value(identity, "gender"), promotionCode,
                "En attente", Value(identity, "guardianPhone"), 0m, 0m, EnrolledOn: enrolledOn));
        }
        return rows;
    }

    private static JsonObject? PendingRegistration(OfflineStore store, IReadOnlyList<OutboxItem> pending, Guid studentId)
    {
        var item = pending.FirstOrDefault(x => x.Method == "POST" &&
            x.Path == "api/apprenants" && Guid.TryParse(x.Id, out var id) && id == studentId);
        if (item is null || JsonNode.Parse(item.Body) is not JsonObject body ||
            body["identity"] is not JsonObject fields) return null;

        // Le matricule et l'identifiant d'inscription définitifs restent à attribuer.
        var student = new StudentDto(studentId, ProvisionalMatricule(item),
            Value(fields, "lastName"), Value(fields, "middleName"), Value(fields, "firstName"),
            Value(fields, "gender"), null, null, null, null, null, null,
            null, null, null, null,
            "Inscription locale en attente de confirmation par le serveur.", false,
            Array.Empty<EnrollmentDto>(), 0);
        var node = JsonSerializer.SerializeToNode(student, Json.Options)!.AsObject();
        CopyStudentFields(node, fields);
        return node;
    }

    private static string ProvisionalMatricule(OutboxItem item) => "LOCAL-" + item.Id[..Math.Min(8, item.Id.Length)].ToUpperInvariant();

    private static string Value(JsonObject obj, string key) => obj[key]?.ToString() ?? string.Empty;

    private static IReadOnlyList<PromotionDto> Promotions(OfflineStore store)
    {
        try
        {
            if (store.ReadPage("api/etablissement/promotions") is { } cached)
                return JsonSerializer.Deserialize<List<PromotionDto>>(cached.Json, Json.Options) ?? [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidDataException) { }
        return [];
    }

    private static bool TryStudentId(string path, out Guid studentId)
    {
        studentId = Guid.Empty;
        if (!path.StartsWith("api/apprenants/", StringComparison.Ordinal)) return false;
        var id = path["api/apprenants/".Length..];
        return Guid.TryParse(id, out studentId);
    }

    private static void CopyStudentFields(JsonObject target, JsonObject source)
    {
        foreach (var field in StudentFields)
            if (source.ContainsKey(field)) target[field] = source[field]?.DeepClone();
    }
}
