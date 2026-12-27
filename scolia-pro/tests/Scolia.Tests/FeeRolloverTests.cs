using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scolia.Infrastructure.Persistence;

namespace Scolia.Tests;

public sealed class FeeRolloverTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task New_year_rebuilds_fee_schedules_without_copying_historical_receipts(bool copyAtCreation)
    {
        using var app = new ScoliaApp();
        var admin = await app.InstalledAdmin();
        var source = await admin.Post("/api/etablissement/promotions", new
        {
            code = "INF1", name = "Première année", level = 1, isActive = true, monthlyFee = 55000m,
            nextPromotionCode = "INF2", oneTimeFees = Array.Empty<object>()
        }).Ok();
        var sourceId = source.GetProperty("id").GetGuid();
        var sourceYear = (await admin.GetAsync("/api/etablissement/annees").Ok()).EnumerateArray().Single(x => x.GetProperty("isCurrent").GetBoolean());
        var sourceLabel = sourceYear.GetProperty("label").GetString()!;
        var first = int.Parse(sourceLabel[..4], System.Globalization.CultureInfo.InvariantCulture);
        var initialDue = new DateOnly(first, 10, 12);
        var categoryIds = new Dictionary<Guid, (int Count, decimal Amount)>();
        for (var count = 1; count <= 5; count++)
        {
            var amount = 1000m + count;
            var category = await admin.Post("/api/etablissement/categories-frais", new
            { name = $"Frais fixes {count}", amount, frequency = "Fixed", installmentCount = count, dueDate = initialDue, applyToPromotions = true }).Ok();
            categoryIds.Add(category.GetProperty("id").GetGuid(), (count, amount));
        }
        var recurring = await admin.Post("/api/etablissement/categories-frais", new
        { name = "Frais annuels de transport", amount = 42m, frequency = "Monthly", applyToPromotions = true }).Ok();
        var recurringId = recurring.GetProperty("id").GetGuid();
        var disabled = await admin.Post("/api/etablissement/categories-frais", new
        { name = "Ancienne catégorie", amount = 800m, applyToPromotions = true }).Ok();
        var disabledId = disabled.GetProperty("id").GetGuid();
        await admin.Put($"/api/etablissement/categories-frais/{disabledId}", new
        { name = "Ancienne catégorie", amount = 800m, isActive = false }).Ok();

        var student = await admin.Post("/api/apprenants", new
        {
            identity = new { lastName = "EXEMPLE", middleName = "TEST", firstName = "Grace", birthDate = new DateOnly(2007, 3, 14),
                birthPlace = "Lubumbashi", gender = "F", guardianPhone = "0812345678" }, promotionId = sourceId, confirmDuplicate = false
        }).Ok();
        var studentId = student.GetProperty("id").GetGuid();
        var enrollmentId = student.GetProperty("enrollments")[0].GetProperty("id").GetGuid();
        var old = (await admin.GetAsync("/api/etablissement/promotions").Ok())[0].GetProperty("fees").EnumerateArray().ToArray();
        var paidFee = old.First(f => f.GetProperty("categoryId").ValueKind != JsonValueKind.Null &&
            f.GetProperty("categoryId").GetGuid() == categoryIds.Keys.First());
        var receipt = await admin.Post("/api/paiements", new
        { enrollmentId, amount = paidFee.GetProperty("amount").GetDecimal(), method = "Especes", feeItemIds = new[] { paidFee.GetProperty("id").GetGuid() } }).Ok();
        var receiptId = receipt.GetProperty("id").GetGuid();
        string historical;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
            historical = (await db.Receipts.FindAsync(receiptId))!.PrintSnapshotJson!;
        }

        var target = await admin.Post("/api/etablissement/annees", new
        {
            label = $"{first + 1}-{first + 2}", startMonth = 1, monthCount = 6, dueDay = 9,
            copyPromotionsFromCurrent = copyAtCreation, makeCurrent = false
        }).Ok();
        var targetId = target.GetProperty("id").GetGuid();
        if (!copyAtCreation)
        {
            // La création automatique de classe doit rester transactionnelle avec une réinscription invalide en fin de lot.
            var rejected = await admin.Post("/api/reinscriptions", new
            {
                targetYearId = targetId,
                choices = new[] { new { studentId, promotionCode = "INF2" }, new { studentId = Guid.NewGuid(), promotionCode = "INF2" } }
            }).Fail();
            Assert.Equal(HttpStatusCode.BadRequest, rejected.Status);
            Assert.Empty((await admin.GetAsync($"/api/etablissement/promotions?anneeId={targetId}").Ok()).EnumerateArray());
            var request = new { targetYearId = targetId, choices = new[] { new { studentId, promotionCode = "INF2" } } };
            Assert.Equal(1, (await admin.Post("/api/reinscriptions", request).Ok()).GetInt32());
            Assert.Equal(0, (await admin.Post("/api/reinscriptions", request).Ok()).GetInt32());
        }

        var copy = Assert.Single((await admin.GetAsync($"/api/etablissement/promotions?anneeId={targetId}").Ok()).EnumerateArray());
        var newId = copy.GetProperty("id").GetGuid();
        await using var verification = app.Services.CreateAsyncScope();
        var context = verification.ServiceProvider.GetRequiredService<ScoliaDbContext>();
        var fees = await context.FeeItems.AsNoTracking().Where(f => f.PromotionId == newId).OrderBy(f => f.Order).ToListAsync();
        var periods = await context.Periods.AsNoTracking().Where(f => f.AcademicYearId == targetId).OrderBy(p => p.Order).ToListAsync();
        Assert.Equal(6, periods.Count);
        var monthly = fees.Where(f => f.Kind == Scolia.Domain.School.FeeKind.Mensualite).ToList();
        Assert.Equal(periods.Select(p => (Guid?)p.Id), monthly.Select(f => f.PeriodId));
        Assert.Equal(periods.Select(p => p.DueDate), monthly.Select(f => f.DueDate));
        Assert.All(monthly, f => Assert.Equal(55000m, f.Amount));
        var monthlyCategory = fees.Where(f => f.CategoryId == recurringId).ToList();
        Assert.Equal(periods.Select(p => p.DueDate), monthlyCategory.Select(f => f.DueDate));
        Assert.Equal(6, monthlyCategory.Count);
        Assert.All(monthlyCategory, f => { Assert.Null(f.PeriodId); Assert.Equal(42m, f.Amount); });
        Assert.Equal(periods.Select(p => "Frais annuels de transport · " + p.Name), monthlyCategory.Select(f => f.Label));
        foreach (var (id, schedule) in categoryIds)
        {
            var fixedFees = fees.Where(f => f.CategoryId == id).OrderBy(f => f.DueDate).ToList();
            Assert.Equal(schedule.Count, fixedFees.Count);
            Assert.Equal(new DateOnly(first + 1, 2, 12), fixedFees[0].DueDate);
            Assert.All(fixedFees, f => { Assert.Null(f.PeriodId); Assert.Equal(schedule.Amount, f.Amount); });
            Assert.Equal(schedule.Count, fixedFees.Select(f => f.DueDate).Distinct().Count());
            Assert.All(fixedFees, f => Assert.InRange(f.DueDate, new DateOnly(first + 1, 1, 1), new DateOnly(first + 1, 6, 30)));
            if (schedule.Count > 1) Assert.Equal(new DateOnly(first + 1, 6, 30), fixedFees[^1].DueDate);
        }
        Assert.DoesNotContain(fees, f => f.CategoryId == disabledId);
        Assert.Empty(fees.Select(f => f.Id).Intersect(old.Select(f => f.GetProperty("id").GetGuid())));
        Assert.Single(await context.Receipts.ToListAsync());
        Assert.Equal(historical, (await context.Receipts.FindAsync(receiptId))!.PrintSnapshotJson);
        Assert.Equal(paidFee.GetProperty("id").GetGuid(), (await context.ReceiptAllocations.SingleAsync(a => a.ReceiptId == receiptId)).FeeItemId);
        Assert.Equal(old.Length, await context.FeeItems.CountAsync(f => f.PromotionId == sourceId));
    }
}
