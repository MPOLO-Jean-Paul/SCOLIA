using Scolia.Domain.Common;

namespace Scolia.Domain.School;

/// <summary>Choix administratifs bornés, sans signature, sceau ni titre personnel inventé.</summary>
public static class SchoolDocumentPresentation
{
    public static string YearLabel(string? profile) => profile == InstitutionProfiles.SuperieurLmd ? "Année académique" : "Année scolaire";
    public static string ClassLabel(string? profile) => InstitutionProfiles.UsesSchoolCycles(profile) ? "Classe" : "Promotion";

    public static IReadOnlyList<(string Code, string Label)> Signatories(string? profile) =>
        [("responsable", "Responsable habilité"),
         ("direction", profile == InstitutionProfiles.SuperieurLmd ? "Autorité académique habilitée" : "Direction de l'établissement"),
         ("secretariat", profile == InstitutionProfiles.SuperieurLmd ? "Secrétariat académique habilité" : "Secrétariat habilité")];

    public static IReadOnlyList<(string Code, string Label)> Purposes { get; } =
        [("general", "À toute fin administrative utile"), ("bourse", "Dossier de bourse"),
         ("transfert", "Dossier de transfert"), ("administratif", "Démarche administrative")];

    public static string Signatory(string? profile, string? code) => Select(Signatories(profile), code ?? "responsable", "signataire");
    public static string Purpose(string? code) => Select(Purposes, code ?? "general", "destination");

    private static string Select(IReadOnlyList<(string Code, string Label)> choices, string code, string field)
    {
        foreach (var item in choices)
            if (item.Code == code) return item.Label;
        throw new DomainException("document", $"Choix de {field} non reconnu.");
    }
}
