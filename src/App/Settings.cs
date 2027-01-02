using System.Text.Json;

namespace AssemblyDesk;

/// <summary>The chosen building and its queue limits. They stay when the app closes.</summary>
public sealed class Settings
{
    public string Factory { get; set; } = AssemblyDesk.Factory.Rocket.Id;
    public Dictionary<string, int> Limits { get; set; } = [];

    public static string Home => Path.Combine(Path.GetDirectoryName(RunStore.Home)!, "settings.json");

    /// <summary>Waiting items, without the ones being built.</summary>
    public int Limit(Factory factory) =>
        Limits.TryGetValue(factory.Id, out var saved) && saved is >= Places.Least and <= Places.Most ? saved : factory.UsualLimit;

    public static Settings Load(string file)
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(file)) is { Limits: not null } saved ? saved : new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public void Save(string file)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, JsonSerializer.Serialize(this));
        }
        // The choice then only lasts until the app closes.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
