using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CylWin;

/// <summary>
/// As preferências do Cyl Win em %APPDATA%\CylWin\config.json:
///   "pinned": a barra fica fixa (não esconde)
///   "googleIcsUrls": endereços secretos iCal do Google Agenda (ou de outra agenda .ics)
/// </summary>
public static class Config
{
    public static string Folder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CylWin");

    public static string FilePath { get; } = Path.Combine(Folder, "config.json");

    private static JsonObject Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonNode.Parse(File.ReadAllText(FilePath)) is JsonObject o) return o;
        }
        catch { /* arquivo com erro de digitação: usa o padrão sem apagar o do usuário */ }
        return new JsonObject();
    }

    /// <summary>Cria o arquivo com os campos vazios se ainda não existir.</summary>
    public static void EnsureFile()
    {
        if (File.Exists(FilePath)) return;
        Directory.CreateDirectory(Folder);
        var o = new JsonObject { ["pinned"] = false, ["googleIcsUrls"] = new JsonArray() };
        File.WriteAllText(FilePath, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
    }

    public static bool Pinned
    {
        get => Load()["pinned"] is JsonValue v && v.TryGetValue(out bool b) && b;
        set
        {
            try
            {
                Directory.CreateDirectory(Folder);
                var o = Load();
                if (o["googleIcsUrls"] is null) o["googleIcsUrls"] = new JsonArray();
                o["pinned"] = value;
                File.WriteAllText(FilePath, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            }
            catch { }
        }
    }

    public static List<string> GoogleIcsUrls
    {
        get
        {
            if (Load()["googleIcsUrls"] is not JsonArray arr) return new();
            return arr.Select(x => x?.GetValue<string>() ?? "")
                .Select(s => s.Trim())
                .Where(s => s.StartsWith("https://") || s.StartsWith("http://") || s.StartsWith("webcal://"))
                .ToList();
        }
    }
}
