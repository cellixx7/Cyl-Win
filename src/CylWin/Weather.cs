using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace CylWin;

/// <summary>
/// Clima pelo Open-Meteo (grátis, sem chave e sem conta). O lugar fica no config.json
/// ("weatherPlace", "weatherLat", "weatherLon"); o padrão é a Esplanada dos Ministérios, em Brasília.
/// Atualiza a cada 15 min e quando a internet volta. A última resposta fica em
/// %APPDATA%\CylWin\weather-cache.json, então sem internet aparece o último valor.
/// </summary>
public sealed class Weather
{
    // cliente só durante a busca (de 15 em 15 min): não fica um pool de conexões parado na memória
    private static string CachePath => Path.Combine(Config.Folder, "weather-cache.json");
    private DateTime _loadedAt = DateTime.MinValue;

    public sealed record Hour(DateTime Time, double Temp, int Code, int RainChance);
    public sealed record Day(DateTime Date, int Code, double Min, double Max, int RainChance);

    public bool HasData { get; private set; }
    public double Temp { get; private set; }
    public double FeelsLike { get; private set; }
    public int Code { get; private set; }
    public bool IsDay { get; private set; } = true;
    public int Humidity { get; private set; }
    public double Wind { get; private set; }
    public double Min { get; private set; }
    public double Max { get; private set; }
    public int RainChance { get; private set; }
    public List<Hour> Next { get; private set; } = new();
    public List<Day> Days { get; private set; } = new();
    public DateTime? Updated { get; private set; }

    /// <summary>Carrega o último clima salvo (para a caixinha já abrir com algo).</summary>
    public void LoadCache()
    {
        try
        {
            if (!File.Exists(CachePath)) return;
            if (Parse(File.ReadAllText(CachePath))) Updated = File.GetLastWriteTime(CachePath);
        }
        catch { }
    }

    public async Task<bool> RefreshAsync(bool force = false)
    {
        if (!force && DateTime.Now - _loadedAt < TimeSpan.FromMinutes(15)) return false;
        _loadedAt = DateTime.Now;
        try
        {
            var (lat, lon) = (Config.WeatherLat, Config.WeatherLon);
            string url = "https://api.open-meteo.com/v1/forecast" +
                $"?latitude={lat.ToString(CultureInfo.InvariantCulture)}&longitude={lon.ToString(CultureInfo.InvariantCulture)}" +
                "&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,wind_speed_10m,is_day" +
                "&hourly=temperature_2m,precipitation_probability,weather_code" +
                "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max" +
                "&timezone=America%2FSao_Paulo&forecast_days=6";
            string json;
            using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) }) json = await http.GetStringAsync(url);
            if (!Parse(json)) throw new InvalidDataException();
            Updated = DateTime.Now;
            try
            {
                Directory.CreateDirectory(Config.Folder);
                File.WriteAllText(CachePath, json, new UTF8Encoding(false));
            }
            catch { }
            return true;
        }
        catch
        {
            _loadedAt = DateTime.Now - TimeSpan.FromMinutes(13); // sem internet: tenta de novo em 2 min
            return false;
        }
    }

    private static int Int(JsonElement e) => e.ValueKind == JsonValueKind.Number ? (int)Math.Round(e.GetDouble()) : 0;

    private bool Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var cur = root.GetProperty("current");
            double temp = cur.GetProperty("temperature_2m").GetDouble();
            double feels = cur.GetProperty("apparent_temperature").GetDouble();
            int code = Int(cur.GetProperty("weather_code"));
            bool day = Int(cur.GetProperty("is_day")) == 1;
            int hum = Int(cur.GetProperty("relative_humidity_2m"));
            double wind = cur.GetProperty("wind_speed_10m").GetDouble();

            var daily = root.GetProperty("daily");
            var dTimes = daily.GetProperty("time");
            var days = new List<Day>();
            for (int i = 0; i < dTimes.GetArrayLength(); i++)
            {
                days.Add(new Day(
                    DateTime.Parse(dTimes[i].GetString()!, CultureInfo.InvariantCulture),
                    Int(daily.GetProperty("weather_code")[i]),
                    daily.GetProperty("temperature_2m_min")[i].GetDouble(),
                    daily.GetProperty("temperature_2m_max")[i].GetDouble(),
                    Int(daily.GetProperty("precipitation_probability_max")[i])));
            }

            // as próximas 6 horas cheias
            var hourly = root.GetProperty("hourly");
            var times = hourly.GetProperty("time");
            var next = new List<Hour>();
            for (int i = 0; i < times.GetArrayLength() && next.Count < 6; i++)
            {
                var t = DateTime.Parse(times[i].GetString()!, CultureInfo.InvariantCulture);
                if (t <= DateTime.Now) continue;
                next.Add(new Hour(t, hourly.GetProperty("temperature_2m")[i].GetDouble(),
                    Int(hourly.GetProperty("weather_code")[i]), Int(hourly.GetProperty("precipitation_probability")[i])));
            }

            var today = days.FirstOrDefault(d => d.Date.Date == DateTime.Today) ?? days.FirstOrDefault();
            (Temp, FeelsLike, Code, IsDay, Humidity, Wind) = (temp, feels, code, day, hum, wind);
            (Min, Max, RainChance) = today is null ? (temp, temp, 0) : (today.Min, today.Max, today.RainChance);
            Next = next;
            Days = days.Where(d => d.Date.Date > DateTime.Today).Take(5).ToList();
            HasData = true;
            return true;
        }
        catch { return false; }
    }

    /// <summary>Hora (0–23) é de dia? Usado nos ícones das próximas horas.</summary>
    public static bool DayHour(DateTime t) => t.Hour is >= 6 and < 18;

    /// <summary>O ícone (nome em ThemeIcons.xaml) para o código do tempo (WMO).</summary>
    public static string Icon(int code, bool day) => code switch
    {
        0 => day ? "Sun" : "Moon",                       // céu limpo
        1 or 2 => day ? "CloudSun" : "CloudMoon",        // poucas nuvens
        3 => "Cloud",                                    // nublado
        45 or 48 => "CloudFog",                          // neblina
        >= 51 and <= 57 => "CloudDrizzle",               // garoa
        >= 61 and <= 67 or >= 80 and <= 82 => "CloudRain", // chuva
        >= 71 and <= 77 or 85 or 86 => "Snow",           // neve
        >= 95 => "CloudLightning",                       // trovoada
        _ => "Cloud",
    };

    public static string Describe(int code) => code switch
    {
        0 => "Céu limpo",
        1 => "Quase limpo",
        2 => "Parcialmente nublado",
        3 => "Nublado",
        45 or 48 => "Neblina",
        >= 51 and <= 57 => "Garoa",
        >= 61 and <= 67 => "Chuva",
        >= 71 and <= 77 => "Neve",
        >= 80 and <= 82 => "Pancadas de chuva",
        85 or 86 => "Neve",
        >= 95 => "Trovoadas",
        _ => "—",
    };
}
