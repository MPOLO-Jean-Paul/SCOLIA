using Scolia.Domain.Common;
using Scolia.Domain.School;

namespace Scolia.Tests;

public sealed class SchoolDocumentPresentationTests
{
    [Theory]
    [InlineData(InstitutionProfiles.ItmIm, "Année scolaire", "Promotion", "Direction de l'établissement")]
    [InlineData(InstitutionProfiles.Maternelle, "Année scolaire", "Classe", "Direction de l'établissement")]
    [InlineData(InstitutionProfiles.Primaire, "Année scolaire", "Classe", "Direction de l'établissement")]
    [InlineData(InstitutionProfiles.Secondaire, "Année scolaire", "Classe", "Direction de l'établissement")]
    [InlineData(InstitutionProfiles.ComplexeScolaire, "Année scolaire", "Classe", "Direction de l'établissement")]
    [InlineData(InstitutionProfiles.SuperieurLmd, "Année académique", "Promotion", "Autorité académique habilitée")]
    public void Presentation_uses_the_real_school_profile(string profile, string year, string level, string role)
    {
        Assert.Equal(year, SchoolDocumentPresentation.YearLabel(profile));
        Assert.Equal(level, SchoolDocumentPresentation.ClassLabel(profile));
        Assert.Equal(role, SchoolDocumentPresentation.Signatory(profile, "direction"));
        Assert.Equal("Responsable habilité", SchoolDocumentPresentation.Signatory(profile, null));
        Assert.Equal("Dossier de bourse", SchoolDocumentPresentation.Purpose("bourse"));
        Assert.Throws<DomainException>(() => SchoolDocumentPresentation.Signatory(profile, "ministre"));
        Assert.Throws<DomainException>(() => SchoolDocumentPresentation.Purpose("validation inventée"));
    }
}
