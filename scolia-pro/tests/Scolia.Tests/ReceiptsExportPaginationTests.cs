using System.Net;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scolia.Application.Abstractions;
using Scolia.Domain.Finance;
using Scolia.Infrastructure.Persistence;

namespace Scolia.Tests;

/// <summary>Un export du journal doit inclure toutes les pages, pas seulement les 1 000 premières.</summary>
public sealed class ReceiptsExportPaginationTests : IDisposable
{
    private readonly ScoliaApp app = new();
    public void Dispose() => app.Dispose();

    [Fact]
    public async Task Excel_export_contains_every_receipt_beyond_one_thousand()
    {
        var admin = await app.InstalledAdmin();
        var promotion = await admin.Post("/api/etablissement/promotions", new
        {
            code = "INF1", name = "Première infirmière", level = 1,
            isActive = true, monthlyFee = 55000m, oneTimeFees = Array.Empty<object>()
        }).Ok();
        var student = await admin.Post("/api/apprenants", new
        {
            identity = new
            {
                lastName = "MUKENDI", middleName = "KABUYA", firstName = "Grace",
                gender = "F", birthDate = new DateOnly(2007, 3, 14),
                birthPlace = "Lubumbashi", guardianPhone = "0812345678"
            },
            promotionId = promotion.GetProperty("id").GetString()
        }).Ok();
        var studentId = Guid.Parse(student.GetProperty("id").GetString()!);
        var enrollmentId = Guid.Parse(student.GetProperty("enrollments")[0].GetProperty("id").GetString()!);

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
            var academicYearId = await db.Enrollments.AsNoTracking()
                .Where(e => e.Id == enrollmentId).Select(e => e.AcademicYearId).SingleAsync();
            for (var i = 0; i < 1001; i++)
            {
                db.Receipts.Add(new Receipt
                {
                    Number = $"TEST-EXPORT-{i + 1:000000}",
                    VerificationCode = Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(),
                    Date = DateOnly.FromDateTime(DateTime.Today),
                    StudentId = studentId,
                    EnrollmentId = enrollmentId,
                    AcademicYearId = academicYearId,
                    Amount = 1m,
                    Method = PaymentMethod.Especes
                });
            }
            // Les données fictives du test respectent le même garde-fou d'audit que la production.
            var audit = scope.ServiceProvider.GetRequiredService<IAuditLog>();
            audit.RecordAs("test-export", "TestSeed", "Receipt", null, "Insertion de 1001 reçus fictifs pour tester la pagination.");
            await db.SaveChangesAsync();
        }

        // L'API utilise le format xlsx ; tout autre format emprunte la branche PDF.
        using var response = await admin.GetAsync("/api/paiements/export?format=xlsx");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            response.Content.Headers.ContentType?.MediaType);
        using var workbook = new XLWorkbook(new MemoryStream(await response.Content.ReadAsByteArrayAsync()));
        var sheet = workbook.Worksheet(1);
        Assert.True(sheet.LastRowUsed()!.RowNumber() >= 1007,
            "L'export doit dépasser les 1 000 lignes et comprendre la ligne des totaux.");
        // Le journal est trié par date descendante, puis numéro de reçu décroissant.
        Assert.Equal("TEST-EXPORT-001001", sheet.Cell(6, 2).GetString());
        Assert.Equal("TEST-EXPORT-000001", sheet.Cell(1006, 2).GetString());
    }
    [Fact]
    public async Task Fee_scope_counts_only_matching_allocations_of_valid_receipts()
    {
        var admin = await app.InstalledAdmin();
        var promotion = await admin.Post("/api/etablissement/promotions", new
        {
            code = "INF1", name = "Première infirmière", level = 1,
            isActive = true, monthlyFee = 55000m, oneTimeFees = Array.Empty<object>()
        }).Ok();
        var category = await admin.Post("/api/etablissement/categories-frais", new
        {
            name = "Tenue scolaire", amount = 10000m, applyToPromotions = true,
        }).Ok();
        var categoryId = category.GetProperty("id").GetGuid();
        var student = await admin.Post("/api/apprenants", new
        {
            identity = new
            {
                lastName = "MUKENDI", middleName = "KABUYA", firstName = "Grace",
                gender = "F", birthDate = new DateOnly(2007, 3, 14),
                birthPlace = "Lubumbashi", guardianPhone = "0812345678"
            },
            promotionId = promotion.GetProperty("id").GetString()
        }).Ok();
        var studentId = student.GetProperty("id").GetGuid();
        var enrollmentId = student.GetProperty("enrollments")[0].GetProperty("id").GetGuid();
        var promotionId = promotion.GetProperty("id").GetGuid();

        await using (var dbScope = app.Services.CreateAsyncScope())
        {
            var db = dbScope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
            var yearId = await db.Enrollments.Where(e => e.Id == enrollmentId).Select(e => e.AcademicYearId).SingleAsync();
            var monthly = await db.FeeItems.Where(f => f.PromotionId == promotionId &&
                f.Kind == Scolia.Domain.School.FeeKind.Mensualite).OrderBy(f => f.Order).FirstAsync();
            var fixedFee = await db.FeeItems.SingleAsync(f => f.PromotionId == promotionId && f.CategoryId == categoryId);
            foreach (var (number, status) in new[] { ("TEST-MIXTE-1", OperationStatus.Valide), ("TEST-MIXTE-2", OperationStatus.Annule) })
            {
                var receipt = new Receipt
                {
                    Number = number, VerificationCode = Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(),
                    Date = DateOnly.FromDateTime(DateTime.Today), StudentId = studentId, EnrollmentId = enrollmentId,
                    AcademicYearId = yearId, Amount = 65000m, Method = PaymentMethod.Especes, Status = status
                };
                db.Receipts.Add(receipt);
                db.ReceiptAllocations.AddRange(new ReceiptAllocation { ReceiptId = receipt.Id, FeeItemId = monthly.Id, Amount = 55000m },
                    new ReceiptAllocation { ReceiptId = receipt.Id, FeeItemId = fixedFee.Id, Amount = 10000m });
            }
            dbScope.ServiceProvider.GetRequiredService<IAuditLog>().RecordAs("test", "TestSeed", "Receipt", null, "Reçus fictifs mixtes.");
            await db.SaveChangesAsync();
        }

        var fixedRows = await admin.GetAsync($"/api/paiements?feeScope={categoryId}&pageSize=1").Ok();
        Assert.Equal(categoryId.ToString(), fixedRows.GetProperty("receiptFeeScope").GetString());
        Assert.Equal(2, fixedRows.GetProperty("total").GetInt32());
        Assert.Equal(10000m, fixedRows.GetProperty("sum").GetDecimal());
        Assert.Equal(1, fixedRows.GetProperty("receiptPayerCount").GetInt32());
        Assert.Equal(10000m, fixedRows.GetProperty("items")[0].GetProperty("amount").GetDecimal());
        var monthlyRows = await admin.GetAsync("/api/paiements?feeScope=monthly").Ok();
        Assert.Equal(55000m, monthlyRows.GetProperty("sum").GetDecimal());
        var all = await admin.GetAsync("/api/paiements").Ok();
        Assert.Equal(65000m, all.GetProperty("sum").GetDecimal());
        using var export = await admin.GetAsync($"/api/paiements/export?feeScope={categoryId}&format=xlsx");
        export.EnsureSuccessStatusCode();
        using var workbook = new XLWorkbook(new MemoryStream(await export.Content.ReadAsByteArrayAsync()));
        Assert.Contains("Montant imputé", workbook.Worksheet(1).CellsUsed().Select(c => c.GetString()));
    }
    [Fact]
    public async Task Accountant_can_search_anonymous_code_and_transaction_reference_but_promoter_cannot()
    {
        var admin = await app.InstalledAdmin();
        var promotion = await admin.Post("/api/etablissement/promotions", new
        {
            code = "INF1", name = "Première infirmière", level = 1,
            isActive = true, monthlyFee = 55000m, oneTimeFees = Array.Empty<object>(),
        }).Ok();
        var promotionId = promotion.GetProperty("id").GetString();
        var student = await admin.Post("/api/apprenants", new
        {
            identity = new { lastName = "MUKENDI", middleName = "TEST", firstName = "Grâce",
                gender = "F", birthDate = new DateOnly(2007, 3, 14), birthPlace = "Lubumbashi", guardianPhone = "0812345678" },
            promotionId,
        }).Ok();
        var enrollmentId = student.GetProperty("enrollments")[0].GetProperty("id").GetString()!;
        await admin.Post("/api/deliberation/codes/attribution", new { promotionId }).Ok();
        var code = (await admin.GetAsync($"/api/deliberation/codes?promotionId={promotionId}").Ok())[0].GetProperty("code").GetString();
        var receipt = await admin.PayMonths(enrollmentId, method: "MobileMoney", reference: "tx-recette-654");
        await admin.Post("/api/utilisateurs", new { userName = "compta-test", displayName = "Comptable", role = "Comptabilite", password = "Provisoire1" }).Ok();
        await admin.Post("/api/utilisateurs", new { userName = "promo-test", displayName = "Promoteur", role = "Promoteur", password = "Provisoire1" }).Ok();
        var accounting = await app.FirstLogin("compta-test", "Provisoire1", "Compta2026!");
        var promoter = await app.FirstLogin("promo-test", "Provisoire1", "Promo2026!");
        foreach (var search in new[] { code!, "TX-RECETTE-654", $"MUKENDI {code}", "INF1 tx-recette-654" })
        {
            var url = "/api/paiements?search=" + Uri.EscapeDataString(search);
            var list = await accounting.GetAsync(url).Ok();
            var row = Assert.Single(list.GetProperty("items").EnumerateArray());
            Assert.Equal(receipt.GetProperty("id").GetGuid(), row.GetProperty("id").GetGuid());
            Assert.Equal(code, row.GetProperty("matricule").GetString());
            Assert.Equal(55000m, list.GetProperty("sum").GetDecimal());
            Assert.Equal(HttpStatusCode.Forbidden, (await promoter.GetAsync(url)).StatusCode);
        }
        using var export = await accounting.GetAsync("/api/paiements/export?format=xlsx&search=" + Uri.EscapeDataString(code!));
        export.EnsureSuccessStatusCode();
        using var workbook = new XLWorkbook(new MemoryStream(await export.Content.ReadAsByteArrayAsync()));
        Assert.Contains("Code anonyme", workbook.Worksheet(1).CellsUsed().Select(c => c.GetString()));
        Assert.Contains(code, workbook.Worksheet(1).CellsUsed().Select(c => c.GetString()));
    }
}
