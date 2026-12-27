using Scolia.Application.Abstractions;
using Scolia.Domain.Students;

namespace Scolia.Infrastructure.Documents;

/// <summary>Carte d'identité scolaire distincte de l'examen. Même grille ID-1 et même en-tête,
/// mais aucun QR, aucune référence technique ni code anonyme.</summary>
public static class IdentityCardDesign
{
    public const string Ink = "#243B64";
    public const string BodyInk = "#202B3C";
    public const string PhotoFill = "#F0F3F7";
    public const string PhotoBorder = "#A7B3C4";
    // A4 portrait : le bord gauche du verso est le miroir exact du bord droit du recto.
    public static float LeftMarginMm(bool back) => back
        ? 210f - StudentCardRules.MarginMm - (2 * StudentCardRules.CardWidthMm + StudentCardRules.ColumnGapMm)
        : StudentCardRules.MarginMm;
    // Formule officielle demandée par l'établissement : conserver mot pour mot.
    public static IReadOnlyList<string> AssistanceLines { get; } =
    [
        "Les autorités tant civiles, policières que militaires",
        "sont priées de porter assistance au porteur",
        "de la présente carte."
    ];
    public static IReadOnlyList<string> RestitutionLines { get; } =
    [
        "En cas de perte, veuillez restituer cette carte",
        "au secrétariat de l’établissement."
    ];
    public const float AssistanceTopMm = 22.6f;
    public const float AssistanceStepMm = 3.65f;
    public const float AssistancePt = 7.5f;
    public const float RestitutionTopMm = 34f;
    public const float RestitutionStepMm = 2.8f;
    public const float RestitutionPt = 6.8f;
    public const float BackYearTopMm = 39.2f;
    public const float BackYearHeightMm = 3.1f;
    public const float SealTopMm = 42.5f;
    public const float SealHeightMm = 7.4f;
    public static bool Emphasized(int field) => field is 0 or 2 or 4;
    public const float TitleTopMm = 16.8f;
    public const float TitleHeightMm = 5.2f;
    public const float TitlePt = 11.4f;
    public const float YearTopMm = 22.2f;
    public const float YearHeightMm = 3.7f;
    public const float YearPt = 7.8f;
    public const float FieldsLeftMm = 5.5f;
    public const float FieldsTopMm = 27f;
    public const float FieldHeightMm = 4.15f;
    public const float FieldStepMm = 4.5f;
    public const float FieldPt = 8f;
    public const float PhotoWidthMm = 16f;
    public const float PhotoHeightMm = 20.6f;
    public const float PhotoTopMm = 27f;
    public static float PhotoLeftMm => StudentCardRules.CardWidthMm - PhotoWidthMm - 4.1f;
    public static float FieldsWidthMm(bool photo) => (photo ? PhotoLeftMm - 2f : StudentCardRules.CardWidthMm - 4f) - FieldsLeftMm;
    public static string Title(StudentCardKind kind) => kind == StudentCardKind.UniversityIdentity ? "CARTE D'ÉTUDIANT" : "CARTE D'ÉLÈVE";
    public static string Year(CardDocument document) =>
        (document.Kind == StudentCardKind.UniversityIdentity ? "Année académique " : "Année scolaire ") + document.AcademicYear;
    public static IReadOnlyList<string> Fields(CardItem card) =>
    [
        "Nom : " + card.LastName,
        "Post-nom : " + (string.IsNullOrWhiteSpace(card.MiddleName) ? "—" : card.MiddleName),
        "Prénom : " + card.FirstName,
        "Promotion : " + card.Classe,
        "N° permanent : " + (string.IsNullOrWhiteSpace(card.PermanentNumber) ? "Non renseigné" : card.PermanentNumber)
    ];
}
