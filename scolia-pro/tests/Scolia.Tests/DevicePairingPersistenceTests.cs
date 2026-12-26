using Scolia.Api.Security;

namespace Scolia.Tests;

public sealed class DevicePairingPersistenceTests
{
    [Fact]
    public void Une_ecriture_de_registre_echouee_ne_consomme_pas_le_ticket()
    {
        var directory = Path.Combine(Path.GetTempPath(), "scolia-pairing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var registry = new DevicePairingRegistry(directory);
            var invite = registry.Invite(Guid.NewGuid(), "stamp-test");
            var keyDirectory = Path.Combine(directory, "cles");
            File.WriteAllText(keyDirectory, "obstacle de test");
            Assert.ThrowsAny<IOException>(() => registry.Redeem(invite.Token, "poste-fictif", "Test"));
            Assert.Empty(registry.ListAll());
            File.Delete(keyDirectory);
            var granted = registry.Redeem(invite.Token, "poste-fictif", "Test");
            Assert.NotNull(granted);
            Assert.Single(registry.ListAll());
            Assert.Null(registry.Redeem(invite.Token, "autre-poste", "Test"));
            Assert.Single(new DevicePairingRegistry(directory).ListAll());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
