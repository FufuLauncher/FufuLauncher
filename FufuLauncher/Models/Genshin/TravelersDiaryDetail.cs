using System.Globalization;
using System.Text.Json.Serialization;

namespace FufuLauncher.Models.Genshin;

public enum DiaryCurrency
{
    Primogems = 1,
    Mora = 2
}

public sealed class TravelersDiaryDetail : TravelersDiaryData
{
    [JsonPropertyName("page")]
    public int? Page { get; set; }

    [JsonPropertyName("current_page")]
    public int? CurrentPage { get; set; }

    [JsonRequired]
    [JsonPropertyName("list")]
    public List<TravelersDiaryEntry> List { get; set; } = [];
}

public sealed class TravelersDiaryEntry
{
    [JsonPropertyName("action_id")]
    public int ActionId { get; set; }

    [JsonPropertyName("action")]
    public string Action { get; set; } = "";

    [JsonPropertyName("time")]
    public string Time { get; set; } = "";

    [JsonPropertyName("num")]
    public long Num { get; set; }

    [JsonIgnore]
    public DateTime Timestamp => DateTime.ParseExact(Time, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}
