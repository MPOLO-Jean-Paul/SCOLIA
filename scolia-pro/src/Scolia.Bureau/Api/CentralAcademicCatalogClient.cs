using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Scolia.Bureau.Api;

/// <summary>Calendrier central. Les créations restent indépendantes des écritures financières.</summary>
public sealed class CentralAcademicCatalogClient : IDisposable
{
    private readonly HttpClient http;

    public CentralAcademicCatalogClient(HttpMessageHandler? handler = null)
    {
        http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(8),
        }, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(20) };
    }

    public async Task CreateYearAsync(Uri trustedOrigin, string schoolId, string sessionJwt,
        CentralAcademicYearCreation year, CancellationToken ct = default)
    {
        var origin = CentralPairingClient.RequireTrustedHttps(trustedOrigin);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(origin, "v1/catalog/academic-years"))
        {
            Content = JsonContent.Create(new
            {
                operation_id = year.OperationId,
                label = year.Label,
                start_month = year.StartMonth,
                end_month = year.EndMonth,
                last_on_time_day = year.LastOnTimeDay,
            }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", sessionJwt);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Created))
            throw new CentralPairingException((int)response.StatusCode, "Création centrale indisponible ou refusée.");
        var body = await CentralBoundedJson.ReadAsync(response, 8192, ct);
        if (body.ValueKind != JsonValueKind.Object ||
            !body.TryGetProperty("school_id", out var school) || school.ValueKind != JsonValueKind.String || school.GetString() != schoolId ||
            !body.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.String || status.GetString() != "applied" ||
            !body.TryGetProperty("operation_id", out var op) || op.ValueKind != JsonValueKind.String || !op.TryGetGuid(out var operation) ||
            !body.TryGetProperty("year_id", out var id) || id.ValueKind != JsonValueKind.String || !id.TryGetGuid(out var yearId) ||
            operation != year.OperationId || yearId != year.OperationId)
            throw new InvalidDataException("Accusé de création centrale incohérent.");
    }

    public async Task<CentralAcademicPage> ReadAsync(Uri trustedOrigin, string sessionJwt,
        Guid? after = null, int pageSize = 20, CancellationToken ct = default)
    {
        var origin = CentralPairingClient.RequireTrustedHttps(trustedOrigin);
        if (pageSize is < 1 or > 50) throw new ArgumentOutOfRangeException(nameof(pageSize));
        if (after == Guid.Empty) throw new ArgumentException("Curseur invalide.", nameof(after));
        if (string.IsNullOrWhiteSpace(sessionJwt) || sessionJwt.Length > 4096 ||
            sessionJwt.Count(c => c == '.') != 2 ||
            sessionJwt.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')))
            throw new ArgumentException("Session centrale requise.", nameof(sessionJwt));

        var cursor = after?.ToString("D") ?? string.Empty;
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(origin,
            FormattableString.Invariant($"v1/catalog/academic-years?after={cursor}&limit={pageSize}")));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", sessionJwt);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new CentralPairingException((int)response.StatusCode, "Calendrier central inaccessible ou non autorisé.");

        var root = await CentralBoundedJson.ReadAsync(response, 262_144, ct);
        try
        {
            var schoolId = root.GetProperty("school_id").GetString();
            if (string.IsNullOrWhiteSpace(schoolId) || schoolId.Length > 128)
                throw new InvalidDataException("Établissement central invalide.");
            var years = root.GetProperty("years");
            if (years.ValueKind != JsonValueKind.Array || years.GetArrayLength() > pageSize)
                throw new InvalidDataException("Page du calendrier invalide.");
            var rows = new List<CentralAcademicYear>();
            var previous = cursor;
            foreach (var y in years.EnumerateArray())
            {
                var id = Id(y, "id");
                var key = id.ToString("D");
                if (string.CompareOrdinal(key, previous) <= 0)
                    throw new InvalidDataException("Années centrales non ordonnées.");
                var start = Date(y, "start_date");
                var end = Date(y, "end_date");
                var status = y.GetProperty("status").GetString();
                var label = y.GetProperty("label").GetString();
                if (label is null || label.Length != 9 || label[4] != '-' ||
                    !int.TryParse(label.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var first) ||
                    !int.TryParse(label.AsSpan(5, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var second) ||
                    first is < 2000 or > 2199 || second != first + 1 || end < start ||
                    status is not ("Preparation" or "Open" or "Closed"))
                    throw new InvalidDataException("Année scolaire centrale invalide.");
                var periods = y.GetProperty("periods");
                if (periods.ValueKind != JsonValueKind.Array || periods.GetArrayLength() > 12)
                    throw new InvalidDataException("Périodes centrales invalides.");
                var items = new List<CentralAcademicPeriod>();
                var periodIds = new HashSet<Guid>();
                var months = new HashSet<(int, int)>();
                var lastOrder = 0;
                foreach (var p in periods.EnumerateArray())
                {
                    var periodId = Id(p, "id");
                    var order = p.GetProperty("order").GetInt32();
                    var month = p.GetProperty("month").GetInt32();
                    var calendarYear = p.GetProperty("calendar_year").GetInt32();
                    var name = p.GetProperty("name").GetString();
                    var due = Date(p, "due_date");
                    if (order <= lastOrder || order > 12 || month is < 1 or > 12 ||
                        calendarYear is < 2000 or > 2200 || string.IsNullOrWhiteSpace(name) ||
                        name.Length > 80 || !periodIds.Add(periodId) || !months.Add((calendarYear, month)))
                        throw new InvalidDataException("Période centrale incohérente.");
                    items.Add(new CentralAcademicPeriod(periodId, order, name, month, calendarYear, due));
                    lastOrder = order;
                }
                rows.Add(new CentralAcademicYear(id, label, start, end, status, y.GetProperty("is_current").GetBoolean(), items));
                previous = key;
            }
            var next = root.GetProperty("next").GetString();
            var more = root.GetProperty("has_more").GetBoolean();
            if (next != previous || (more && rows.Count != pageSize))
                throw new InvalidDataException("Curseur du calendrier incohérent.");
            return new CentralAcademicPage(schoolId, rows, rows.Count == 0 ? after : rows[^1].Id, more, Revision(root));
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException("Format du calendrier central invalide.", ex);
        }
    }

    /// <summary>Catalogue informatif des promotions, sans effectif ni montant.</summary>
    public async Task<CentralPromotionPage> ReadPromotionsAsync(Uri trustedOrigin, string sessionJwt,
        Guid yearId, Guid? after = null, int pageSize = 50, CancellationToken ct = default)
    {
        var origin = CentralPairingClient.RequireTrustedHttps(trustedOrigin);
        if (yearId == Guid.Empty || after == Guid.Empty) throw new ArgumentException("Année ou curseur invalide.");
        if (pageSize is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(pageSize));
        if (string.IsNullOrWhiteSpace(sessionJwt) || sessionJwt.Length > 4096 ||
            sessionJwt.Count(c => c == '.') != 2 ||
            sessionJwt.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')))
            throw new ArgumentException("Session centrale requise.", nameof(sessionJwt));

        var cursor = after?.ToString("D") ?? string.Empty;
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(origin,
            FormattableString.Invariant($"v1/catalog/promotions?year_id={yearId:D}&after={cursor}&limit={pageSize}")));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", sessionJwt);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new CentralPairingException((int)response.StatusCode, "Promotions centrales inaccessibles ou non autorisées.");

        var root = await CentralBoundedJson.ReadAsync(response, 262_144, ct);
        try
        {
            var school = root.GetProperty("school_id").GetString();
            if (string.IsNullOrWhiteSpace(school) || school.Length > 128 || Id(root, "year_id") != yearId)
                throw new InvalidDataException("Périmètre du catalogue invalide.");
            var elements = root.GetProperty("promotions");
            if (elements.ValueKind != JsonValueKind.Array || elements.GetArrayLength() > pageSize)
                throw new InvalidDataException("Page de promotions invalide.");
            var rows = new List<CentralPromotionRow>();
            var codes = new HashSet<string>(StringComparer.Ordinal);
            var previous = cursor;
            foreach (var row in elements.EnumerateArray())
            {
                var id = Id(row, "id");
                var key = id.ToString("D");
                var code = row.GetProperty("code").GetString();
                var name = row.GetProperty("name").GetString();
                var capacityValue = row.GetProperty("capacity");
                int? capacity = capacityValue.ValueKind == JsonValueKind.Null ? null : capacityValue.GetInt32();
                if (string.CompareOrdinal(key, previous) <= 0 ||
                    code is not { Length: 4 } || !code.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c)) ||
                    !codes.Add(code) || string.IsNullOrWhiteSpace(name) || name.Length > 120 || capacity is <= 0)
                    throw new InvalidDataException("Promotion centrale incohérente.");
                var sectionId = OptionalText(row, "section_id", 128);
                var sectionName = OptionalText(row, "section_name", 120);
                if ((sectionId is null) != (sectionName is null))
                    throw new InvalidDataException("Section centrale incohérente.");
                rows.Add(new CentralPromotionRow(id, code, name, sectionId, sectionName,
                    row.GetProperty("level").GetInt32(), capacity, row.GetProperty("is_active").GetBoolean(),
                    OptionalId(row, "school_cycle_id"), OptionalId(row, "academic_unit_id"),
                    OptionalText(row, "next_promotion_code", 120)));
                previous = key;
            }
            var next = root.GetProperty("next").GetString();
            var more = root.GetProperty("has_more").GetBoolean();
            if (next != previous || (more && rows.Count != pageSize))
                throw new InvalidDataException("Curseur des promotions incohérent.");
            return new CentralPromotionPage(school, yearId, rows, rows.Count == 0 ? after : rows[^1].Id, more, Revision(root));
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException("Format des promotions centrales invalide.", ex);
        }
    }

    private static string? OptionalText(JsonElement value, string property, int maxLength)
    {
        var field = value.GetProperty(property);
        if (field.ValueKind == JsonValueKind.Null) return null;
        var text = field.GetString();
        if (string.IsNullOrWhiteSpace(text) || text.Length > maxLength)
            throw new InvalidDataException("Champ central invalide.");
        return text;
    }

    private static Guid? OptionalId(JsonElement value, string property) =>
        value.GetProperty(property).ValueKind == JsonValueKind.Null ? null : Id(value, property);

    private static Guid Id(JsonElement value, string property)
    {
        if (!Guid.TryParseExact(value.GetProperty(property).GetString(), "D", out var id) || id == Guid.Empty)
            throw new InvalidDataException("Identifiant central invalide.");
        return id;
    }

    private static DateOnly Date(JsonElement value, string property)
    {
        if (!DateOnly.TryParseExact(value.GetProperty(property).GetString(), "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            throw new InvalidDataException("Date centrale invalide.");
        return date;
    }

    private static long? Revision(JsonElement root)
    {
        if (!root.TryGetProperty("revision", out var value)) return null;
        if (!value.TryGetInt64(out var revision) || revision < 0)
            throw new InvalidDataException("Révision de catalogue invalide.");
        return revision;
    }

    internal static async Task<(IReadOnlyList<T> Rows, long? Revision)> ReadSnapshotAsync<T>(
        Func<Guid?, Task<(IReadOnlyList<T> Rows, Guid? Next, bool More, long? Revision)>> read,
        CancellationToken ct)
    {
        var rows = new List<T>();
        Guid? cursor = null;
        long? revision = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var page = await read(cursor);
            if (cursor is null) revision = page.Revision;
            else if (page.Revision != revision || page.Rows.Count == 0)
                throw new InvalidDataException("Catalogue modifié ou incomplet pendant la lecture.");
            rows.AddRange(page.Rows);
            if (!page.More) return (rows, revision);
            // Les lecteurs valident déjà l'ordre strict des identifiants et le dernier curseur.
            if (revision is null || page.Next is null || page.Next == cursor)
                throw new InvalidDataException("Pagination centrale sans révision ou curseur fiable.");
            cursor = page.Next;
        }
    }

    public void Dispose() => http.Dispose();
}

public sealed record CentralAcademicPeriod(Guid Id, int Order, string Name, int Month, int CalendarYear, DateOnly DueDate);
public sealed record CentralAcademicYear(Guid Id, string Label, DateOnly StartDate, DateOnly EndDate,
    string Status, bool IsCurrent, IReadOnlyList<CentralAcademicPeriod> Periods);
public sealed record CentralAcademicPage(string SchoolId, IReadOnlyList<CentralAcademicYear> Years, Guid? Next, bool HasMore, long? Revision = null);

public sealed record CentralPromotionRow(Guid Id, string Code, string Name, string? SectionId,
    string? SectionName, int Level, int? Capacity, bool IsActive, Guid? SchoolCycleId,
    Guid? AcademicUnitId, string? NextPromotionCode);
public sealed record CentralPromotionPage(string SchoolId, Guid YearId,
    IReadOnlyList<CentralPromotionRow> Promotions, Guid? Next, bool HasMore, long? Revision = null);
