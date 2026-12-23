using System.Net;
using System.Text.Json;

namespace Scolia.Tests;

public sealed class ExpenseBudgetApiTests
{
    private static JsonElement Line(JsonElement report, string name) =>
        report.GetProperty("lines").EnumerateArray().Single(x => x.GetProperty("category").GetString() == name);

    [Fact]
    public async Task Annual_budget_tracks_valid_expenses_and_protects_stale_or_wrong_year_updates()
    {
        using var app = new ScoliaApp();
        using var admin = await app.InstalledAdmin();
        var report = await admin.GetAsync("/api/depenses/budgets").Ok();
        var year = report.GetProperty("academicYearId").GetGuid();
        Assert.Equal(JsonValueKind.Null, Line(report, "Fournitures").GetProperty("budget").ValueKind);
        var first = await admin.Put("/api/depenses/budgets", new { academicYearId = year, category = "Fournitures",
            amount = 10000m, expectedVersion = (long?)null, reason = "Budget annuel approuvé" }).Ok();
        Assert.Equal(10000m, Line(first, "Fournitures").GetProperty("budget").GetDecimal());
        var version = Line(first, "Fournitures").GetProperty("version").GetInt64();
        var expense = await admin.Post("/api/depenses", new { category = "fournitures", beneficiary = "Librairie", description = "Papier",
            amount = 12000m, method = "MobileMoney" }).Ok();
        var expenseId = expense.GetProperty("id").GetGuid();
        var spent = Line(await admin.GetAsync("/api/depenses/budgets").Ok(), "Fournitures");
        Assert.Equal(12000m, spent.GetProperty("actual").GetDecimal());
        Assert.Equal(-2000m, spent.GetProperty("remaining").GetDecimal());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Put("/api/depenses/budgets", new { academicYearId = Guid.NewGuid(),
            category = "Fournitures", amount = 1m, expectedVersion = version, reason = "Année incorrecte" }).Fail()).Status);
        await admin.Put("/api/depenses/budgets", new { academicYearId = year, category = "FOURNITURES",
            amount = 0m, expectedVersion = version, reason = "Révision du budget" }).Ok();
        Assert.Equal(HttpStatusCode.Conflict, (await admin.Put("/api/depenses/budgets", new { academicYearId = year,
            category = "Fournitures", amount = 15000m, expectedVersion = version, reason = "Ancien formulaire" }).Fail()).Status);
        await admin.Post($"/api/depenses/{expenseId}/annulation", new { reason = "Erreur du fournisseur" }).Ok();
        var cancelled = Line(await admin.GetAsync("/api/depenses/budgets").Ok(), "Fournitures");
        Assert.Equal(0m, cancelled.GetProperty("actual").GetDecimal());
        Assert.Equal(0m, cancelled.GetProperty("budget").GetDecimal());
        var journal = (await admin.GetAsync("/api/audit?q=depense.budget.defini").Ok()).GetProperty("items").EnumerateArray();
        Assert.Contains(journal, e => (e.GetProperty("summary").GetString() ?? "").Contains("Révision du budget"));
    }

    [Fact]
    public async Task Promoter_cannot_access_detailed_expense_budget()
    {
        using var app = new ScoliaApp();
        using var admin = await app.InstalledAdmin();
        await admin.Post("/api/utilisateurs", new { userName = "promoteur", displayName = "Promoteur", role = "Promoteur", password = "Provisoire1" }).Ok();
        using var promoter = await app.FirstLogin("promoteur", "Provisoire1", "MonCode2026!");
        Assert.Equal(HttpStatusCode.Forbidden, (await promoter.GetAsync("/api/depenses/budgets")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await promoter.Put("/api/depenses/budgets", new
        { academicYearId = Guid.NewGuid(), category = "Fournitures", amount = 1m, reason = "Interdit" }).Fail()).Status);
    }
}
