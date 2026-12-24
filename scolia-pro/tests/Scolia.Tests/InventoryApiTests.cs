using System.Net;

namespace Scolia.Tests;

public sealed class InventoryApiTests
{
    [Fact]
    public async Task Material_stock_is_audited_and_replays_never_duplicate_movements()
    {
        using var app = new ScoliaApp();
        using var admin = await app.InstalledAdmin();
        var date = (await admin.GetAsync("/api/depenses/inventaire").Ok()).GetProperty("today").GetString();
        var id = Guid.NewGuid();
        var item = new { requestId = id, code = "PAP-001", name = "Papier A4", unit = "paquet" };
        await admin.Post("/api/depenses/inventaire", item).Ok();
        await admin.Post("/api/depenses/inventaire", item).Ok();
        Assert.Equal(HttpStatusCode.Conflict, (await admin.Post("/api/depenses/inventaire",
            new { requestId = Guid.NewGuid(), code = "pap-001", name = "Autre", unit = "pièce" }).Fail()).Status);
        var path = $"/api/depenses/inventaire/{id}/mouvements";
        var request = Guid.NewGuid();
        var entry = new { requestId = request, date, kind = "Entree", delta = 10, reason = "Réception papier" };
        Assert.Equal(10, (await admin.Post(path, entry).Ok()).GetProperty("balanceAfter").GetInt32());
        Assert.Equal(10, (await admin.Post(path, entry).Ok()).GetProperty("balanceAfter").GetInt32());
        Assert.Equal(HttpStatusCode.Conflict, (await admin.Post(path, new { requestId = request, date, kind = "Entree", delta = 9, reason = "Réception papier" }).Fail()).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Post(path, new { requestId = Guid.NewGuid(), date, kind = "Sortie", delta = -11, reason = "Sortie consommables" }).Fail()).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Post(path, new { requestId = Guid.NewGuid(), date = "2000-01-01", kind = "Entree", delta = 1, reason = "Date incorrecte" }).Fail()).Status);
        await admin.Post(path, new { requestId = Guid.NewGuid(), date, kind = "Sortie", delta = -2, reason = "Usage secrétariat" }).Ok();
        await admin.Post(path, new { requestId = Guid.NewGuid(), date, kind = "Correction", delta = 1, reason = "Comptage physique" }).Ok();
        var history = await admin.GetAsync(path).Ok();
        Assert.Equal(9, history.GetProperty("item").GetProperty("balance").GetInt32());
        Assert.Equal(3, history.GetProperty("movements").GetArrayLength());
        var rows = (await admin.GetAsync("/api/depenses/inventaire?q=PAP-001").Ok()).GetProperty("items");
        Assert.Equal(1, rows.GetArrayLength());
        Assert.Equal(9, rows[0].GetProperty("balance").GetInt32());
        var expenses = await admin.GetAsync("/api/depenses").Ok();
        Assert.Empty(expenses.GetProperty("items").EnumerateArray());
        Assert.NotEmpty((await admin.GetAsync("/api/audit?q=stock.mouvement").Ok()).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Promoter_cannot_read_or_modify_stock()
    {
        using var app = new ScoliaApp();
        using var admin = await app.InstalledAdmin();
        await admin.Post("/api/utilisateurs", new { userName = "promoteur", displayName = "Promoteur", role = "Promoteur", password = "Provisoire1" }).Ok();
        using var promoter = await app.FirstLogin("promoteur", "Provisoire1", "MonCode2026!");
        Assert.Equal(HttpStatusCode.Forbidden, (await promoter.GetAsync("/api/depenses/inventaire")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await promoter.Post("/api/depenses/inventaire",
            new { requestId = Guid.NewGuid(), code = "A", name = "Article", unit = "pièce" }).Fail()).Status);
    }
}
