using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;

namespace Scolia.Bureau.ViewModels;

/// <summary>Rappels consultatifs locaux. Une fin de période n'est pas une date officielle de remise des cotes.</summary>
public static class TeacherCalendarNotices
{
    public static IReadOnlyList<TeacherNoticeVm> Build(IReadOnlyList<TeacherCourseDto> courses, DeliberationSettingsDto settings, DateOnly today)
    {
        var result = new List<TeacherNoticeVm>();
        foreach (var promotion in courses.Where(c => c.Calendar is not null).GroupBy(c => c.Promotion))
        {
            var periods = promotion.SelectMany(c => c.Calendar ?? []).Distinct().OrderBy(p => p.StartDate).ToList();
            var current = periods.Where(p => p.EndDate >= today).Take(2).ToList();
            if (current.Count > 0)
                foreach (var period in current)
                    result.Add(new TeacherNoticeVm($"{Format.Date(period.StartDate)} – {Format.Date(period.EndDate)}",
                        $"{promotion.Key} · {period.Name}", (period.IsExam ? "Examen. " : "") +
                        (period.StartDate <= today ? "Période en cours." : "Période à venir.") +
                        " Fin de période pédagogique, pas une date de remise des cotes."));
            else
                result.Add(new TeacherNoticeVm("Calendrier", promotion.Key,
                    periods.Count == 0 ? "Aucune période pédagogique datée n'est configurée pour vos cours." : "Toutes les périodes configurées sont terminées."));
        }
        foreach (var (label, open) in new[] { ("S1", settings.EncodingS1Open), ("S2", settings.EncodingS2Open) })
        {
            var pending = courses.Where(m => m.Course.Students > 0 && (m.Course.Semester == label || m.Course.Semester == "Annuel"))
                .Where(m => label == "S1" ? !m.Course.LockedS1 && !m.Course.SubmittedS1 : !m.Course.LockedS2 && !m.Course.SubmittedS2).ToList();
            if (pending.Count == 0) continue;
            var missing = pending.Sum(m => Math.Max(0, m.Course.Students - (label == "S1" ? m.Course.GradedS1 : m.Course.GradedS2)));
            var ready = pending.Count(m => (label == "S1" ? m.Course.GradedS1 : m.Course.GradedS2) >= m.Course.Students);
            result.Insert(0, new TeacherNoticeVm(open ? "Encodage ouvert" : "Encodage fermé", $"Rappel cotes · {label}",
                $"{missing} cote(s) à encoder · {ready} feuille(s) complète(s) à remettre. " +
                (open ? "Consultez Mes cours." : "Attendez l'ouverture par le secrétariat.") +
                " Aucune date limite de remise n'est déduite du calendrier."));
        }
        return result;
    }
}
