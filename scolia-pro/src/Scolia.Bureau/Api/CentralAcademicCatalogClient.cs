using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Scolia.Bureau.Api;

/// <summary>Lecture seule du calendrier central. Ne modifie ni la base scolaire,
/// ni les droits locaux, ni les échéances financières.</summary>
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
            return new CentralAcademicPage(schoolId, rows, rows.Count == 0 ? after : rows[^1].Id, more);
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException("Format du calendrier central invalide.", ex);
        }
    }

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

    public void Dispose() => http.Dispose();
}

public sealed record CentralAcademicPeriod(Guid Id, int Order, string Name, int Month, int CalendarYear, DateOnly DueDate);
public sealed record CentralAcademicYear(Guid Id, string Label, DateOnly StartDate, DateOnly EndDate,
    string Status, bool IsCurrent, IReadOnlyList<CentralAcademicPeriod> Periods);
public sealed record CentralAcademicPage(string SchoolId, IReadOnlyList<CentralAcademicYear> Years, Guid? Next, bool HasMore);
