namespace Scolia.Api;

/// <summary>Exclusion mutuelle entre processus utilisant exactement le même stockage.
/// Ce verrou local ne doit jamais être présenté comme un consensus inter-machines.</summary>
public sealed class DataDirectoryLease : IDisposable
{
    private readonly FileStream file;
    public DataDirectoryLease(string directory)
    {
        Directory.CreateDirectory(directory);
        try
        {
            // Ne jamais supprimer ce fichier : une suppression pourrait créer un second inode
            // alors qu'un autre processus possède encore le premier verrou.
            file = new FileStream(Path.Combine(directory, ".serveur-verrou"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException("Un serveur SCOLIA utilise déjà ce dossier, ou son verrou est indisponible. Arrêtez l'autre instance avant de continuer.", ex);
        }
    }

    public void Dispose() => file.Dispose();
}
