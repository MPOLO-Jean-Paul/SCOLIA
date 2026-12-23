using System.Globalization;
using System.Net.Http;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;

namespace Scolia.Bureau.ViewModels;

internal static class LessonLogDialog
{
    private sealed record LessonRow(Guid Id, DateOnly Date, int Minutes, string Topic);
    private sealed record LessonBook(decimal PlannedHours, int CompletedMinutes, IReadOnlyList<LessonRow> Sessions);
    internal static async Task OpenAsync(ShellViewModel shell, Guid courseId, string course, bool canWrite)
    {
        var path = $"api/enseignant/cours/{courseId}/cahier";
        var session = shell.Session;
        var store = shell.Api.Offline;
        var account = store?.User;
        bool SameAccount() => ReferenceEquals(shell.Session, session) && ReferenceEquals(shell.Api.Offline, store) && store?.User == account;
        LessonBook? book = null;
        try { book = await shell.Api.GetAsync<LessonBook>(path); }
        catch (OfflineException) when (canWrite && !shell.Api.IsOnline && !string.IsNullOrWhiteSpace(account)) { }
        if (!SameAccount()) return;
        var allowAdd = canWrite && !shell.Api.LicenseReadOnly && (shell.Api.IsOnline || !string.IsNullOrWhiteSpace(account));
        var pending = store is null ? 0 : await Task.Run(() => store.Outbox().Count(x => x.Method == "POST" && x.Path == path));
        if (!SameAccount()) return;
        var summary = book is null ? "Aucune copie du cahier sur cet appareil." :
            $"Volume prévu : {book.PlannedHours:0.##} h · réalisé confirmé : {book.CompletedMinutes / 60m:0.##} h";
        var details = book is null ? "Les heures confirmées ne sont pas disponibles." : book.Sessions.Count == 0
            ? "Aucune séance enregistrée." : string.Join(Environment.NewLine, book.Sessions.Select(x => $"{Format.Date(x.Date)} · {x.Minutes} min – {x.Topic}"));
        var form = new FormViewModel($"Cahier de matières : {course}", summary, _ => Task.FromResult(true))
        {
            Message = (shell.Api.IsOnline ? "" : "Hors connexion : dernière copie disponible.\n") +
                (pending > 0 ? $"{pending} séance(s) en attente de validation serveur, non comprises dans le réalisé.\n" : "") + details,
            SubmitText = allowAdd ? "Ajouter une séance" : "Fermer",
            ShowCancel = allowAdd,
        };
        if (!await shell.Ask(form) || !allowAdd || !SameAccount()) return;
        var id = Guid.NewGuid();
        var add = new FormViewModel("Nouvelle séance", "Décrivez la matière réellement enseignée. Aucun nom d'apprenant.", async f =>
        {
            if (!SameAccount()) throw new InvalidOperationException("Le compte a changé : rouvrez le cahier.");
            if (f.Text("topic").Length is < 1 or > 500 || f.Day("date") is not { } day || day > DateOnly.FromDateTime(DateTime.Today))
                throw new InvalidOperationException("Renseignez une date passée ou actuelle et une matière de 1 à 500 caractères.");
            if (!int.TryParse(f.Text("minutes"), NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) || minutes is < 1 or > 720)
                throw new InvalidOperationException("Indiquez la durée en minutes (1 à 720).");
            await shell.Api.SendAsync(HttpMethod.Post, path, new { requestId = id, date = day, minutes, topic = f.Text("topic") });
            shell.Notify("Séance enregistrée dans le cahier de matières.");
            return true;
        });
        add.AddDay("date", "Date de la séance", DateOnly.FromDateTime(DateTime.Today), required: true);
        add.Add("minutes", "Durée (minutes)", value: "60", required: true);
        add.Add("topic", "Matière enseignée", FieldKind.Multiline, required: true);
        await shell.Ask(add);
    }
}
