using System.Globalization;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;

namespace Scolia.Bureau.ViewModels;

/// <summary>Filtre local du sous-ensemble d'échéances déjà limité par le filtre de promotion serveur.
/// Aucune valeur prévisionnelle n'est ajoutée à la trésorerie encaissée.</summary>
public sealed class ReceivableForecastVm : Observable
{
    private ReceivableForecastDto? snapshot;
    private string currency = "FC";
    private ChoiceItem? month;
    private IReadOnlyList<ChoiceItem> choices = [];
    public bool IsAvailable => snapshot is not null;
    public IReadOnlyList<ChoiceItem> Choices => choices;
    public ChoiceItem? Month
    {
        get => month;
        set { if (Set(ref month, value)) Raise(nameof(Summary)); }
    }

    public string Summary
    {
        get
        {
            if (snapshot is null) return "Prévision indisponible.";
            IEnumerable<ReceivableMonthDto> rows = snapshot.Months;
            if (Month?.Value is { } key && key != "all")
                rows = rows.Where(r => Key(r.Month) == key);
            var selected = rows.ToList();
            string Money(decimal value) => Format.Money(value, currency);
            return $"Au {snapshot.AsOf:dd/MM/yyyy} · Déjà exigible : {Money(selected.Sum(r => r.DueRemaining))} · À échéance future : {Money(selected.Sum(r => r.FutureRemaining))} · Total restant : {Money(selected.Sum(r => r.DueRemaining + r.FutureRemaining))}";
        }
    }

    public void Load(ReceivableForecastDto? data, string denomination)
    {
        var previous = Month?.Value;
        snapshot = data;
        currency = denomination;
        choices = data is null ? [] : new[] { new ChoiceItem("all", "Toutes les échéances") }
            .Concat(data.Months.OrderBy(r => r.Month).Select(r => new ChoiceItem(Key(r.Month),
                r.Month.ToString("MMMM yyyy", CultureInfo.GetCultureInfo("fr-FR"))))).ToList();
        Raise(nameof(Choices));
        Month = choices.FirstOrDefault(c => c.Value == previous) ?? (choices.Count == 0 ? null : choices[0]);
        Raise(nameof(IsAvailable));
        Raise(nameof(Summary));
    }

    private static string Key(DateOnly day) => day.ToString("yyyy-MM", CultureInfo.InvariantCulture);
}
