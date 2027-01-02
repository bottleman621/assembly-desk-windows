using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SkiaSharp;

namespace AssemblyDesk;

public sealed record RunEvent(double At, string Kind, string Text);
public sealed record RunLine(string Name, int Count);

/// <summary>Everything the app remembers about one run.</summary>
public sealed class RunRecord
{
    /// <summary>Sorts by start time and is safe as a folder name.</summary>
    public string Id { get; set; } = "";
    public DateTime Began { get; set; }
    public string Version { get; set; } = "";
    /// <summary>A menu check sends no clicks and has no order.</summary>
    public bool CheckOnly { get; set; }
    public List<RunLine> Order { get; set; } = [];
    public List<RunEvent> Events { get; set; } = [];
    /// <summary>Events left out because the run was long.</summary>
    public int Dropped { get; set; }
    public int Looks { get; set; }
    public int Unusable { get; set; }
    public int Clicks { get; set; }
    public int Accepted { get; set; }
    /// <summary>Time spent on the app's own count.</summary>
    public double OwnSeconds { get; set; }
    public string? LastNumbers { get; set; }
    /// <summary>Null during the run, and afterwards if the app closed in the middle.</summary>
    public Cause? Cause { get; set; }
    public double Lasted { get; set; }
    public string Stage { get; set; } = "";
    public string Message { get; set; } = "";
    public int Requested => Order.Sum(o => o.Count);
}

/// <summary>The last runs, each in its own folder with its pictures.</summary>
public sealed class RunStore(string folder)
{
    public const int Most = 20;
    public static string Home => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Assembly Desk", "Runs");
    public string Folder { get; } = folder;
    public string FolderOf(string id) => Path.Combine(Folder, id);

    // Only folders this app made are ever read or deleted.
    private static readonly Regex Name = new(@"^\d{4}-\d\d-\d\d \d\d\.\d\d\.\d\d$");
    private List<string> Ids() => !Directory.Exists(Folder) ? [] :
        Directory.GetDirectories(Folder).Select(d => Path.GetFileName(d)!).Where(n => Name.IsMatch(n)).OrderDescending(StringComparer.Ordinal).ToList();

    private static bool Quietly(Action work)
    {
        try { work(); return true; }
        // A full or locked disk must never stop an order.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }

    public void Save(RunRecord run) => Quietly(() =>
    {
        Directory.CreateDirectory(FolderOf(run.Id));
        var file = Path.Combine(FolderOf(run.Id), "run.json");
        File.WriteAllText(file + ".new", JsonSerializer.Serialize(run));
        File.Move(file + ".new", file, true);
    });

    public bool SavePicture(RunRecord run, string name, SKBitmap picture) => Quietly(() =>
    {
        Directory.CreateDirectory(FolderOf(run.Id));
        using var data = picture.Encode(SKEncodedImageFormat.Png, 100);
        using var file = File.Create(Path.Combine(FolderOf(run.Id), name));
        data.SaveTo(file);
    });

    public void RemovePicture(RunRecord run, string name) => Quietly(() => File.Delete(Path.Combine(FolderOf(run.Id), name)));

    /// <summary>Newest first.</summary>
    public List<RunRecord> Load()
    {
        var runs = new List<RunRecord>();
        foreach (var id in Ids())
            Quietly(() => { if (JsonSerializer.Deserialize<RunRecord>(File.ReadAllText(Path.Combine(FolderOf(id), "run.json"))) is { } run) runs.Add(run); });
        return runs;
    }

    public void Trim(int keep = Most) { foreach (var id in Ids().Skip(keep)) Quietly(() => Directory.Delete(FolderOf(id), true)); }
}

/// <summary>Writes down one run while it goes on. Used from the run's worker thread.</summary>
public sealed class Recorder : IRunObserver
{
    public const int MostEvents = 3000, MostPictures = 12;
    private readonly RunRecord run;
    private readonly RunStore store;
    private readonly Func<double> clock;
    private readonly List<string> pictures = [];
    private int misses, taken;
    private double savedAt, picturedAt = double.NegativeInfinity;
    private double? ownSince;
    private bool pictured;
    private string? lastMiss;
    private Menu? latest;
    public RunRecord Run => run;

    public Recorder(RunStore store, bool checkOnly, IEnumerable<Request> order, Func<double>? now = null, DateTime? date = null)
    {
        this.store = store;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        clock = now ?? (() => watch.Elapsed.TotalSeconds);
        var began = date ?? DateTime.Now;
        run = new RunRecord
        {
            Id = began.ToString("yyyy-MM-dd HH.mm.ss"), Began = began, CheckOnly = checkOnly, Order = order.Select(o => new RunLine(o.Item.Name, o.Count)).ToList(),
            Version = typeof(Recorder).Assembly.GetName().Version is { } v ? v.Build > 0 ? v.ToString(3) : v.ToString(2) : "",
        };
        store.Save(run);
        store.Trim();
    }

    private void Add(string kind, string text)
    {
        run.Events.Add(new RunEvent(clock(), kind, text));
        if (run.Events.Count <= MostEvents) return;
        // Keep the start and the newest part.
        run.Events.RemoveRange(MostEvents / 10, MostEvents / 5);
        run.Dropped += MostEvents / 5;
    }

    private void Flush(bool always = false)
    {
        var now = clock();
        if (!always && now - savedAt < 60) return;
        savedAt = now;
        run.Lasted = now;
        store.Save(run);
    }

    private void Picture()
    {
        // A look that was cut short leaves the picture before it, which may be gone.
        if (latest?.Panel is not { } panel || panel.Handle == 0 || pictures.Count >= 3 && clock() - picturedAt < 60) return;
        var name = $"picture-{++taken}.png";
        if (!store.SavePicture(run, name, panel)) return;
        (pictured, picturedAt) = (true, clock());
        pictures.Add(name);
        Add("picture", name);
        // The first few and the latest are the most useful.
        if (pictures.Count <= MostPictures) return;
        store.RemovePicture(run, pictures[3]);
        pictures.RemoveAt(3);
    }

    public void Look(Menu? menu, Reading reading, int? own, bool trusted)
    {
        latest = menu;
        run.Looks++;
        if (trusted)
        {
            if (ownSince is { } since) run.OwnSeconds += clock() - since;
            (misses, ownSince, pictured, lastMiss) = (0, null, false, null);
            if (reading.Storage is { } s) run.LastNumbers = $"{s.Stored:N0} stored and {s.Pending} in the queue";
        }
        else
        {
            run.Unusable++;
            misses++;
            if (own != null) ownSince ??= clock();
            var text = reading.Problem ?? (reading.Lost ? "Roblox said it was disconnected." : !reading.Menu ? "Couldn’t see the factory menu."
                : reading.Frozen ? $"The queue says IDLE with items still waiting: “{reading.Badge}” and “{reading.Queue}”."
                : reading.Storage == null ? $"Couldn’t read the numbers. The app read “{reading.Badge}” and “{reading.Queue}”." : null);
            if (text != null && text != lastMiss) Add("trouble", text);
            lastMiss = text ?? lastMiss;
            if (misses >= 3 && !pictured) Picture();
        }
        Flush();
    }

    public void Note(NoteKind kind, string text, int count = 0)
    {
        if (kind == NoteKind.Clicked) run.Clicks += count;
        if (kind == NoteKind.Accepted) run.Accepted += count;
        // The clicks and receipts already cover the routine steps.
        if (kind != NoteKind.Stage || text.StartsWith("Finding ", StringComparison.Ordinal)) Add(kind.ToString().ToLowerInvariant(), text);
        if (kind == NoteKind.Searched) Picture();
        Flush();
    }

    public void End(Cause cause, string stage, string message)
    {
        if (cause is not (Cause.Finished or Cause.User) || misses > 0 && !pictured) { picturedAt = double.NegativeInfinity; Picture(); }
        latest = null;
        if (ownSince is { } since) run.OwnSeconds += clock() - since;
        (run.Cause, run.Stage, run.Message) = (cause, stage, message);
        Flush(true);
    }
}

/// <summary>Says in plain words how a run ended and what to do next.</summary>
public static partial class Diagnosis
{
    public static (string Title, string Advice) Explain(RunRecord run)
    {
        var again = run.CheckOnly ? "press Check menu again" : "press Start again";
        var Again = char.ToUpperInvariant(again[0]) + again[1..];
        return run.Cause switch
        {
            null => ("The app closed before this was over, or it is still going.", "Check the queue and storage in the game. The order list is empty after the app closes, so enter what is missing."),
            Cause.Finished => run.CheckOnly ? ("The menu check worked.", "Nothing to do.") : ("The whole order was sent and confirmed.", "Nothing to do."),
            Cause.User => ("You stopped it.", "Esc, the Stop button, closing the window and the pointer in the top-left corner all do this."),
            Cause.Input => ("The mouse or keyboard was used.", $"The app stops at once so that no click lands in the wrong place. {Again} and leave both alone until it’s done."),
            Cause.Focus => ("Roblox wasn’t in front.", $"Close whatever came up, open the factory menu and {again}. Keep Roblox in front the whole time."),
            Cause.Window => ("The Roblox window moved, changed size or wasn’t fully visible.", $"Put the whole window on the screen, leave it there and {again}."),
            Cause.Covered => ("Another window was over the button.", $"Move or close that window, then {again}."),
            Cause.Connection => ("Roblox lost its connection.", $"Rejoin the game and open the menu again. Compare storage with the last count{(run.LastNumbers == null ? "" : $" ({run.LastNumbers})")} and add back what is missing. Items still in the queue may be lost."),
            Cause.Menu => ("The factory menu wasn’t found on the screen.", $"Open the building that is chosen at the top of the app and show the whole menu. Turn off HDR, Night light and screen color filters, then {again}."),
            Cause.Counters => ("The storage number and the queue couldn’t be read.", $"Keep both in full view. If the queue is idle, build one item by hand so that the number changes, then {again}."),
            Cause.Storage => ("The storage number didn’t fit the clicks.", $"Something else may have changed storage, or a digit was read wrongly. Check the game, then {again}."),
            Cause.Receipt => ("The game didn’t take a click.", $"Check your game cash and that you can order this item by hand, then {again}."),
            Cause.Stalled => ("The game stopped building.", $"The game is probably stuck. Rejoin it if nothing is being built, then {again}."),
            Cause.Button => ("The Build button couldn’t be found or checked.", $"Keep the whole menu in view, select the item in the game yourself and {again}. Lower prices are fine. The app stops if an item costs more than its normal price."),
            Cause.Capture => ("Windows didn’t give the app a picture of the game.", $"Unlock the screen, make sure the game is visible and {again}."),
            _ => ("It stopped for a reason the app doesn’t know.", $"{Again}. If it happens again, copy the report and ask for help."),
        };
    }

    public static string Totals(RunRecord run)
    {
        var text = run.CheckOnly ? "Menu check, no clicks." : $"{run.Accepted:N0} of {run.Requested:N0} confirmed, {run.Clicks:N0} clicks sent.";
        text += $" It ran for {BuildTime.Text(run.Lasted)} and looked at the screen {run.Looks:N0} times.";
        if (run.OwnSeconds >= 1) text += $" For {BuildTime.Text(run.OwnSeconds)} the app went by its own count.";
        if (run.LastNumbers != null) text += $" Last numbers seen: {run.LastNumbers}.";
        return text;
    }

    private static readonly HashSet<string> Known = ["STORAGE", "STORACE", "ACTIVE", "WAITING", "UNREADABLE", "FOOTER", "IDLE", "ASSEMBLY", "QUEUED", "QUEUE", "BUILDING", "MORE"];
    [GeneratedRegex("“([^”]*)”")]
    private static partial Regex Quoted();
    [GeneratedRegex(@"\p{L}{2,}")]
    private static partial Regex Word();

    /// <summary>Whatever lies over the menu is read along with the numbers, and could name someone.
    /// The report keeps only the game's own words.</summary>
    public static string Clean(string text) =>
        Quoted().Replace(text, m => "“" + Word().Replace(m.Value.Trim('“', '”'), w => Known.Contains(w.Value.ToUpperInvariant()) ? w.Value : "…") + "”");

    public static string Report(RunRecord run)
    {
        var (title, advice) = Explain(run);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var text = new StringBuilder();
        text.AppendLine($"Assembly Desk for Windows {run.Version}, {(run.CheckOnly ? "menu check" : "order")} of {run.Began:yyyy-MM-dd HH:mm}");
        if (!run.CheckOnly) text.AppendLine("Order: " + string.Join(", ", run.Order.Select(o => $"{o.Count} {o.Name}")));
        text.AppendLine(title).AppendLine(advice).AppendLine(Totals(run));
        text.AppendLine($"Step: {run.Stage}").AppendLine($"Message: {run.Message}").AppendLine();
        // The end matters most.
        foreach (var e in run.Events.TakeLast(80)) text.AppendLine($"{Clock(e.At)}  {e.Text}");
        var all = Clean(text.ToString());
        return home.Length > 3 ? all.Replace(home, "~", StringComparison.OrdinalIgnoreCase) : all;
    }

    public static string Clock(double seconds) => TimeSpan.FromSeconds(Math.Max(0, seconds)) is var t && t.TotalHours >= 1
        ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
}
