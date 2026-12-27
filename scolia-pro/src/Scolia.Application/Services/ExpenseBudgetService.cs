using Microsoft.EntityFrameworkCore;
using Scolia.Application.Abstractions;
using Scolia.Application.Dtos;
using Scolia.Domain.Common;
using Scolia.Domain.Finance;
using Scolia.Domain.School;
using Scolia.Domain.Security;

namespace Scolia.Application.Services;

public sealed class ExpenseBudgetService(IAppDbContext db, IWriteGate gate, IAuditLog audit, ICurrentUser user, CashService cash)
{
    public async Task<ExpenseBudgetReportDto> ReadAsync(Guid? yearId, CancellationToken ct = default)
    {
        await EffectivePermissions.RequireAsync(db, user, Permissions.PaymentsRead, ct);
        var year = yearId is { } id
            ? await db.AcademicYears.AsNoTracking().FirstOrDefaultAsync(y => y.Id == id, ct) ?? throw new NotFoundException("Année scolaire introuvable.")
            : await YearContext.CurrentAsync(db, ct);
        var school = await YearContext.SchoolAsync(db, ct);
        var budgets = await db.ExpenseBudgets.AsNoTracking().Where(b => b.AcademicYearId == year.Id).ToListAsync(ct);
        var expenses = await db.Expenses.AsNoTracking().Where(e => e.AcademicYearId == year.Id && e.Status == OperationStatus.Valide)
            .Select(e => new { e.Category, e.Amount }).ToListAsync(ct);
        var totals = expenses.GroupBy(e => ExpenseBudget.Key(e.Category)).ToDictionary(g => g.Key, g => g.Sum(e => e.Amount));
        var byKey = budgets.ToDictionary(b => b.CategoryKey);
        var categories = (await cash.CategoriesAsync(ct)).Concat(budgets.Select(b => b.Category)).Concat(expenses.Select(e => e.Category))
            .DistinctBy(ExpenseBudget.Key).OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase);
        var lines = categories.Select(category =>
        {
            var key = ExpenseBudget.Key(category);
            var budget = byKey.GetValueOrDefault(key);
            var actual = totals.GetValueOrDefault(key);
            return new ExpenseBudgetLineDto(budget?.Category ?? category, budget?.Amount, actual,
                budget is null ? null : budget.Amount - actual, budget?.Version);
        }).ToList();
        var editable = year.IsCurrent && year.Status != AcademicYearStatus.Closed &&
            await EffectivePermissions.AllowsAsync(db, user, Permissions.ExpensesWrite, ct);
        return new ExpenseBudgetReportDto(year.Id, year.Label, school.CurrencySymbol, editable,
            lines.Sum(x => x.Budget ?? 0m), lines.Sum(x => x.Actual), lines.Where(x => x.Budget is null).Sum(x => x.Actual), lines);
    }

    public Task<ExpenseBudgetReportDto> SaveAsync(ExpenseBudgetInput input, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        await EffectivePermissions.RequireAsync(db, user, Permissions.ExpensesWrite, ct);
        var year = await YearContext.CurrentAsync(db, ct);
        if (input.AcademicYearId != year.Id || year.Status == AcademicYearStatus.Closed)
            throw new DomainException("annee", "Le budget de l'année doit être actualisé ; seules les enveloppes de l'année courante ouverte sont modifiables.");
        var school = await YearContext.SchoolAsync(db, ct);
        var category = (input.Category ?? "").Trim();
        var key = ExpenseBudget.Key(category);
        var allowed = (await cash.CategoriesAsync(ct)).FirstOrDefault(c => ExpenseBudget.Key(c) == key);
        var budget = await db.ExpenseBudgets.FirstOrDefaultAsync(b => b.AcademicYearId == year.Id && b.CategoryKey == key, ct);
        if (allowed is null && budget is null) throw new DomainException("categorie", "Choisissez une catégorie de dépenses existante.");
        if (budget?.Version != input.ExpectedVersion)
            throw new ConflictException("Le budget a changé. Actualisez avant de modifier.");
        var reason = input.Reason?.Trim() ?? "";
        if (reason.Length is < 5 or > 250) throw new DomainException("motif", "Indiquez le motif de la modification (5 à 250 caractères).");
        if (input.Amount is not { } amount)
            throw new DomainException("montant", "Indiquez une enveloppe ; zéro est autorisé.");
        if (amount != 0m) Money.EnsureValid(amount, school.WholeAmountsOnly);
        if (budget?.Amount == amount) return await ReadAsync(year.Id, ct);
        decimal? previous = budget?.Amount;
        if (budget is null)
        {
            budget = new ExpenseBudget { AcademicYearId = year.Id, Category = allowed!, CategoryKey = key };
            db.ExpenseBudgets.Add(budget);
        }
        budget.Amount = amount;
        audit.Record("depense.budget.defini", "BudgetDepenses", budget.Id.ToString(),
            $"Budget {year.Label} · {budget.Category} : {(previous is { } p ? Money.Display(p, school.CurrencySymbol) : "non défini")} → {Money.Display(amount, school.CurrencySymbol)}. Motif : {reason}.",
            new { yearId = year.Id, category = budget.Category, avant = previous, apres = amount, motif = reason });
        await db.SaveChangesAsync(ct);
        return await ReadAsync(year.Id, ct);
    }, ct);
}
