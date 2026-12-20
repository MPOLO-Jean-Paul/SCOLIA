using System.Globalization;
using System.Net;
using System.Text.Json;
using ClosedXML.Excel;

namespace Scolia.Tests;

public sealed class StudentRegistryTests
{
    private const string RegistryUrl = "/api/apprenants/registre.xlsx";

    [Fact]
    public async Task Enrollment_month_and_excel_round_trip_preserve_order_promotion_and_identity()
    {
        using var source = new ScoliaApp();
        using var admin = await source.InstalledAdmin();
        var first = await PromotionAsync(admin, "REG1");
        var second = await PromotionAsync(admin, "REG2");
        var today = DateOnly.FromDateTime(DateTime.Today);
        var month = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
        await Enroll(admin, first, "Horsmois", month.AddDays(-1));
        await Enroll(admin, first, "Zulu", month);
        await Enroll(admin, first, "Totalis", month.AddDays(1));
        await Enroll(admin, second, "Beta", month);
        await Enroll(admin, second, "Moissuivant", month.AddMonths(1));

        var filter = "inscritMois=" + month.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var page = await admin.GetAsync($"/api/apprenants?{filter}&taille=1&effectifs=true").Ok();
        Assert.Equal(3, page.GetProperty("total").GetInt32());
        Assert.Equal(new[] { ("REG1", 2), ("REG2", 1) }, page.GetProperty("promotionCounts").EnumerateArray()
            .Select(row => (row.GetProperty("code").GetString()!, row.GetProperty("count").GetInt32())));
        Assert.Equal("ZULU", page.GetProperty("items")[0].GetProperty("lastName").GetString());
        var onePromotion = await admin.GetAsync($"/api/apprenants?{filter}&promotionId={second}&effectifs=true").Ok();
        Assert.Equal("BETA", Assert.Single(onePromotion.GetProperty("items").EnumerateArray()).GetProperty("lastName").GetString());
        var count = Assert.Single(onePromotion.GetProperty("promotionCounts").EnumerateArray());
        Assert.Equal("REG2", count.GetProperty("code").GetString());
        Assert.Equal(1, count.GetProperty("count").GetInt32());
        var (badMonth, _) = await admin.GetAsync("/api/apprenants?inscritMois=2025-09-02").Fail();
        Assert.Equal(HttpStatusCode.BadRequest, badMonth);

        using var anonymous = source.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(RegistryUrl).Fail()).Status);
        var one = await admin.GetByteArrayAsync($"{RegistryUrl}?{filter}&promotionId={second}");
        using var oneBook = new XLWorkbook(new MemoryStream(one));
        Assert.Equal("BETA", oneBook.Worksheet("APPRENANTS").Cell("B5").GetString());
        Assert.Null(oneBook.Worksheet("APPRENANTS").Row(6).FirstCellUsed());
        var full = await admin.GetByteArrayAsync(RegistryUrl);
        using var fullBook = new XLWorkbook(new MemoryStream(full));
        Assert.Equal(9, fullBook.Worksheet("APPRENANTS").LastRowUsed()!.RowNumber());

        using var exported = await admin.GetAsync($"{RegistryUrl}?{filter}");
        exported.EnsureSuccessStatusCode();
        Assert.True(exported.Headers.CacheControl?.NoStore);
        var bytes = await exported.Content.ReadAsByteArrayAsync();
        using var book = new XLWorkbook(new MemoryStream(bytes));
        var given = book.Worksheet("APPRENANTS");
        Assert.Equal(["ZULU", "TOTALIS", "BETA"], Enumerable.Range(5, 3).Select(row => given.Cell(row, 2).GetString()));
        Assert.Equal(["REG1", "REG1", "REG2"], Enumerable.Range(5, 3).Select(row => given.Cell(row, 8).GetString()));
        Assert.Equal("0812345678", given.Cell("J5").GetString());
        Assert.Equal("000123", given.Cell("Q5").GetString());

        using var target = new ScoliaApp();
        using var importer = await target.InstalledAdmin();
        var preview = await Import(importer, bytes, apply: false);
        Assert.False(preview.GetProperty("applied").GetBoolean());
        Assert.Empty(preview.GetProperty("errors").EnumerateArray());
        Assert.Equal(3, preview.GetProperty("students").GetInt32());
        var empty = await importer.GetAsync("/api/apprenants").Ok();
        Assert.Equal(0, empty.GetProperty("total").GetInt32());

        book.Worksheet("NOTICE").Cell("B2").Value = "1990-1991";
        using var wrongYear = new MemoryStream();
        book.SaveAs(wrongYear);
        var refused = await Import(importer, wrongYear.ToArray(), apply: true);
        Assert.False(refused.GetProperty("applied").GetBoolean());
        Assert.NotEmpty(refused.GetProperty("errors").EnumerateArray());

        var applied = await Import(importer, bytes, apply: true);
        Assert.True(applied.GetProperty("applied").GetBoolean());
        Assert.Equal(3, applied.GetProperty("students").GetInt32());
        Assert.Equal(0, (await Import(importer, bytes, apply: true)).GetProperty("students").GetInt32());

        var restored = await importer.GetByteArrayAsync($"{RegistryUrl}?{filter}");
        using var restoredBook = new XLWorkbook(new MemoryStream(restored));
        var restoredRows = restoredBook.Worksheet("APPRENANTS");
        for (var row = 5; row < 8; row++)
            Assert.Equal(Enumerable.Range(1, 24).Select(column => given.Cell(row, column).GetString()),
                Enumerable.Range(1, 24).Select(column => restoredRows.Cell(row, column).GetString()));
    }

    private static async Task<string> PromotionAsync(HttpClient admin, string code)
    {
        var promotion = await admin.Post("/api/etablissement/promotions", new
        {
            code, name = code, level = 1, isActive = true, monthlyFee = 50000m, oneTimeFees = Array.Empty<object>(),
        }).Ok();
        return promotion.GetProperty("id").GetString()!;
    }

    private static async Task Enroll(HttpClient admin, string promotionId, string lastName, DateOnly enrolledOn)
    {
        await admin.Post("/api/apprenants", new
        {
            identity = new
            {
                lastName, middleName = "Test", firstName = "Grâce", gender = "F",
                birthDate = new DateOnly(2007, 3, 14), birthPlace = "Kinshasa",
                guardianPhone = "0812345678", guardianName = "Parent", guardianRelation = "Mère",
                nationality = "Congolaise", permanentNumber = "000123", notes = "Dossier fictif",
            },
            promotionId, enrolledOn, confirmDuplicate = false,
        }).Ok();
    }

    private static async Task<JsonElement> Import(HttpClient admin, byte[] bytes, bool apply)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(bytes), "fichiers", "registre.xlsx");
        return await admin.PostAsync($"/api/import/scolia?appliquer={apply}", form).Ok();
    }
}
