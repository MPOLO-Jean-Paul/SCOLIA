using System.Net;

namespace Scolia.Tests;

public sealed class ParentPortalApiTests : IDisposable
{
    private readonly ScoliaApp app = new();
    public void Dispose() => app.Dispose();

    [Fact]
    public async Task Parent_only_sees_verified_child_and_revocation_invalidates_session()
    {
        var admin = await app.InstalledAdmin();
        var promotionId = (await admin.Post("/api/etablissement/promotions", new
        {
            code = "INF1", name = "Première", level = 1, isActive = true, monthlyFee = 55000m, oneTimeFees = Array.Empty<object>(),
        }).Ok()).GetProperty("id").GetGuid();
        async Task<Guid> Add(string name) => (await admin.Post("/api/apprenants", new
        {
            identity = new { lastName = name, middleName = "TEST", firstName = "Jean", birthPlace = "Lubumbashi",
                birthDate = new DateOnly(2010, 3, 14), gender = "M", guardianPhone = "0812345678" },
            promotionId, confirmDuplicate = true,
        }).Ok()).GetProperty("id").GetGuid();
        var child = await Add("MUKENDI");
        var other = await Add("KASONGO");
        var endpoint = $"/api/comptes-parents/{child}";
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Post(endpoint, new { guardianName = "Responsable test", authorityVerified = false, verificationReason = "non vérifié" }).Fail()).Status);
        var access = await admin.Post(endpoint, new { guardianName = "Responsable test", authorityVerified = true, verificationReason = "Autorisation contrôlée sur dossier" }).Ok();
        var name = access.GetProperty("userName").GetString()!;
        var code = access.GetProperty("provisionalCode").GetString()!;
        var id = access.GetProperty("userId").GetGuid();
        Assert.DoesNotContain(code, (await admin.GetAsync(endpoint).Ok()).GetRawText(), StringComparison.Ordinal);
        var provisional = await app.Login(name, code);
        Assert.Equal(HttpStatusCode.Forbidden, (await provisional.GetAsync("/api/parent/mon-enfant").Fail()).Status);
        var parent = await app.FirstLogin(name, code, "Parent2026!");
        var summary = await parent.GetAsync("/api/parent/mon-enfant").Ok();
        Assert.Contains("MUKENDI", summary.GetProperty("fullName").GetString()!, StringComparison.Ordinal);
        Assert.DoesNotContain("KASONGO", summary.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(other.ToString(), summary.GetRawText(), StringComparison.Ordinal);
        Assert.Empty(summary.GetProperty("results").EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await parent.GetAsync($"/api/apprenants/{other}").Fail()).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await parent.GetAsync(endpoint).Fail()).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await parent.Post(endpoint, new { guardianName = "Autre", authorityVerified = true, verificationReason = "Motif test" }).Fail()).Status);
        await admin.Post($"{endpoint}/{id}/revoquer", new { reason = "Fin de l'autorisation" }).Ok();
        Assert.True((await parent.GetAsync("/api/parent/mon-enfant").Fail()).Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
    }
}
