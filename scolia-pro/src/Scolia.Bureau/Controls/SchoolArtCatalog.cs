using Scolia.Domain.School;

namespace Scolia.Bureau.Controls;

/// <summary>Illustration éditoriale locale, sans donnée d'un établissement réel.</summary>
internal sealed record SchoolArt(string File, string Caption);

/// <summary>Catalogue strict : aucune image n'est choisie à partir du profil implicite métier.</summary>
internal static class SchoolArtCatalog
{
    private static readonly SchoolArt Nursery = new("school-04.jpg", "Apprendre par la découverte");
    private static readonly SchoolArt Classroom = new("school-01.jpg", "Apprendre ensemble");
    private static readonly SchoolArt Campus = new("school-03.jpg", "Grandir dans la vie scolaire");
    private static readonly SchoolArt MedicalClass = new("nursing-class.jpg", "Apprendre les soins");
    private static readonly SchoolArt MedicalLab = new("nursing-lab.jpg", "Se former aux gestes techniques");
    private static readonly SchoolArt MedicalCampus = new("nursing-campus.jpg", "Construire un parcours médical");
    private static readonly SchoolArt University = new("school-02.jpg", "Étudier et progresser");
    private static readonly SchoolArt Graduates = new("graduates-campus.jpg", "Préparer la réussite universitaire");

    private static readonly IReadOnlyList<SchoolArt> NurseryOnly = [Nursery];
    private static readonly IReadOnlyList<SchoolArt> School = [Classroom, Campus];
    private static readonly IReadOnlyList<SchoolArt> Complex = [Classroom, Campus, Nursery];
    private static readonly IReadOnlyList<SchoolArt> Medical = [MedicalClass, MedicalLab, MedicalCampus];
    private static readonly IReadOnlyList<SchoolArt> Higher = [University, Graduates];

    public static IReadOnlyList<SchoolArt> For(string? verifiedProfile) => verifiedProfile switch
    {
        InstitutionProfiles.Maternelle => NurseryOnly,
        InstitutionProfiles.Primaire or InstitutionProfiles.Secondaire => School,
        InstitutionProfiles.ComplexeScolaire => Complex,
        InstitutionProfiles.ItmIm or InstitutionProfiles.ItmIem => Medical,
        InstitutionProfiles.SuperieurLmd => Higher,
        _ => [],
    };

    public static string HeadingFor(string? verifiedProfile) => verifiedProfile switch
    {
        InstitutionProfiles.Maternelle or InstitutionProfiles.Primaire or InstitutionProfiles.Secondaire
            or InstitutionProfiles.ComplexeScolaire => "Vie scolaire",
        InstitutionProfiles.ItmIm or InstitutionProfiles.ItmIem => "Formation médicale",
        InstitutionProfiles.SuperieurLmd => "Vie universitaire",
        _ => string.Empty,
    };

    public static SchoolArt? PreviewFor(string? verifiedProfile)
    {
        var images = For(verifiedProfile);
        return images.Count == 0 ? null : images[0];
    }

    public static Uri AssetUri(SchoolArt art) => new($"avares://SCOLIA/Assets/SchoolCarousel/{art.File}");
}
