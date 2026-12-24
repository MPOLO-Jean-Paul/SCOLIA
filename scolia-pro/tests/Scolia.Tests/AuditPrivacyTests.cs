using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Scolia.Application.Abstractions;
using Scolia.Infrastructure.Persistence;

namespace Scolia.Tests;

public sealed class AuditPrivacyTests
{
    [Fact]
    public async Task Journal_ne_permet_pas_de_modifier_ou_supprimer_une_entree()
    {
        using var app = new ScoliaApp();
        using var admin = await app.InstalledAdmin();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
        var entry = await db.AuditEntries.FirstAsync();
        var original = entry.Summary;
        entry.Summary = "Altération interdite";
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        var stored = await db.AuditEntries.FirstAsync();
        Assert.Equal(original, stored.Summary);
        db.AuditEntries.Remove(stored);
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        Assert.True(await db.AuditEntries.AnyAsync());
        Assert.True((await admin.GetAsync("/api/audit/verification").Ok()).GetProperty("isIntact").GetBoolean());
    }

    [Fact]
    public async Task Journal_financier_is_restricted_and_csv_cells_are_neutralized()
    {
        using var app = new ScoliaApp();
        using var admin = await app.InstalledAdmin();
        await admin.Post("/api/utilisateurs", new { userName = "compta", displayName = "Comptable", role = "Comptabilite", password = "Provisoire1" }).Ok();
        using var accountant = await app.FirstLogin("compta", "Provisoire1", "MonCode2026!");
        using (var scope = app.Services.CreateScope())
        {
            var log = scope.ServiceProvider.GetRequiredService<IAuditLog>();
            var db = scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
            log.Record("deliberation.cote.anonyme", "Cours", "secret-grade", "Identité pédagogique synthétique");
            log.Record("apprenant.modifie", "Apprenant", "secret-dossier", "Dossier pédagogique synthétique");
            log.Record("paiement.encaisse", "Recu", "recu-test", "=2+2");
            await db.SaveChangesAsync();
        }
        var visible = await accountant.GetAsync("/api/audit").Ok();
        var rows = visible.GetProperty("items").EnumerateArray().ToList();
        Assert.Single(rows);
        Assert.Equal("paiement.encaisse", rows[0].GetProperty("action").GetString());
        Assert.Equal(0, (await accountant.GetAsync("/api/audit?q=secret-grade").Ok()).GetProperty("total").GetInt32());
        var csv = await accountant.GetStringAsync("/api/audit/export");
        Assert.Contains("\"'=2+2\"", csv);
        Assert.DoesNotContain("secret-grade", csv);
        Assert.DoesNotContain("secret-dossier", csv);
        Assert.Equal(HttpStatusCode.Forbidden, (await accountant.GetAsync("/api/audit/verification")).StatusCode);
        var complete = await admin.GetAsync("/api/audit?q=secret-grade").Ok();
        Assert.Single(complete.GetProperty("items").EnumerateArray());
        Assert.True((await admin.GetAsync("/api/audit/verification").Ok()).GetProperty("isIntact").GetBoolean());
    }
}
