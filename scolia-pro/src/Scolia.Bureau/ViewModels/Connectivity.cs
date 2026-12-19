using Material.Icons;
using Scolia.Bureau.Infrastructure;

namespace Scolia.Bureau.ViewModels;

/// <summary>Réseau scolaire et paramètres de liaison du client SCOLIA.</summary>
public sealed class ConnectivityPage : PageViewModel
{
    public ConnectivityPage(ShellViewModel shell) : base(shell)
    {
        Action("Portail de l’établissement", MaterialIconKind.Web, () => shell.OpenSchoolPortalAsync(attendance: false));
        OpenNetwork = new AsyncCommand(() => shell.Run(() => shell.Open(() => new NetworkHubPage(shell))));
        OpenConsole = new AsyncCommand(() => shell.Run(() => shell.Open(() => new ClientAccessPage(shell))));
    }

    public override string Title => "Connectivité";
    public override string Subtitle => "Réseau scolaire et paramètres client";
    public override MaterialIconKind Glyph => MaterialIconKind.LanConnect;
    public AsyncCommand OpenNetwork { get; }
    public AsyncCommand OpenConsole { get; }
    public override Task LoadAsync() => Task.CompletedTask;
}

/// <summary>L'établissement saisit son invitation ici, sans ouvrir l'administration JP-Services.</summary>
public sealed class ClientAccessPage(ShellViewModel shell) : PageViewModel(shell)
{
    public override string Title => "Paramètres client";
    public override string Subtitle => "Invitation et liaison de l’établissement à JP-Services";
    public override MaterialIconKind Glyph => MaterialIconKind.ShieldAccountOutline;
    public SchoolLicenseViewModel License => Shell.License;
    public override Task LoadAsync() => License.RefreshAsync();
}
