using Material.Icons;
using Scolia.Bureau.Infrastructure;

namespace Scolia.Bureau.ViewModels;

/// <summary>Deux destinations distinctes : le réseau scolaire et la console JP-Services.</summary>
public sealed class ConnectivityPage : PageViewModel
{
    public const string ConsoleUrl = "https://console.jp-services.org/console";

    public ConnectivityPage(ShellViewModel shell) : base(shell)
    {
        OpenNetwork = new AsyncCommand(() => shell.Run(() => shell.Open(() => new NetworkHubPage(shell))));
        OpenConsole = new RelayCommand(() => Files.Open(ConsoleUrl));
    }

    public override string Title => "Connectivité";
    public override string Subtitle => "Réseau scolaire et administration";
    public override MaterialIconKind Glyph => MaterialIconKind.LanConnect;
    public AsyncCommand OpenNetwork { get; }
    public RelayCommand OpenConsole { get; }
    public override Task LoadAsync() => Task.CompletedTask;
}
