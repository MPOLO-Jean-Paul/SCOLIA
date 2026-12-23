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
        var book = await shell.Api.GetAsync<LessonBook>(path);
        var form = new FormViewModel($"Cahier de matières : {course}",
            $"Volume prévu : {book.PlannedHours:0.##} h · réalisé : {book.CompletedMinutes / 60m:0.##} h", _ => Task.FromResult(true))
        {
            Message = book.Sessions.Count == 0 ? "Aucune séance enregistrée." : string.Join(Environment.NewLine,
                book.Sessions.Select(x => $"{Format.Date(x.Date)} · {x.Minutes} min – {x.Topic}")),
            SubmitText = canWrite && shell.Api.IsOnline ? "Ajouter une séance" : "Fermer",
            ShowCancel = canWrite && shell.Api.IsOnline,
        };
        if (!await shell.Ask(form) || !canWrite || !shell.Api.IsOnline) return;
        var id = Guid.NewGuid();
        var add = new FormViewModel("Nouvelle séance", "Décrivez la matière réellement enseignée. Aucun nom d'apprenant.", async f =>
        {
            if (!shell.Api.IsOnline) throw new InvalidOperationException("Reconnectez-vous au serveur pour enregistrer cette séance.");
            if (!int.TryParse(f.Text("minutes"), NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) || minutes is < 1 or > 720)
                throw new InvalidOperationException("Indiquez la durée en minutes (1 à 720).");
            await shell.Api.SendAsync(HttpMethod.Post, path, new { requestId = id, date = f.Day("date"), minutes, topic = f.Text("topic") });
            shell.Notify("Séance enregistrée dans le cahier de matières.");
            return true;
        });
        add.AddDay("date", "Date de la séance", DateOnly.FromDateTime(DateTime.Today), required: true);
        add.Add("minutes", "Durée (minutes)", value: "60", required: true);
        add.Add("topic", "Matière enseignée", FieldKind.Multiline, required: true);
        await shell.Ask(add);
    }
}
