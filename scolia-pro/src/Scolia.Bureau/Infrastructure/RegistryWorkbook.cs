using System.IO.Compression;
using System.Xml;
using Scolia.Bureau.Api;

namespace Scolia.Bureau.Infrastructure;

internal static class RegistryWorkbook
{
    public static void RequirePaymentSheets(byte[] data)
    {
        try
        {
            using var stream = new MemoryStream(data, writable: false);
            using var workbook = new ZipArchive(stream, ZipArchiveMode.Read);
            using var manifest = workbook.GetEntry("xl/workbook.xml")?.Open() ?? throw new InvalidDataException();
            using var xml = XmlReader.Create(manifest, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                MaxCharactersInDocument = 256 * 1024,
            });
            var sheets = new HashSet<string>(StringComparer.Ordinal);
            while (xml.Read())
            {
                if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "sheet" &&
                    xml.NamespaceURI == "http://schemas.openxmlformats.org/spreadsheetml/2006/main" &&
                    xml.GetAttribute("name") is { } name) sheets.Add(name);
            }
            if (sheets.Contains("PAIEMENTS") && sheets.Contains("AFFECTATIONS")) return;
        }
        catch (Exception error) when (error is InvalidDataException or XmlException)
        {
            throw new ApiException("Le fichier reçu n’est pas un classeur SCOLIA valide.", 502);
        }
        throw new ApiException("Le serveur a fourni un classeur sans les paiements. Vérifiez que le serveur SCOLIA est à jour.", 409);
    }
}
