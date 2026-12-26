using System.Runtime.CompilerServices;
using System.Text.Json;
using Scolia.Bureau.Api;
using Scolia.Domain.Common;

namespace Scolia.Bureau.Infrastructure;

/// <summary>
/// Recherche sans serveur depuis le registre chiffré local. L'index trié est
/// construit UNE fois par révision du compte et réutilisé à chaque caractère.
/// L'instance est faiblement référencée pour être libérée avec la session.
/// </summary>
public static class OfflineStudentSearch
{
    public sealed record Result(PagedResult<StudentListItem> Page, int Loaded, int Registered, bool Complete);
    private sealed record Indexed(StudentListItem Student, string SearchKey, string NormalizedKey);
    private sealed record Snapshot(IReadOnlyList<Indexed> Rows, int Loaded, int Registered, bool Complete);
    private sealed class CachedIndex
    {
        public object Gate { get; } = new();
        public long Revision = -1;
        public string User = string.Empty;
        public bool HasEnrollmentDates;
        public Snapshot? Value;
    }

    private static readonly ConditionalWeakTable<OfflineStore, CachedIndex> Indexes = new();

    internal static IReadOnlyList<StudentListItem> Suggest(OfflineStore store, string text, CancellationToken token)
    {
        var terms = TextKey.Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length == 0 || LoadIndex(store, needDates: false) is not { } snapshot) return [];
        var matches = new List<StudentListItem>(8);
        foreach (var row in snapshot.Rows)
        {
            token.ThrowIfCancellationRequested();
            if (!terms.All(term => row.NormalizedKey.Contains(term, StringComparison.Ordinal))) continue;
            matches.Add(row.Student);
            if (matches.Count == 8) break;
        }
        return matches;
    }

    /// <summary>Filtre en mémoire sans refaire des centaines de requêtes SQLite.</summary>
    public static Result? Search(OfflineStore store, string? query, string? promotionCode,
        string? status, int requestedPage, int pageSize = 50, DateOnly? enrolledMonth = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);
        var snapshot = LoadIndex(store, enrolledMonth is not null);
        if (snapshot is null) return null;

        var term = (query ?? string.Empty).Trim();
        var filtered = snapshot.Rows.Where(x =>
            (enrolledMonth is not { } month || x.Student.EnrolledOn is { } signed &&
                signed.Year == month.Year && signed.Month == month.Month) &&
            (string.IsNullOrWhiteSpace(promotionCode) ||
             string.Equals(x.Student.PromotionCode, promotionCode, StringComparison.OrdinalIgnoreCase)) &&
            (string.IsNullOrWhiteSpace(status) ||
             string.Equals(x.Student.Status, status, StringComparison.OrdinalIgnoreCase)) &&
            (term.Length == 0 || x.SearchKey.Contains(term, StringComparison.OrdinalIgnoreCase)));
        var matches = (enrolledMonth is null ? filtered : filtered.OrderBy(x => x.Student.PromotionCode, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Student.EnrolledOn)).ToList();
        var complete = snapshot.Complete && (enrolledMonth is null || snapshot.Rows.All(x =>
            x.Student.EnrolledOn is not null || !string.IsNullOrWhiteSpace(promotionCode) &&
            !string.Equals(x.Student.PromotionCode, promotionCode, StringComparison.OrdinalIgnoreCase)));

        var safePage = Math.Clamp(requestedPage, 1,
            Math.Max(1, (int)Math.Ceiling(matches.Count / (double)pageSize)));
        var items = matches.Skip((safePage - 1) * pageSize).Take(pageSize)
            .Select(x => x.Student).ToList();
        return new Result(
            new PagedResult<StudentListItem>(items, matches.Count, safePage, pageSize, null)
            {
                PromotionCounts = matches.GroupBy(row => row.Student.PromotionCode ?? "Sans promotion")
                    .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(group => new PromotionCount(group.Key, group.Count())).ToList()
            },
            snapshot.Loaded, snapshot.Registered, complete);
    }

    private static Snapshot? LoadIndex(OfflineStore store, bool needDates)
    {
        var cache = Indexes.GetValue(store, _ => new CachedIndex());
        lock (cache.Gate)
        {
            var revision = store.SearchRevision;
            var user = store.User;
            var generation = store.ReadGeneration;
            if (cache.Revision == revision && cache.User == user && (!needDates || cache.HasEnrollmentDates)) return cache.Value;
            var index = BuildIndex(store, user, needDates);
            if (user != store.User || generation != store.ReadGeneration) return null;
            // Si une synchronisation est arrivée pendant la lecture, la
            // prochaine recherche rebâtit l'index à partir du nouvel état.
            cache.Revision = store.SearchRevision == revision ? revision : -1;
            cache.User = user;
            cache.HasEnrollmentDates = needDates;
            cache.Value = index;
            return index;
        }
    }

    private static Snapshot? BuildIndex(OfflineStore store, string user, bool needDates)
    {
        if (user.Length == 0) return null;
        var pending = store.Outbox();
        var provisional = OfflineReplica.PendingRegistrationRows(store, pending);
        var paths = Enumerable.Range(1, OfflinePreparation.MaximumPages)
            .Select(OfflinePreparation.PagePath).ToList();
        var pages = store.ReadPages(paths);
        var items = new Dictionary<Guid, StudentListItem>();
        var registered = 0;
        var snapshotFound = false;

        foreach (var path in paths)
        {
            if (!pages.TryGetValue(path, out var json)) break;
            PagedResult<StudentListItem>? page;
            try { page = JsonSerializer.Deserialize<PagedResult<StudentListItem>>(json, Json.Options); }
            catch (JsonException) { return null; }
            if (page is null) return null;
            snapshotFound = true;
            registered = Math.Max(registered, page.Total);
            foreach (var row in page.Items)
                items[row.Id] = OfflineReplica.ApplyStudentEdits(row, pending);
            if (items.Count >= registered) break;
        }
        if (!snapshotFound && provisional.Count == 0) return null;
        if (needDates)
        {
            var missing = items.Values.Where(row => row.EnrolledOn is null && row.EnrollmentId is not null)
                .ToDictionary(row => $"api/apprenants/{row.Id}", StringComparer.Ordinal);
            foreach (var batch in missing.Keys.Chunk(OfflineDatabase.MaximumReadKeys))
            foreach (var (path, json) in store.ReadPages(batch))
            {
                try
                {
                    var row = missing[path];
                    var details = JsonSerializer.Deserialize<StudentDto>(json, Json.Options);
                    var enrollment = details?.Enrollments?.FirstOrDefault(item => item.Id == row.EnrollmentId);
                    if (details?.Id == row.Id && enrollment is not null)
                        items[row.Id] = row with { EnrolledOn = enrollment.EnrolledOn };
                }
                catch (JsonException) { /* Une fiche illisible reste signalée comme incomplète. */ }
            }
        }
        var loadedFromServer = items.Count;
        foreach (var row in provisional) items[row.Id] = row;
        var ordered = items.Values
            .OrderBy(s => s.LastName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.MiddleName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.FirstName, StringComparer.OrdinalIgnoreCase)
            .Select(s =>
            {
                var nameAndCode = string.Join(" ", s.Matricule, s.LastName, s.MiddleName, s.FirstName);
                return new Indexed(s, $"{nameAndCode} {s.GuardianPhone}", TextKey.Normalize(nameAndCode));
            })
            .ToList();
        return new Snapshot(ordered, ordered.Count, registered + provisional.Count,
            snapshotFound && loadedFromServer >= registered);
    }
}
