using System.Globalization;
using System.Net;
using System.Text.Json;
using ClosedXML.Excel;

namespace Scolia.Tests;

public sealed class StudentRegistryTests
{
    private const string RegistryUrl = "/api/apprenants/registre.xlsx";

    [Fact]
    public async Task Financial_registry_roundtrip_preserves_category_schedule_and_repeated_rows()
    {
        using var source = new ScoliaApp();
        using var admin = await source.InstalledAdmin();
        await PromotionAsync(admin, "REG1");
        await admin.Post("/api/etablissement/categories-frais", new
            { name = "Transport", amount = 100m, frequency = "Monthly", applyToPromotions = true }).Ok();
        await admin.Post("/api/etablissement/categories-frais", new
            { name = "Ateliers", amount = 250m, frequency = "Fixed", installmentCount = 3, applyToPromotions = true }).Ok();
        var bytes = await admin.GetByteArrayAsync(RegistryUrl + "?version=2");
        using var before = new XLWorkbook(new MemoryStream(bytes));

        using var target = new ScoliaApp();
        using var importer = await target.InstalledAdmin();
        var first = await Import(importer, bytes, apply: true);
        Assert.True(first.GetProperty("applied").GetBoolean(), first.ToString());
        var second = await Import(importer, bytes, apply: true);
        Assert.True(second.GetProperty("applied").GetBoolean(), second.ToString());
        using var after = new XLWorkbook(new MemoryStream(await importer.GetByteArrayAsync(RegistryUrl + "?version=2")));
        Assert.Contains("Monthly", ColumnValues(after, "CATEGORIES", 6));
        Assert.Contains("3", ColumnValues(after, "CATEGORIES", 7));
        Assert.Equal(ColumnValues(before, "FRAIS", 6), ColumnValues(after, "FRAIS", 6));
        Assert.Equal(ColumnValues(before, "FRAIS", 8), ColumnValues(after, "FRAIS", 8));
    }

    [Fact]
    public async Task Financial_export_keeps_its_sheets_when_empty_and_requires_receipt_permission()
    {
        using var app = new ScoliaApp();
        using var admin = await app.InstalledAdmin();
        using var empty = new XLWorkbook(new MemoryStream(await admin.GetByteArrayAsync(RegistryUrl + "?version=2")));
        Assert.Equal("SCOLIA REGISTRE 2", empty.Worksheet("NOTICE").Cell("A1").GetString());
        Assert.Equal("N° reçu", empty.Worksheet("PAIEMENTS").Cell("B4").GetString());
        Assert.Equal("Montant affecté", empty.Worksheet("AFFECTATIONS").Cell("C4").GetString());
        Assert.Null(empty.Worksheet("PAIEMENTS").Row(5).FirstCellUsed());

        await admin.Post("/api/utilisateurs", new
        {
            userName = "compta-registre", displayName = "Comptable de recette", role = "Comptabilite", password = "Provisoire1",
        }).Ok();
        await admin.Put("/api/organisation/gestion", new { mode = "Separee", currentPassword = "Scolia2026!" }).Ok();
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(RegistryUrl + "?version=2").Fail()).Status);
        using var directory = new XLWorkbook(new MemoryStream(await admin.GetByteArrayAsync(RegistryUrl + "?version=1")));
        Assert.Equal("SCOLIA REGISTRE 1", directory.Worksheet("NOTICE").Cell("A1").GetString());
        Assert.False(directory.TryGetWorksheet("PAIEMENTS", out _));
    }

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

    [Fact]
    public async Task Excel_round_trip_keeps_original_receipts_allocations_and_cancellations()
    {
        using var source = new ScoliaApp();
        using var admin = await source.InstalledAdmin();
        var included = await PromotionAsync(admin, "FIN1");
        var omitted = await PromotionAsync(admin, "FIN2");
        var today = DateOnly.FromDateTime(DateTime.Today);
        var enrollment = await Enroll(admin, included, "Dupont", today);
        var other = await Enroll(admin, omitted, "Martin", today);
        var fees = (await admin.OpenMonths(enrollment, 3)).Ids;
        var otherFee = (await admin.OpenMonths(other, 1)).Ids[0];
        var valid = await admin.Post("/api/paiements", new
        {
            enrollmentId = enrollment, amount = 50010m, feeItemIds = new[] { fees[1], fees[0] },
            method = "MobileMoney", reference = "TEST-001", payerName = "Parent fictif", note = "Au centime près",
        }).Ok();
        var canceled = await admin.Post("/api/paiements", new
        {
            enrollmentId = enrollment, amount = 125m, feeItemIds = new[] { fees[2] }, method = "Especes",
        }).Ok();
        var canceledId = canceled.GetProperty("id").GetString();
        await admin.Post($"/api/paiements/{canceledId}/annulation", new { reason = "Reçu de recette annulé" }).Ok();
        await admin.Post("/api/paiements", new
        {
            enrollmentId = other, amount = 65m, feeItemIds = new[] { otherFee }, method = "Especes",
        }).Ok();

        var annual = await admin.GetByteArrayAsync(RegistryUrl + "?version=2");
        using (var complete = new XLWorkbook(new MemoryStream(annual)))
        using (var annualTarget = new ScoliaApp())
        using (var annualAdmin = await annualTarget.InstalledAdmin())
        {
            Assert.Contains("FIN1", ColumnValues(complete, "PROMOTIONS", 1));
            Assert.Contains("FIN2", ColumnValues(complete, "PROMOTIONS", 1));
            Assert.Equal(new[] { "DUPONT", "MARTIN" }, ColumnValues(complete, "APPRENANTS", 2));
            Assert.Equal("3", complete.Worksheet("NOTICE").Cell("B15").GetString());
            Assert.Equal("4", complete.Worksheet("NOTICE").Cell("B16").GetString());

            // Removing a whole receipt and its allocations leaves every remaining sum balanced.
            using var truncated = new XLWorkbook(new MemoryStream(annual));
            foreach (var sheet in new[] { "PAIEMENTS", "AFFECTATIONS" })
                foreach (var row in truncated.Worksheet(sheet).RowsUsed().Where(r => r.Cell(1).GetString() == canceledId).ToList())
                    row.Clear(XLClearOptions.Contents);
            using var buffer = new MemoryStream();
            truncated.SaveAs(buffer);
            var rejected = await Import(annualAdmin, buffer.ToArray(), apply: true);
            Assert.False(rejected.GetProperty("applied").GetBoolean());
            Assert.Contains("PAIEMENTS", rejected.GetProperty("errors").ToString(), StringComparison.Ordinal);
            Assert.Equal(0, (await annualAdmin.GetAsync("/api/apprenants").Ok()).GetProperty("total").GetInt32());

            var result = await Import(annualAdmin, annual, apply: true);
            Assert.True(result.GetProperty("applied").GetBoolean(), result.ToString());
            Assert.Equal(3, result.GetProperty("receipts").GetInt32());
            Assert.Equal(4, result.GetProperty("allocations").GetInt32());
            using var reexport = new XLWorkbook(new MemoryStream(await annualAdmin.GetByteArrayAsync(RegistryUrl + "?version=2")));
            for (var column = 1; column <= 24; column++)
                Assert.Equal(ColumnValues(complete, "APPRENANTS", column), ColumnValues(reexport, "APPRENANTS", column));
            for (var column = 1; column <= 16; column++)
                Assert.Equal(ColumnValues(complete, "PAIEMENTS", column), ColumnValues(reexport, "PAIEMENTS", column));
            Assert.Equal(AllocationDetails(complete), AllocationDetails(reexport));
        }

        var bytes = await admin.GetByteArrayAsync($"{RegistryUrl}?version=2&promotionId={included}");
        using var book = new XLWorkbook(new MemoryStream(bytes));
        Assert.Equal("SCOLIA REGISTRE 2", book.Worksheet("NOTICE").Cell("A1").GetString());
        Assert.Equal("DUPONT", book.Worksheet("APPRENANTS").Cell("B5").GetString());
        Assert.Equal(6, book.Worksheet("PAIEMENTS").LastRowUsed()!.RowNumber());
        Assert.Equal(7, book.Worksheet("AFFECTATIONS").LastRowUsed()!.RowNumber());
        Assert.Equal(new[] { "10", "125", "50000" }, ColumnValues(book, "AFFECTATIONS", 3).Order(StringComparer.Ordinal));

        using var target = new ScoliaApp();
        using var importer = await target.InstalledAdmin();
        var preview = await Import(importer, bytes, apply: false);
        Assert.Empty(preview.GetProperty("errors").EnumerateArray());
        Assert.Equal(2, preview.GetProperty("receipts").GetInt32());
        Assert.Equal(3, preview.GetProperty("allocations").GetInt32());
        Assert.Equal(0, (await importer.GetAsync("/api/apprenants").Ok()).GetProperty("total").GetInt32());

        var paidSheet = book.Worksheet("AFFECTATIONS");
        var amount = paidSheet.Cell("C5").GetString();
        paidSheet.Cell("C5").Value = "1";
        using var tampered = new MemoryStream();
        book.SaveAs(tampered);
        var error = await Import(importer, tampered.ToArray(), apply: true);
        Assert.False(error.GetProperty("applied").GetBoolean());
        Assert.NotEmpty(error.GetProperty("errors").EnumerateArray());
        Assert.Equal(0, (await importer.GetAsync("/api/apprenants").Ok()).GetProperty("total").GetInt32());
        Assert.Equal(0, (await importer.GetAsync("/api/paiements").Ok()).GetProperty("total").GetInt32());
        paidSheet.Cell("C5").Value = amount;

        book.Worksheet("NOTICE").Cell("A1").Value = "SCOLIA REGISTRE 1";
        using var wrongFormat = new MemoryStream();
        book.SaveAs(wrongFormat);
        var formatError = await Import(importer, wrongFormat.ToArray(), apply: true);
        Assert.False(formatError.GetProperty("applied").GetBoolean());
        Assert.NotEmpty(formatError.GetProperty("errors").EnumerateArray());
        book.Worksheet("NOTICE").Cell("A1").Value = "SCOLIA REGISTRE 2";

        var imported = await Import(importer, bytes, apply: true);
        Assert.True(imported.GetProperty("applied").GetBoolean(), imported.ToString());
        Assert.Equal(2, imported.GetProperty("receipts").GetInt32());
        var repeat = await Import(importer, bytes, apply: true);
        Assert.True(repeat.GetProperty("applied").GetBoolean(), repeat.ToString());
        Assert.Equal(0, repeat.GetProperty("receipts").GetInt32());

        using var restored = new XLWorkbook(new MemoryStream(await importer.GetByteArrayAsync(RegistryUrl + "?version=2")));
        for (var column = 1; column <= 16; column++)
            Assert.Equal(ColumnValues(book, "PAIEMENTS", column), ColumnValues(restored, "PAIEMENTS", column));
        var validId = valid.GetProperty("id").GetString();
        var receipt = await importer.GetAsync($"/api/paiements/{validId}").Ok();
        var restoredStudent = await importer.GetAsync($"/api/apprenants/{receipt.GetProperty("studentId").GetString()}").Ok();
        var restoredEnrollment = restoredStudent.GetProperty("enrollments")[0].GetProperty("id").GetString()!;
        var account = await importer.GetAsync($"/api/inscriptions/{restoredEnrollment}/compte").Ok();
        Assert.Equal(50010m, account.GetProperty("totalPaid").GetDecimal());
        var restoredFee = (await importer.OpenMonths(restoredEnrollment, 1)).Ids[0];
        var next = await importer.Post("/api/paiements", new
        {
            enrollmentId = restoredEnrollment, amount = 10m, feeItemIds = new[] { restoredFee }, method = "Especes",
        }).Ok();
        Assert.EndsWith("-000003", next.GetProperty("number").GetString());
    }

    private static string[] AllocationDetails(XLWorkbook book)
    {
        // The destination generates new fee IDs. Compare the actual fee behind each ID.
        var fees = book.Worksheet("FRAIS").RowsUsed().Where(r => r.RowNumber() >= 5)
            .ToDictionary(r => r.Cell(1).GetString(), r => string.Join("|", Enumerable.Range(2, 8).Select(i => r.Cell(i).GetString())));
        return book.Worksheet("AFFECTATIONS").RowsUsed().Where(r => r.RowNumber() >= 5)
            .Select(r => string.Join("|", r.Cell(1).GetString(), fees[r.Cell(2).GetString()], r.Cell(3).GetString()))
            .Order(StringComparer.Ordinal).ToArray();
    }

    private static string[] ColumnValues(XLWorkbook book, string sheet, int column) =>
        book.Worksheet(sheet).RowsUsed().Where(row => row.RowNumber() >= 5).Select(row => row.Cell(column).GetString()).ToArray();

    private static async Task<string> PromotionAsync(HttpClient admin, string code)
    {
        var promotion = await admin.Post("/api/etablissement/promotions", new
        {
            code, name = code, level = 1, isActive = true, monthlyFee = 50000m, oneTimeFees = Array.Empty<object>(),
        }).Ok();
        return promotion.GetProperty("id").GetString()!;
    }

    private static async Task<string> Enroll(HttpClient admin, string promotionId, string lastName, DateOnly enrolledOn)
    {
        var result = await admin.Post("/api/apprenants", new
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
        return result.GetProperty("enrollments")[0].GetProperty("id").GetString()!;
    }

    private static async Task<JsonElement> Import(HttpClient admin, byte[] bytes, bool apply)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(bytes), "fichiers", "registre.xlsx");
        return await admin.PostAsync($"/api/import/scolia?appliquer={apply}", form).Ok();
    }
}
