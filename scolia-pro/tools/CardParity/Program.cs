using System.Text.Json;
using Scolia.Application.Abstractions;
using Scolia.Infrastructure.Documents;

if (args.Length != 1) throw new ArgumentException("Fixture directory required");
var dir = Path.GetFullPath(args[0]);
using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "fixture.json")));
var root = json.RootElement;
string Get(JsonElement obj, string key) => obj.GetProperty(key).GetString() ?? "";
var h = root.GetProperty("header");
var header = new SchoolCardHeader(Get(h, "country"), Get(h, "ministry"), Get(h, "direction"), Get(h, "division"),
    Get(h, "city_zone"), Get(h, "institute"), Get(h, "address"), File.ReadAllBytes(Path.Combine(dir, "logo.png")),
    Get(h, "phone"), Get(h, "email"), Get(h, "website"), null);
var cards = root.GetProperty("cards").EnumerateArray().Select(c => new CardItem(Get(c, "nom"), Get(c, "postnom"), Get(c, "prenom"),
    Get(c, "promotion"), Get(c, "color"), Get(c, "qr"), Get(c, "anonymous_code"))).ToList();
var document = new CardDocument(header, Get(root, "session"), Get(root, "year"), cards);
File.WriteAllBytes(Path.Combine(dir, "native.pdf"), new DocumentService().StudentCards(document));
Console.WriteLine("Native card generator: " + DocumentService.CardGeneratorId);
