using System.Net.Http;
using Material.Icons;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;

namespace Scolia.Bureau.ViewModels;

internal sealed record ParentAccessRow(Guid UserId, string GuardianName, string UserName, bool Active);
internal sealed record ParentIssued(Guid UserId, string UserName, string ProvisionalCode);
internal sealed record ParentAttendance(DateOnly Date, string Status);
internal sealed record ParentResult(string Period, decimal Percent, string Decision, string Mention);
internal sealed record ParentSummary(string FullName, string Year, string Promotion, string Currency, decimal TotalNet, decimal Paid, decimal Balance,
    IReadOnlyList<ParentAttendance> Attendance, IReadOnlyList<ParentResult> Results);

internal static class ParentAccessDialog
{
    internal static async Task OpenAsync(ShellViewModel shell, Guid studentId)
    {
        var session = shell.Session;
        var path = $"api/comptes-parents/{studentId}";
        var records = await shell.Api.GetFreshAsync<List<ParentAccessRow>>(path);
        if (!ReferenceEquals(session, shell.Session)) return;
        var active = records.Where(x => x.Active).ToList();
        var operation = new FormViewModel("Accès parental", "Un accès indépendant pour cet enfant, remis exclusivement au responsable vérifié. Les accès sont individuellement révocables.", _ => Task.FromResult(true));
        var choices = new List<ChoiceItem> { new("create", "Créer un accès vérifié") };
        choices.AddRange(active.Select(a => new ChoiceItem(a.UserId.ToString(), $"Révoquer : {a.GuardianName} ({a.UserName})")));
        operation.AddChoice("action", "Action", choices, required: true);
        if (!await shell.Ask(operation) || !ReferenceEquals(session, shell.Session)) return;
        var selected = operation.ChoiceValue("action");
        if (selected == "create")
        {
            ParentIssued? issued = null;
            var form = new FormViewModel("Créer un accès parental", "Vérifiez l'identité et le droit du responsable sur cet enfant. Ne saisissez pas de numéro de pièce.", async f =>
            {
                if (!ReferenceEquals(session, shell.Session)) return false;
                issued = await shell.Api.SendAsync<ParentIssued>(HttpMethod.Post, path, new { guardianName = f.Text("nom"), authorityVerified = f.ChoiceValue("verification") == "oui", verificationReason = f.Text("motif") });
                return true;
            });
            form.Add("nom", "Nom du responsable", required: true);
            form.AddChoice("verification", "Identité et autorité vérifiées", [new("oui", "Oui, contrôle effectué"), new("non", "Non")], required: true);
            form.Add("motif", "Nature du contrôle (sans donnée sensible)", required: true);
            if (await shell.Ask(form) && issued is not null && ReferenceEquals(session, shell.Session))
                await shell.Confirm("Accès parental créé", $"Identifiant : {issued.UserName}\nCode provisoire : {issued.ProvisionalCode}\nRemettez-le en main propre au responsable vérifié. Le code doit être remplacé à la première connexion.", "J'ai noté le code");
        }
        else if (Guid.TryParse(selected, out var userId) && active.Any(a => a.UserId == userId))
        {
            var form = new FormViewModel("Révoquer l'accès", "La session du responsable sera invalidée immédiatement.", async f =>
            {
                if (!ReferenceEquals(session, shell.Session)) return false;
                await shell.Api.SendAsync(HttpMethod.Post, path + $"/{userId}/revoquer", new { reason = f.Text("motif") });
                shell.Notify("Accès parental révoqué.");
                return true;
            }) { Danger = true, SubmitText = "Révoquer" };
            form.Add("motif", "Motif", required: true);
            await shell.Ask(form);
        }
    }
}

public sealed class ParentPortalPage : PageViewModel
{
    private string information = "Consultation sécurisée en ligne.";
    public ParentPortalPage(ShellViewModel shell) : base(shell) => ActionRefresh();
    public override string Title => "Mon enfant";
    public override MaterialIconKind Glyph => MaterialIconKind.AccountSchool;
    public string Information { get => information; private set => Set(ref information, value); }
    public override async Task LoadAsync()
    {
        Information = "Connexion au serveur requise pour vérifier l'autorisation.";
        var session = Shell.Session;
        var info = await Shell.Api.GetFreshAsync<ParentSummary>("api/parent/mon-enfant");
        if (!ReferenceEquals(session, Shell.Session)) return;
        var lines = new List<string>
        {
            info.FullName, info.Year + " · " + info.Promotion, "",
            "Situation financière", $"Total net : {info.TotalNet:0.##} {info.Currency}", $"Versé : {info.Paid:0.##} {info.Currency}", $"Solde : {info.Balance:0.##} {info.Currency}", "",
            "Présences enregistrées (60 dernières)",
        };
        if (info.Attendance.Count == 0) lines.Add("Aucune présence enregistrée.");
        lines.AddRange(info.Attendance.Select(a => $"{Format.Date(a.Date)} · {a.Status}"));
        lines.Add(""); lines.Add("Résultats clôturés ITM");
        if (info.Results.Count == 0) lines.Add("Aucun résultat ITM clôturé disponible.");
        lines.AddRange(info.Results.Select(r => $"{r.Period} : {r.Percent:0.##}% · {r.Decision} · {r.Mention}"));
        Information = string.Join(Environment.NewLine, lines);
    }
}
