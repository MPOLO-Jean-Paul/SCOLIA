using Scolia.Domain.Academics;
using Scolia.Domain.Common;
using Scolia.Domain.Deliberation;

namespace Scolia.Domain.School;

/// <summary>ITM/IEM : classification explicitement choisie, jamais inférée d'un ancien matricule.</summary>
public static class ItmConfiguration
{
    public sealed record SectionOption(string Code, string Label, string ShortPrefix);
    public static IReadOnlyList<SectionOption> Sections { get; } =
    [
        new("INF", "Infirmière", "IN"),
        new("ACC", "Accoucheuse", "AC"),
        new("TLM", "Laboratoire", "TL"),
        new("SM", "Santé mentale", "SM"),
        new("AE", "Administration et enseignement", "AE"),
    ];
    public static SectionOption? FindSection(string? code) => Sections.FirstOrDefault(s => s.Code == code);
    public static bool SectionMatches(Section section, SectionOption option)
    {
        if (section.Code != option.Code) return false;
        var name = TextKey.Normalize(section.Name);
        if (name == TextKey.Normalize(option.Label)) return true;
        return option.Code switch
        {
            "INF" => name is "SCIENCES INFIRMIERES" or "INFIRMIER" or "INFIRMIERES",
            "ACC" => name is "ACCOUCHEUSES",
            "TLM" => name is "TECHNIQUES DE LABORATOIRE" or "TECHNICIEN DE LABORATOIRE" or "TECHNIQUE DE LABORATOIRE",
            "SM" => name is "SANTE MENTALE",
            _ => false,
        };
    }
    public static bool IsApproach(string? approach) => approach is "APC" or "APO";
    public static string ApproachLabel(string approach) => approach == "APC" ? "Approche par compétences (APC)" : "Approche par objectifs (APO)";

    public static string SuggestedCode(string section, int level, string approach)
    {
        var item = FindSection(section) ?? throw new ArgumentException("Section ITM/IEM inconnue.");
        if (level is < 1 or > 9 || !IsApproach(approach)) throw new ArgumentException("Niveau ou approche ITM/IEM invalide.");
        // Quatre caractères, distincts des codes historiques INF1, ACC1, TLM1.
        return item.ShortPrefix + (approach == "APC" ? "A" : "O") + level;
    }

    public static string PromotionName(string section, int level, string approach)
    {
        var item = FindSection(section) ?? throw new ArgumentException("Section ITM/IEM inconnue.");
        if (level is < 1 or > 9 || !IsApproach(approach)) throw new ArgumentException("Niveau ou approche ITM/IEM invalide.");
        var ordinal = level switch { 1 => "Première", 2 => "Deuxième", 3 => "Troisième", 4 => "Quatrième", 5 => "Cinquième",
            6 => "Sixième", 7 => "Septième", 8 => "Huitième", _ => "Neuvième" };
        return $"{ordinal} {item.Label} ({approach})";
    }

    /// <summary>Une reconduction automatique conserve une classification connue, jamais ne déduit une autre approche du code.</summary>
    public static bool CompatibleDestination(Promotion source, Promotion destination) =>
        source.ItmApproach is null || (source.ItmApproach == destination.ItmApproach && source.ItmSectionCode == destination.ItmSectionCode);

    public static bool CanCreateDestination(Promotion source, string code)
    {
        if (source.ItmApproach is null || source.Code == code) return true;
        return source.ItmSectionCode is { } section && source.Level is >= 1 and < 9 &&
            IsApproach(source.ItmApproach) && code == SuggestedCode(section, source.Level + 1, source.ItmApproach);
    }

    public static string WithApproach(string name, string approach)
    {
        if (!IsApproach(approach)) throw new ArgumentException("Approche ITM/IEM invalide.");
        var trimmed = name.Trim();
        foreach (var suffix in new[] { " (APC)", " (APO)" })
            if (trimmed.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) trimmed = trimmed[..^suffix.Length].TrimEnd();
        return $"{trimmed} ({approach})";
    }
}

/// <summary>Un programme approuvé, référencé par document/version ; aucune donnée fictive en production.</summary>
public sealed record ItmProgramCourse(int Number, string Name, decimal Coefficient, decimal Hours, decimal MaxScore,
    CourseSemester Semester, string? Type = null);
public sealed record ItmProgram(string SectionCode, int Level, string Approach, string Source, string Version, IReadOnlyList<ItmProgramCourse> Courses);

public static class ItmPrograms
{
    // Transcription des documents APO et APC transmis par le propriétaire. HPR/HP retenu, pas le total planifié HPL.
    // APO : les horaires lisibles par compartiment priment ; valeurs masquées (fond noir, vacances/examens) ignorées.
    // S1 seul = S1, S2 seul = S2, les deux = annuel. Les heures visibles totalisent l'HPR de chaque cours.
    // Les sections/niveaux/approches sans poids renseigné restent vides ; pratique et SI n'ont pas de HPR dans les PDF APC.
    // ACC3/4 reprennent l'édition 2016-2017 du document fourni, sans prétention d'actualisation externe.
    public static IReadOnlyList<ItmProgram> Verified { get; } =
    [
        new("INF", 1, "APO", "PLANIFICATION ANNUELLE DES COURS ET STAGE APO.xls — feuille INF1, édition 2026-2027 (classeur fourni par le propriétaire)", "2026-2027",
        [
            Hpr(1, "Éducation civique", 15, CourseSemester.S2),
            Hpr(2, "Déontologie", 30, CourseSemester.S1),
            Hpr(3, "Éducation physique", 15, CourseSemester.S2),
            Hpr(4, "Pathologie générale", 45, CourseSemester.S2),
            Hpr(5, "Biologie", 30, CourseSemester.S1),
            Hpr(6, "Chimie générale", 30, CourseSemester.S1),
            Hpr(7, "Nutrition", 30, CourseSemester.S1),
            Hpr(8, "Technique de laboratoire", 15, CourseSemester.Annuel),
            Hpr(9, "Français", 60, CourseSemester.Annuel),
            Hpr(10, "Santé communautaire", 75, CourseSemester.Annuel),
            Hpr(11, "Micro - Para - Entomo", 75, CourseSemester.Annuel),
            Hpr(12, "Mathématiques appliquées", 30, CourseSemester.S1),
            Hpr(13, "Anatomie - Physiologie", 90, CourseSemester.Annuel),
            Hpr(14, "Technique professionnelle théorique et pratique", 150, CourseSemester.Annuel),
            Hpr(15, "Pharmacologie générale", 30, CourseSemester.S2),
            Hpr(16, "Psychologie générale", 30, CourseSemester.S1),
            Hpr(17, "Travaux personnels", 30, CourseSemester.Annuel),
            Hpr(18, "Stages", 240, CourseSemester.Annuel, "Stage"),
        ]),
        new("INF", 2, "APO", "PLANIFICATION ANNUELLE DES COURS ET STAGE APO.xls — feuille INF2, édition 2026-2027 (classeur fourni par le propriétaire)", "2026-2027",
        [
            Hpr(1, "Éducation civique", 15, CourseSemester.S2),
            Hpr(2, "Éducation physique", 15, CourseSemester.S1),
            Hpr(3, "Français", 30, CourseSemester.S1),
            Hpr(4, "Santé communautaire", 45, CourseSemester.S1),
            Hpr(5, "Technique de laboratoire", 30, CourseSemester.S2),
            Hpr(6, "Pharmacologie spéciale", 75, CourseSemester.Annuel),
            Hpr(7, "Technique professionnelle et théorique", 90, CourseSemester.Annuel),
            Hpr(8, "Pathologie interne I", 45, CourseSemester.S1),
            Hpr(9, "Pathologie chirurgicale", 45, CourseSemester.Annuel),
            Hpr(10, "Pathologie infectieuse et parasitaire", 30, CourseSemester.S1),
            Hpr(11, "Mathématiques appliquées", 30, CourseSemester.S1),
            Hpr(12, "Sociologie / Anthropologie", 30, CourseSemester.S2),
            Hpr(13, "Chimie", 30, CourseSemester.S2),
            Hpr(14, "Déontologie", 15, CourseSemester.S2),
            Hpr(15, "Travaux personnels", 30, CourseSemester.Annuel),
            Hpr(16, "Stage", 440, CourseSemester.Annuel, "Stage"),
        ]),
        new("INF", 3, "APO", "PLANIFICATION ANNUELLE DES COURS ET STAGE APO.xls — feuille INF3, édition 2026-2027 (classeur fourni par le propriétaire)", "2026-2027",
        [
            Hpr(1, "Éthique", 15, CourseSemester.S1),
            Hpr(2, "Psychiatrie", 30, CourseSemester.S1),
            Hpr(3, "Administration", 30, CourseSemester.S1),
            Hpr(4, "Puériculture - Pédiatrie", 60, CourseSemester.Annuel),
            Hpr(5, "Santé communautaire", 30, CourseSemester.S1),
            Hpr(6, "Technique professionnelle (théorie et pratique)", 60, CourseSemester.Annuel),
            Hpr(7, "Recherche bibliographique", 30, CourseSemester.S2),
            Hpr(8, "Nutrition et diététique", 30, CourseSemester.S2),
            Hpr(9, "Pathologie interne II", 30, CourseSemester.S1),
            Hpr(10, "Pathologie infectieuse et parasitaire II", 30, CourseSemester.S2),
            Hpr(11, "Pathologie en spécialité", 30, CourseSemester.S2),
            Hpr(12, "Gynéco - Obstétrique", 75, CourseSemester.Annuel),
            Hpr(13, "Travaux personnels", 30, CourseSemester.Annuel),
            Hpr(14, "Stages", 480, CourseSemester.Annuel, "Stage"),
        ]),
        new("ACC", 3, "APO", "PLANIFICATION ANNUELLE DES COURS ET STAGE APO.xls — feuille ACC3, édition 2016-2017 (classeur fourni par le propriétaire)", "2016-2017",
        [
            Hpr(1, "Français", 30, CourseSemester.S1),
            Hpr(2, "Anglais", 15, CourseSemester.S2),
            Hpr(3, "Informatique", 15, CourseSemester.S1),
            Hpr(4, "Psychologie spéciale", 15, CourseSemester.Annuel),
            Hpr(5, "Promotion de la santé", 45, CourseSemester.S1),
            Hpr(6, "Santé de la reproduction", 45, CourseSemester.Annuel),
            Hpr(7, "Éthique", 15, CourseSemester.S1),
            Hpr(8, "Démarche de l’utilisation des ordinogrammes", 30, CourseSemester.Annuel),
            Hpr(9, "Pédiatrie", 45, CourseSemester.Annuel),
            Hpr(10, "Gynécologie", 30, CourseSemester.S1),
            Hpr(11, "Management / Gestion", 30, CourseSemester.S1),
            Hpr(12, "Nursing obstétrical", 45, CourseSemester.Annuel),
            Hpr(13, "Obstétrique", 60, CourseSemester.Annuel),
            Hpr(14, "Stage", 504, CourseSemester.Annuel, "Stage"),
        ]),
        new("ACC", 4, "APO", "PLANIFICATION ANNUELLE DES COURS ET STAGE APO.xls — feuille ACC4, édition 2016-2017 (classeur fourni par le propriétaire)", "2016-2017",
        [
            Hpr(1, "Français", 30, CourseSemester.S1),
            Hpr(2, "Informatique", 30, CourseSemester.S1),
            Hpr(3, "Droit et santé", 30, CourseSemester.S1),
            Hpr(4, "Promotion de la santé", 30, CourseSemester.S1),
            Hpr(5, "Santé de la reproduction", 30, CourseSemester.S1),
            Hpr(6, "Pédiatrie", 30, CourseSemester.S1),
        ]),
        new("ACC", 1, "APC", "PLANIFICATION _ ACC 1 _ 2026_2027_042439.pdf — édition 2026-2027 (document fourni par le propriétaire)", "2026-2027",
        [
            Hpr(1, "Communication en santé I", 30, CourseSemester.S1),
            Hpr(2, "Informatique I", 30, CourseSemester.S1),
            Hpr(3, "Français appliqué I", 60, CourseSemester.S1),
            Hpr(4, "Anglais I", 15, CourseSemester.S2),
            Hpr(5, "Psychologie générale", 30, CourseSemester.S1),
            Hpr(6, "Éducation à la citoyenneté", 15, CourseSemester.S1),
            Hpr(7, "Introduction aux S.S.P.", 45, CourseSemester.S1),
            Hpr(8, "Nutrition I", 45, CourseSemester.S1),
            Hpr(9, "Épidémiologie I", 30, CourseSemester.S1),
            Hpr(10, "Anatomie et physiologie", 90, CourseSemester.S1),
            Hpr(11, "Ergonomie et kiné", 30, CourseSemester.S2),
            Hpr(12, "Embryologie", 30, CourseSemester.S1),
            Hpr(13, "Pathologie I", 30, CourseSemester.S2),
            Hpr(14, "Pharmacologie I", 30, CourseSemester.S2),
            Hpr(15, "Micro-Para et Entomologie", 45, CourseSemester.S1),
            Hpr(16, "Hygiène et prévention I", 45, CourseSemester.S1),
            Hpr(17, "Mathématiques appliquées", 30, CourseSemester.S2),
            Hpr(18, "Technique de soins", 90, CourseSemester.S1),
            Hpr(19, "Chimie organique", 30, CourseSemester.S2),
            Hpr(20, "Statistique descriptive", 30, CourseSemester.S1),
            Hpr(21, "Sociologie / Anthropologie", 30, CourseSemester.S1),
            Hpr(22, "Déontologie", 15, CourseSemester.S1),
            Hpr(23, "Administration", 15, CourseSemester.S2),
            Hpr(24, "Stages", 320, CourseSemester.Annuel, "Stage"),
        ]),
        new("ACC", 2, "APC", "PLANIFICATION _ ACC_ 2 _ 2026_2027_043446.pdf — édition 2026-2027 (document fourni par le propriétaire)", "2026-2027",
        [
            Hpr(1, "Anglais II", 15, CourseSemester.S2),
            Hpr(2, "Informatique II", 15, CourseSemester.S1),
            Hpr(3, "Français appliqué II", 30, CourseSemester.S1),
            Hpr(4, "Mathématiques appliquées", 30, CourseSemester.S2),
            Hpr(5, "Épidémiologie II", 30, CourseSemester.S1),
            Hpr(6, "Communication en santé II", 30, CourseSemester.S1),
            Hpr(7, "Santé de la reproduction", 45, CourseSemester.S1),
            Hpr(8, "Ergonomie et kiné obstétricale", 30, CourseSemester.S2),
            Hpr(9, "Psychologie II", 30, CourseSemester.S1),
            Hpr(10, "Pathologie et soins II", 60, CourseSemester.S1),
            Hpr(11, "Pharmacologie II", 60, CourseSemester.S1),
            Hpr(12, "Technique de soins II", 60, CourseSemester.S1),
            Hpr(13, "Puériculture", 45, CourseSemester.S1),
            Hpr(14, "Hygiène et prévention II", 45, CourseSemester.S1),
            Hpr(15, "Nursing obstétrical", 45, CourseSemester.S1),
            Hpr(16, "Biochimie", 30, CourseSemester.S2),
            Hpr(17, "Obstétrique I", 45, CourseSemester.S1),
            Hpr(18, "Nutrition II", 30, CourseSemester.S1),
            Hpr(19, "Éthique", 15, CourseSemester.S1),
            Hpr(20, "Gestion I", 30, CourseSemester.S1),
            Hpr(21, "Stages", 480, CourseSemester.Annuel, "Stage"),
        ]),
        new("ACC", 3, "APC", "PLANIFICATION _ ACC_ 3 _ 2026_2027_044447.pdf — édition 2026-2027 (document fourni par le propriétaire)", "2026-2027",
        [
            Hpr(1, "Français III", 30, CourseSemester.S1),
            Hpr(2, "Anglais III", 15, CourseSemester.S2),
            Hpr(3, "Informatique III", 30, CourseSemester.S1),
            Hpr(4, "Santé mentale périnatale", 30, CourseSemester.S1),
            Hpr(5, "Communication en santé III", 30, CourseSemester.S1),
            Hpr(6, "Santé de la reproduction II", 30, CourseSemester.S1),
            Hpr(7, "Déontologie II", 15, CourseSemester.S1),
            Hpr(8, "Démarche de l’utilisation des ordinogrammes", 30, CourseSemester.S1),
            Hpr(9, "Pédiatrie et soins", 45, CourseSemester.S1),
            Hpr(10, "Gynécologie et soins", 30, CourseSemester.S1),
            Hpr(11, "Gestion II", 30, CourseSemester.S1),
            Hpr(12, "Nursing obstétrical", 45, CourseSemester.S1),
            Hpr(13, "Droit, santé et genre", 30, CourseSemester.S1),
            Hpr(14, "Nutrition III", 30, CourseSemester.S1),
            Hpr(15, "Obstétrique III", 60, CourseSemester.S1),
            Hpr(16, "Pharmacologie III", 30, CourseSemester.S2),
            Hpr(17, "Kiné et réadaptation", 30, CourseSemester.S2),
            Hpr(18, "Stages", 600, CourseSemester.Annuel, "Stage"),
        ]),
        new("INF", 2, "APC", "PLANIFICATION _INF 2 _ 2026_2027_035845.pdf — édition 2026-2027 (document fourni par le propriétaire)", "2026-2027",
        [
            Hpr(1, "Communication en santé II", 30, CourseSemester.S1),
            Hpr(2, "Informatique II", 30, CourseSemester.S1),
            Hpr(3, "Français appliqué II", 30, CourseSemester.S1),
            Hpr(4, "Anglais II", 30, CourseSemester.S2),
            Hpr(5, "Éthique I", 15, CourseSemester.S2),
            Hpr(6, "Psychologie II", 30, CourseSemester.S2),
            Hpr(7, "Pharmacologie II", 60, CourseSemester.S1),
            Hpr(8, "Pathologies II", 90, CourseSemester.S1),
            Hpr(9, "Épidémiologie II", 30, CourseSemester.S1),
            Hpr(10, "Santé de la reproduction I", 30, CourseSemester.S1),
            Hpr(11, "Hygiène et prévention II", 45, CourseSemester.S1),
            Hpr(12, "Mathématiques appliquées", 15, CourseSemester.S1),
            Hpr(13, "Nutrition II", 30, CourseSemester.S2),
            Hpr(14, "Ergonomie et manutention II", 30, CourseSemester.S2),
            Hpr(15, "Obstétrique I", 30, CourseSemester.S1),
            Hpr(16, "Techniques de soins II", 75, CourseSemester.S1),
            Hpr(17, "Puériculture I", 30, CourseSemester.S1),
            Hpr(18, "Sémiologie", 15, CourseSemester.S1),
            Hpr(19, "Gestion I", 30, CourseSemester.S1),
            Hpr(20, "Biochimie II", 15, CourseSemester.S2),
            Hpr(21, "Démarche d’utilisation des ordinogrammes", 30, CourseSemester.S1),
            Hpr(22, "Stages", 480, CourseSemester.Annuel, "Stage"),
        ]),
    ];

    // ITM : maxima = coefficient × 10. La délibération additionne les maxima ;
    // Cours et notes utilise séparément le coefficient, sans double pondération.
    private static ItmProgramCourse Hpr(int number, string name, decimal hpr, CourseSemester semester = CourseSemester.Annuel, string? type = null) =>
        new(number, name, hpr / 10m, hpr, hpr, semester, type);
    public static ItmProgram? Find(string? section, int level, string? approach) =>
        Verified.SingleOrDefault(p => p.SectionCode == section && p.Level == level && p.Approach == approach);

    public static IReadOnlyList<Course> Build(Promotion promotion, ItmProgram program)
    {
        if (promotion.ItmSectionCode != program.SectionCode || promotion.Level != program.Level || promotion.ItmApproach != program.Approach ||
            ItmConfiguration.FindSection(program.SectionCode) is null || !ItmConfiguration.IsApproach(program.Approach) ||
            string.IsNullOrWhiteSpace(program.Source) || program.Source.Length > 500 ||
            string.IsNullOrWhiteSpace(program.Version) || program.Version.Length > 120 || program.Courses.Count == 0)
            throw new DomainException("programme", "Le programme doit correspondre exactement à la section, au niveau et à l’approche, avec une source vérifiée.");
        var numbers = new HashSet<int>();
        var names = new HashSet<string>();
        var items = new List<Course>();
        foreach (var row in program.Courses)
        {
            var number = TeachingRules.Number(row.Number);
            var name = TeachingRules.Name(row.Name);
            if (!numbers.Add(number) || !names.Add(TextKey.Normalize(name)))
                throw new DomainException("programme", "Le programme contient un cours en double.");
            if (!Enum.IsDefined(row.Semester) || (row.Type?.Length ?? 0) > 120)
                throw new DomainException("programme", "Type de cours ou semestre invalide.");
            PedagogicalCalendarRules.RequireCourse(InstitutionProfiles.ItmIm, row.Semester);
            items.Add(new Course { AcademicYearId = promotion.AcademicYearId, PromotionId = promotion.Id, Number = number,
                Name = name, Coefficient = TeachingRules.Coefficient(row.Coefficient),
                Hours = TeachingRules.Positive(row.Hours, "Le volume horaire"), MaxScore = TeachingRules.MaxScore(row.MaxScore),
                Semester = row.Semester, ProgramType = string.IsNullOrWhiteSpace(row.Type) ? null : row.Type.Trim() });
        }
        return items;
    }
}
