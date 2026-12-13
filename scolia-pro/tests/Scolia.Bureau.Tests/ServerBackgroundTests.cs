using Scolia.Bureau;
using Xunit;

namespace Scolia.Bureau.Tests;

/// <summary>
/// Un processus serveur lancé par SCOLIA ne doit pas disparaître parce que la
/// fenêtre est réduite ou verrouillée. Seul un arrêt voulu / un changement
/// de mode désactive la reprise ; les tests sont indépendants de Windows.
/// </summary>
public sealed class ServerBackgroundTests
{
    [Theory]
    [InlineData(true, false, false, true)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, false, false)]
    [InlineData(false, false, false, false)]
    [InlineData(false, true, true, false)]
    public void Le_surveilleur_relance_seulement_un_serveur_attendu_mais_arrete(
        bool configuredAsServer, bool intentionalStop, bool processAlive, bool expected)
    {
        Assert.Equal(expected, ServerProcess.ShouldRestore(configuredAsServer, intentionalStop, processAlive));
    }

    [Fact]
    public void Installateur_sans_executable_serveur_donne_un_echec_immediat()
    {
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "SCOLIA-Serveur.exe");
        var server = new ServerProcess(5080, missing, () => false);
        try
        {
            server.Start();
            Assert.Contains("introuvable", server.StartFailure);
            Assert.Contains("installation Windows complète", server.Diagnostic);
        }
        finally { server.Stop(); }
    }

    [Fact]
    public void Service_windows_installe_ne_lance_pas_un_deuxieme_serveur()
    {
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "SCOLIA-Serveur.exe");
        var server = new ServerProcess(5080, missing, () => true);
        try
        {
            server.Start();
            Assert.Null(server.StartFailure);
            Assert.Contains("services.msc", server.Diagnostic);
        }
        finally { server.Stop(); }
    }

    [Fact]
    public void Mode_serveur_et_fenetre_reduite_n_impliquent_jamais_un_arret()
    {
        // Le watchdog ne lit aucun état de fenêtre ; l'hébergement continue
        // sous le contrôle du processus (ou du service Windows) tant qu'il est attendu.
        Assert.False(ServerProcess.ShouldRestore(configuredAsServer: true,
            intentionalStop: false, processAlive: true));
        Assert.True(ServerProcess.ShouldRestore(configuredAsServer: true,
            intentionalStop: false, processAlive: false));
    }
}
