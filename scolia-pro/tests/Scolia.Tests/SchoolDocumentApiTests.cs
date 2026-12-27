using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scolia.Infrastructure.Persistence;

namespace Scolia.Tests;

public sealed class SchoolDocumentApiTests : IDisposable
{
    private readonly ScoliaApp app = new();
    public void Dispose() => app.Dispose();

    [Fact]
    public async Task Official_attestation_is_issued_with_opaque_verification_and_role_boundary()
    {
        var admin = await app.InstalledAdmin();
        var promotion = await admin.Post("/api/etablissement/promotions", new
        {
            code = "INF1", name = "Première infirmerie", level = 1, isActive = true,
            monthlyFee = 55000m, oneTimeFees = Array.Empty<object>()
        }).Ok();
        var student = await admin.Post("/api/apprenants", new
        {
            identity = new { lastName = "MODELE", middleName = "FICTIF", firstName = "Alice", gender = "F", birthDate = new DateOnly(2007, 3, 14), birthPlace = "Lubumbashi", guardianPhone = "0812345678" },
            promotionId = promotion.GetProperty("id").GetString(), confirmDuplicate = false,
        }).Ok();
        var id = student.GetProperty("enrollments").EnumerateArray().Single().GetProperty("id").GetString();
        var response = await admin.PostAsync($"/api/inscriptions/{id}/documents/attestation", JsonContent.Create(new { signatory = "direction", purpose = "bourse" }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
        var pdf = await response.Content.ReadAsByteArrayAsync();
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(pdf.Take(4).ToArray()));
        var token = Assert.Single(response.Headers.GetValues("X-Scolia-Document-Reference"));
        Assert.Equal(32, token.Length);

        var anonymous = app.Client();
        var verified = await anonymous.GetAsync($"/api/verifier-document/{token}").Ok();
        Assert.True(verified.GetProperty("found").GetBoolean());
        Assert.Equal("Attestation d'inscription", verified.GetProperty("type").GetString());
        Assert.DoesNotContain("MODELE", verified.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(id!, verified.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.False((await anonymous.GetAsync("/api/verifier-document/AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA").Ok()).GetProperty("found").GetBoolean());
        Assert.False((await anonymous.GetAsync("/api/verifier-document/INVALID").Ok()).GetProperty("found").GetBoolean());

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
            var entry = await db.AuditEntries.SingleAsync(a => a.Action == "document.inscription.emis");
            Assert.Equal(64, entry.EntityId!.Length);
            Assert.NotEqual(token, entry.EntityId);
            Assert.DoesNotContain(token, entry.Summary + entry.Data);
            Assert.Contains("Direction", entry.Data ?? string.Empty);
            Assert.Contains("bourse", entry.Data ?? string.Empty);
        }

        await admin.Post("/api/utilisateurs", new { userName = "testcomptable", displayName = "Comptable fictif", role = "Comptabilite", password = "Provisoire1" }).Ok();
        var accountant = await app.FirstLogin("testcomptable", "Provisoire1", "Compta2026!");
        Assert.Equal(HttpStatusCode.Forbidden,
            (await accountant.PostAsync($"/api/inscriptions/{id}/documents/certificat", JsonContent.Create(new { }))).StatusCode);
        var invalid = await admin.PostAsync($"/api/inscriptions/{id}/documents/certificat", JsonContent.Create(new { signatory = "Ministre", purpose = "bourse" }));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var certificate = await admin.PostAsync($"/api/inscriptions/{id}/documents/certificat", JsonContent.Create(new { }));
        Assert.Equal(HttpStatusCode.OK, certificate.StatusCode);
        var certificateToken = Assert.Single(certificate.Headers.GetValues("X-Scolia-Document-Reference"));
        Assert.NotEqual(token, certificateToken);
        Assert.Equal("Certificat de scolarité",
            (await anonymous.GetAsync($"/api/verifier-document/{certificateToken}").Ok()).GetProperty("type").GetString());
    }
}
