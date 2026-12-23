using System.Globalization;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;

namespace Scolia.Bureau.ViewModels;

internal sealed record ExpenseBudgetLine(string Category, decimal? Budget, decimal Actual, decimal? Remaining, long? Version);
internal sealed record ExpenseBudgetReport(Guid AcademicYearId, string AcademicYear, string CurrencySymbol, bool CanEdit,
    decimal Planned, decimal Actual, decimal Unbudgeted, IReadOnlyList<ExpenseBudgetLine> Lines);

internal static class ExpenseBudgetDialog
{
    public static async Task OpenAsync(ShellViewModel shell)
    {
        var account = shell.Session;
        var report = await shell.Api.GetAsync<ExpenseBudgetReport>("api/depenses/budgets");
        if (!ReferenceEquals(account, shell.Session)) return;
        string Money(decimal amount) => Format.Money(amount, report.CurrencySymbol);
        string Display(ExpenseBudgetLine row) => $"{row.Category} : prévu {(row.Budget is { } b ? Money(b) : "non défini")} · réel {Money(row.Actual)}"
            + (row.Remaining is { } rest ? $" · {(rest < 0 ? "dépassement" : "reste")} {Money(Math.Abs(rest))}" : "");
        var summary = $"{report.AcademicYear} · Budget total {Money(report.Planned)} · dépenses valides {Money(report.Actual)} · hors enveloppe {Money(report.Unbudgeted)}.";
        if (!report.CanEdit)
        {
            await shell.Confirm("Budget par catégorie", summary + Environment.NewLine + string.Join(Environment.NewLine, report.Lines.Select(Display)), "Fermer");
            return;
        }
        var form = new FormViewModel("Budget par catégorie", summary, async f =>
        {
            if (!ReferenceEquals(account, shell.Session)) return false;
            var selected = report.Lines.SingleOrDefault(x => x.Category == f.ChoiceValue("categorie"));
            if (selected is null) return false;
            if (!Format.TryAmount(f.Text("montant"), out var amount) || amount < 0)
            {
                f.Find("montant").Error = "Saisissez un montant valide, zéro compris.";
                return false;
            }
            await shell.Api.SendAsync(HttpMethod.Put, "api/depenses/budgets", new
            {
                academicYearId = report.AcademicYearId, category = selected.Category, amount,
                expectedVersion = selected.Version, reason = f.Text("motif")
            });
            shell.Notify($"Budget {selected.Category} enregistré pour {report.AcademicYear}.");
            return true;
        }) { SubmitText = "Enregistrer le budget" };
        var category = form.AddChoice("categorie", "Catégorie et consommation", report.Lines.Select(x => new ChoiceItem(x.Category, Display(x))).ToList(), required: true);
        var value = form.Add("montant", $"Enveloppe annuelle ({report.CurrencySymbol})", FieldKind.Amount, required: true);
        category.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(FormField.Choice)) return;
            var chosen = report.Lines.SingleOrDefault(x => x.Category == category.Choice?.Value);
            value.Text = chosen?.Budget?.ToString("0.##", CultureInfo.CurrentCulture) ?? "";
        };
        form.Add("motif", "Motif de la définition ou modification", FieldKind.Multiline, required: true);
        await shell.Ask(form);
    }
}
