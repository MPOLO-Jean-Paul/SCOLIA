using System.Globalization;
using System.Net.Http;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;

namespace Scolia.Bureau.ViewModels;

internal static class WeeklyTimetableDialog
{
    private sealed record Slot(Guid Id, Guid CourseId, string Course, string Promotion, int Day, int StartMinute, int EndMinute);
    private static readonly string[] Days = ["Lundi", "Mardi", "Mercredi", "Jeudi", "Vendredi", "Samedi", "Dimanche"];
    private const string Path = "api/enseignant/horaire";
    private static string At(int minute) => $"{minute / 60:00}:{minute % 60:00}";
    private static string Describe(Slot s) => $"{Days[s.Day - 1]} · {At(s.StartMinute)}–{At(s.EndMinute)} · {s.Promotion} · {s.Course}";
    internal static async Task OpenAsync(ShellViewModel shell, Guid? courseId = null, bool manage = false)
    {
        var path = Path + ScoliaClient.Query(("courseId", courseId));
        var rows = await shell.Api.GetAsync<List<Slot>>(path);
        var writable = manage && courseId.HasValue && shell.Api.IsOnline;
        var form = new FormViewModel("Emploi du temps hebdomadaire", "Créneaux configurés pour l'année scolaire courante.", _ => Task.FromResult(true))
        {
            Message = rows.Count == 0 ? "Aucun créneau configuré." : string.Join(Environment.NewLine, rows.Select(Describe)),
            SubmitText = writable ? "Gérer les créneaux" : "Fermer",
            ShowCancel = writable,
        };
        if (!await shell.Ask(form) || !writable || courseId is not { } id) return;
        var choices = rows.Select(s => new ChoiceItem(s.Id.ToString(), Describe(s))).ToList();
        choices.Insert(0, new ChoiceItem("add", "Ajouter un créneau"));
        string? selected = null;
        var choice = new FormViewModel("Gérer l'emploi du temps", "Pour déplacer un créneau, annulez-le puis créez le nouveau.", f =>
        {
            selected = f.ChoiceValue("operation");
            return Task.FromResult(true);
        });
        choice.AddChoice("operation", "Action ou créneau à annuler", choices, "add", required: true);
        if (!await shell.Ask(choice) || selected is null) return;
        if (selected == "add") { await AddAsync(shell, id); return; }
        var cancel = new FormViewModel("Annuler ce créneau", "Le motif reste dans l'historique.", async c =>
        {
            if (!shell.Api.IsOnline) throw new InvalidOperationException("Reconnectez-vous au serveur pour modifier l'horaire.");
            await shell.Api.SendAsync(HttpMethod.Post, $"{Path}/{Guid.Parse(selected)}/annulation", new { reason = c.Text("motif") });
            shell.Notify("Créneau annulé.");
            return true;
        });
        cancel.Add("motif", "Motif", required: true);
        await shell.Ask(cancel);
    }

    private static async Task<bool> AddAsync(ShellViewModel shell, Guid id)
    {
        var add = new FormViewModel("Nouveau créneau", "Horaire hebdomadaire : HH:mm. Le serveur contrôle les chevauchements.", async f =>
        {
            if (!TimeOnly.TryParseExact(f.Text("debut"), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
                || !TimeOnly.TryParseExact(f.Text("fin"), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end) || end <= start)
                throw new InvalidOperationException("Vérifiez les heures (HH:mm, fin postérieure au début).");
            if (!shell.Api.IsOnline) throw new InvalidOperationException("Reconnectez-vous au serveur pour modifier l’horaire.");
            await shell.Api.SendAsync(HttpMethod.Post, Path, new { courseId = id, day = int.Parse(f.ChoiceValue("jour")!, CultureInfo.InvariantCulture),
                startMinute = start.Hour * 60 + start.Minute, endMinute = end.Hour * 60 + end.Minute });
            shell.Notify("Créneau ajouté.");
            return true;
        });
        add.AddChoice("jour", "Jour", Days.Select((d, i) => new ChoiceItem((i + 1).ToString(CultureInfo.InvariantCulture), d)).ToList(), "1", required: true);
        add.Add("debut", "Heure de début (HH:mm)", required: true);
        add.Add("fin", "Heure de fin (HH:mm)", required: true);
        return await shell.Ask(add);
    }
}
