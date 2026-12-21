namespace FufuLauncher.Models.Genshin;

public sealed record TravelersDiaryMonth(
    TravelersDiarySummary Summary,
    List<TravelersDiaryEntry>? Primogems = null,
    List<TravelersDiaryEntry>? Mora = null);
