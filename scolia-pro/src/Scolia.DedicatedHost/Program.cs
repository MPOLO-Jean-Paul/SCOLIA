using Scolia.DedicatedHost;

try
{
    if (args is ["creer-liaison", var file, var relay])
    {
        DedicatedServer.CreateLink(file, relay);
        Console.WriteLine("Liaison créée dans un fichier privé. Gardez ce fichier dans le stockage protégé du service.");
        return 0;
    }
    if (args is ["servir", var data, var portText, var schoolText, var linkPath] &&
        int.TryParse(portText, System.Globalization.CultureInfo.InvariantCulture, out var port) && Guid.TryParse(schoolText, out var school))
    {
        await using var host = await DedicatedServer.StartAsync(data, port, school, linkPath);
        await host.WaitForShutdownAsync();
        return 0;
    }
    Console.Error.WriteLine("SCOLIA-Dedie creer-liaison <fichier privé absolu> <wss://relais/>\nSCOLIA-Dedie servir <dossier absolu> <port local> <GUID école> <fichier privé liaison>");
    return 2;
}
catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException or FormatException or System.Text.Json.JsonException)
{
    // Ne pas afficher les exceptions internes ou le fichier des secrets.
    Console.Error.WriteLine($"Serveur dédié non démarré : {ex.GetType().Name}. Vérifiez le dossier privé, l'identité de l'école et la configuration du service.");
    return 1;
}
