using Scolia.Domain.Common;
using Scolia.Domain.Deliberation;
using Scolia.Domain.School;

namespace Scolia.Domain.Academics;

public enum TimetableGridKind { Teaching = 0, Break = 1, Closed = 2 }
public readonly record struct TimetableBlock(int Day, int StartMinute, int EndMinute, TimetableGridKind Kind);

public sealed class TimetableGridPeriod : Entity
{
    public Guid SchoolId { get; set; }
    public int Day { get; set; }
    public int StartMinute { get; set; }
    public int EndMinute { get; set; }
    public TimetableGridKind Kind { get; set; }
    public TimetableBlock Block() => new(Day, StartMinute, EndMinute, Kind);
}

public static class TimetableRules
{
    /// <summary>Modèle ITM fourni : 50 minutes réelles, pas une conversion en heure pédagogique.</summary>
    public static IReadOnlyList<TimetableBlock> ItmDefault()
    {
        var rows = new List<TimetableBlock>();
        for (var d = 1; d <= 6; d++)
        {
            void Add(int a, int b, TimetableGridKind kind = TimetableGridKind.Teaching) => rows.Add(new(d, a, b, kind));
            Add(450, 500); Add(500, 550); Add(550, 600);
            Add(600, 615, TimetableGridKind.Break);
            Add(615, 665); Add(665, 715);
            Add(715, 730, TimetableGridKind.Break);
            if (d == 6) Add(730, 880, TimetableGridKind.Closed);
            else { Add(730, 780); Add(780, 830); Add(830, 880); }
        }
        return rows;
    }

    public static DateOnly Monday(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

    public static void ValidateGrid(IReadOnlyCollection<TimetableBlock> rows)
    {
        if (rows.Count is < 1 or > 168 || !rows.Any(x => x.Kind == TimetableGridKind.Teaching))
            throw new DomainException("grilleHoraire", "La grille doit contenir des créneaux de cours.");
        foreach (var group in rows.GroupBy(x => x.Day))
        {
            var end = 0;
            foreach (var x in group.OrderBy(x => x.StartMinute))
            {
                if (x.Day is < 1 or > 7 || x.StartMinute < 0 || x.EndMinute > 1440 ||
                    x.StartMinute < end || x.EndMinute <= x.StartMinute || !Enum.IsDefined(x.Kind))
                    throw new DomainException("grilleHoraire", "Créneaux hors journée, invalides ou se chevauchant.");
                end = x.EndMinute;
            }
        }
    }

    public static bool IsTeachingBlock(IReadOnlyCollection<TimetableBlock> grid, int day, int start, int end)
        => grid.Any(x => x.Day == day && x.StartMinute == start && x.EndMinute == end && x.Kind == TimetableGridKind.Teaching);

    public static void RequireTerm(string institutionType, CourseSemester plannedTerm, CourseSemester courseTerm)
    {
        if (!PedagogicalCalendarRules.AllowsCourse(institutionType, courseTerm) ||
            plannedTerm is not (CourseSemester.Annuel or CourseSemester.S1 or CourseSemester.S2) ||
            courseTerm is CourseSemester.JuryEpreuve or CourseSemester.JuryBloc)
            throw new DomainException("semestre", "Ce cours ou semestre n'est pas planifiable comme prestation de cours.");
        if (InstitutionProfiles.SupportsWeeklySemesters(institutionType) &&
            plannedTerm is not (CourseSemester.S1 or CourseSemester.S2))
            throw new DomainException("semestre", "Sélectionnez le semestre de la semaine (S1 ou S2).");
        if (!InstitutionProfiles.SupportsWeeklySemesters(institutionType) && plannedTerm != CourseSemester.Annuel)
            throw new DomainException("semestre", "Ce profil utilise les cours annuels.");
        if (courseTerm != CourseSemester.Annuel && courseTerm != plannedTerm)
            throw new DomainException("semestre", "Le cours appartient à un autre semestre.");
    }
}
