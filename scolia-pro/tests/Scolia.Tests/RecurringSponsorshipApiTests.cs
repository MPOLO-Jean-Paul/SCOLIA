using System.Net;
using System.Text.Json;

namespace Scolia.Tests;

public sealed class RecurringSponsorshipApiTests : IDisposable
{
    private readonly ScoliaApp app = new();
    public void Dispose() => app.Dispose();

    private static Task<JsonElement> Account(HttpClient admin, string enrollmentId) =>
        admin.GetAsync($"/api/inscriptions/{enrollmentId}/compte").Ok();

    private static JsonElement[] Months(JsonElement account) => account.GetProperty("lines").EnumerateArray()
        .Where(l => l.GetProperty("kind").GetString() == "Mensualite").ToArray();

    private static object Agreement(DateOnly start, decimal amount) => new
    {
        sponsorName = "Fondation de test", reason = "Convention mensuelle", effectiveFrom = start,
        type = "PartielleResteMensuel", monthlyAmount = amount
    };

    [Fact]
    public async Task Forfait_saisi_une_fois_recouvre_les_mois_et_ne_modifie_pas_les_recus()
    {
        var admin = await app.InstalledAdmin();
        var promotion = await admin.Post("/api/etablissement/promotions", new
        {
            code = "INF1", name = "Première année", level = 1, isActive = true, monthlyFee = 55000m,
            oneTimeFees = Array.Empty<object>()
        }).Ok();
        var student = await admin.Post("/api/apprenants", new
        {
            identity = new { lastName = "MAKAYA", middleName = "KABILA", firstName = "Joël",
                birthPlace = "Lubumbashi", birthDate = new DateOnly(2007, 3, 14), gender = "M",
                guardianPhone = "0812345678", guardianName = "Parent" },
            promotionId = promotion.GetProperty("id").GetString(), confirmDuplicate = false
        }).Ok();
        var enrollmentId = student.GetProperty("enrollments")[0].GetProperty("id").GetString()!;
        var months = Months(await Account(admin, enrollmentId));
        Assert.True(months.Length >= 3);
        var first = months[0].GetProperty("feeItemId").GetString();
        var second = months[1].GetProperty("feeItemId").GetString();
        await admin.Post("/api/paiements", new { enrollmentId, amount = 40000m,
            method = "Especes", feeItemIds = new[] { first } }).Ok();

        var start = DateOnly.Parse(months[0].GetProperty("dueDate").GetString()!,
            System.Globalization.CultureInfo.InvariantCulture);
        var path = $"/api/inscriptions/{enrollmentId}/prises-en-charge";
        var created = await admin.Post(path, Agreement(start, 25000m)).Ok();
        var sponsorId = created.GetProperty("id").GetString();
        Assert.Equal("Partielle (reste fixe)", created.GetProperty("type").GetString());
        Assert.Equal(25000m, created.GetProperty("monthlyAmount").GetDecimal());

        var covered = Months(await Account(admin, enrollmentId));
        Assert.Equal(40000m, covered[0].GetProperty("paid").GetDecimal());
        Assert.Equal(0m, covered[0].GetProperty("remaining").GetDecimal());
        Assert.Equal(15000m, covered[0].GetProperty("covered").GetDecimal());
        Assert.All(covered.Skip(1), line =>
        {
            Assert.Equal(30000m, line.GetProperty("covered").GetDecimal());
            Assert.Equal(25000m, line.GetProperty("remaining").GetDecimal());
        });
        var overlap = await admin.Post(path, Agreement(start, 20000m)).Fail();
        Assert.Equal(HttpStatusCode.BadRequest, overlap.Status);
        await admin.Post("/api/paiements", new { enrollmentId, amount = 25000m,
            method = "Especes", feeItemIds = new[] { second } }).Ok();
        var paid = await Account(admin, enrollmentId);
        Assert.Equal(65000m, paid.GetProperty("totalPaid").GetDecimal());
        Assert.Equal(0m, Months(paid)[1].GetProperty("remaining").GetDecimal());

        // La prévision est la somme des échéances réelles par date, à l'exclusion des paiements
        // et prises en charge. L'argent déjà versé n'y est pas ajouté une seconde fois.
        var promotionId = promotion.GetProperty("id").GetString();
        var query = $"?promotionId={promotionId}";
        var dashboard = await admin.GetAsync("/api/rapports/tableau-de-bord" + query).Ok();
        var forecast = dashboard.GetProperty("receivableForecast");
        var asOf = DateOnly.Parse(forecast.GetProperty("asOf").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
        var forecastMonths = forecast.GetProperty("months").EnumerateArray().ToList();
        var lines = paid.GetProperty("lines").EnumerateArray().ToList();
        DateOnly Due(JsonElement x) => DateOnly.Parse(x.GetProperty("dueDate").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
        foreach (var g in lines.GroupBy(x => new DateOnly(Due(x).Year, Due(x).Month, 1)))
        {
            var row = Assert.Single(forecastMonths.Where(x => DateOnly.Parse(x.GetProperty("month").GetString()!,
                System.Globalization.CultureInfo.InvariantCulture) == g.Key));
            Assert.Equal(g.Sum(x => x.GetProperty("net").GetDecimal()), row.GetProperty("netDue").GetDecimal());
            Assert.Equal(g.Where(x => Due(x) <= asOf).Sum(x => x.GetProperty("remaining").GetDecimal()),
                row.GetProperty("dueRemaining").GetDecimal());
            Assert.Equal(g.Where(x => Due(x) > asOf).Sum(x => x.GetProperty("remaining").GetDecimal()),
                row.GetProperty("futureRemaining").GetDecimal());
        }
        Assert.Equal(paid.GetProperty("balance").GetDecimal(),
            forecastMonths.Sum(x => x.GetProperty("dueRemaining").GetDecimal() + x.GetProperty("futureRemaining").GetDecimal()));
        Assert.Equal(65000m, dashboard.GetProperty("collectedTotal").GetDecimal());

        await admin.Post("/api/utilisateurs", new { userName = "pilotage", displayName = "Direction", role = "Promoteur", password = "Provisoire1" }).Ok();
        var promoter = await app.FirstLogin("pilotage", "Provisoire1", "Pilotage2026!");
        var aggregate = await promoter.GetAsync("/api/pilotage/synthese" + query).Ok();
        Assert.Equal(forecast.GetRawText(), aggregate.GetProperty("receivableForecast").GetRawText());
        Assert.DoesNotContain("MAKAYA", aggregate.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("0812345678", aggregate.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Fondation de test", aggregate.GetRawText(), StringComparison.OrdinalIgnoreCase);

        using var end = await admin.Post($"{path}/{sponsorId}/fin", new { reason = "Fin de convention" });
        Assert.True(end.IsSuccessStatusCode, await end.Content.ReadAsStringAsync());
        var ended = await Account(admin, enrollmentId);
        Assert.Equal(65000m, ended.GetProperty("totalPaid").GetDecimal());
        Assert.Equal(0m, Months(ended)[0].GetProperty("remaining").GetDecimal());
        Assert.Equal(0m, Months(ended)[1].GetProperty("remaining").GetDecimal());
        // Les échéances postérieures non soldées reprennent le plein tarif ; aucune remise fictive.
        var future = Months(ended).Where(l => DateOnly.Parse(l.GetProperty("dueDate").GetString()!,
            System.Globalization.CultureInfo.InvariantCulture) > DateOnly.FromDateTime(DateTime.Today)
            && l.GetProperty("paid").GetDecimal() == 0m).ToList();
        Assert.All(future, line =>
        {
            Assert.Equal(0m, line.GetProperty("covered").GetDecimal());
            Assert.Equal(55000m, line.GetProperty("remaining").GetDecimal());
        });
    }
}
