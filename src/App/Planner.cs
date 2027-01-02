using Avalonia.Threading;

namespace AssemblyDesk;

/// <summary>State behind the window. Every property is read and written on the UI thread.</summary>
public sealed class Planner
{
    public Dictionary<string, string> Amounts { get; private set; } = [];
    public string Status { get; private set; } = "";
    public bool Busy { get; private set; }
    public bool Checking { get; private set; }
    public int Confirmed { get; private set; }
    public double? SecondsLeft { get; private set; }
    public Ammo? ReviewItem { get; private set; }
    public int ReviewCount { get; private set; }
    /// <summary>The last run ended by itself, so the debug page can say why.</summary>
    public bool Stopped { get; private set; }
    public RunStore Store { get; }
    private Sequence sequence = new();
    private readonly string file;
    private readonly Settings settings;
    /// <summary>The building the order is for. Each keeps its own order and its own queue limit.</summary>
    public Factory Factory { get; private set; }
    private readonly Dictionary<Factory, (Dictionary<string, string> Amounts, Sequence Sequence)> parked = [];
    /// <summary>Prices last seen in the game, by item id.</summary>
    private readonly Dictionary<string, int> prices = [];
    public event Action? Changed;
    /// <summary>Asks the window to come forward after a run.</summary>
    public event Action? Finished;

    public Planner(RunStore? store = null, string? file = null)
    {
        Store = store ?? new RunStore(RunStore.Home);
        this.file = file ?? Settings.Home;
        settings = Settings.Load(this.file);
        Factory = Factory.All.FirstOrDefault(f => f.Id == settings.Factory) ?? Factory.Rocket;
        ApplyLimit();
    }

    /// <summary>Waiting items, as the game counts them on screen.</summary>
    public int QueueLimit => settings.Limit(Factory);
    /// <summary>Places that the Munitions Factory adds for its own ammo.</summary>
    public int ExtraPlaces => Factory == Factory.Rocket ? settings.Limit(Factory.Munitions) : 0;

    /// <summary>The numbers on screen count what is waiting. The items being built come on top.</summary>
    private void ApplyLimit()
    {
        Places.Limit = QueueLimit + Factory.Lines;
        Places.Extra = ExtraPlaces > 0 ? ExtraPlaces + Factory.Munitions.Lines : 0;
    }

    public void SetLimit(int limit)
    {
        if (Busy || limit == QueueLimit) return;
        settings.Limits[Factory.Id] = limit;
        settings.Save(file);
        ApplyLimit();
        Changed?.Invoke();
    }

    public void Use(Factory next)
    {
        if (Busy || next == Factory) return;
        parked[Factory] = (Amounts, sequence);
        Factory = next;
        (Amounts, sequence) = parked.TryGetValue(next, out var saved) ? saved : ([], new());
        settings.Factory = next.Id;
        settings.Save(file);
        ApplyLimit();
        (Status, Stopped) = ("", false);
        Changed?.Invoke();
    }

    private volatile bool stop;
    private static readonly Lazy<Reader> Reader = new(() => new Reader());

    public IEnumerable<Ammo> Items => Factory.Items.Select(i => prices.TryGetValue(i.Id, out var seen) ? i with { Price = seen } : i);
    public List<Request>? Order => Request.Plan(Amounts, sequence.Sorted(Items));
    /// <summary>Everything with a quantity, in the order it will be made.</summary>
    public List<Ammo> Selected => sequence.Sorted(Items).Where(i => Request.Parse(Amounts.GetValueOrDefault(i.Id)) != 0).ToList();
    public int Total => Order?.Sum(o => o.Count) ?? 0;
    public long Cost => Order?.Sum(o => (long)o.Count * o.Item.Price) ?? 0;
    /// <summary>The most the order can cost, even if a sale ends on the way.</summary>
    public long Limit => Order?.Sum(o => (long)o.Count * FactoryCatalog.Limit(o.Item)) ?? 0;
    public double BuildSeconds => BuildTime.Estimate(Order ?? [], Factory);
    public bool Untimed => Order?.Any(o => o.Item.Seconds == 0) ?? false;
    public bool Valid => Order is { Count: > 0 } && ReviewItem == null;

    public void SetAmount(Ammo item, string text)
    {
        if (Busy || Amounts.GetValueOrDefault(item.Id, "") == text) return;
        if (text == "") Amounts.Remove(item.Id); else Amounts[item.Id] = text;
        sequence.Update(Amounts, Items);
        Changed?.Invoke();
    }

    public void Move(int index, int step)
    {
        if (Busy) return;
        sequence.Move(Selected, index, step);
        Changed?.Invoke();
    }

    public void Remove(Ammo item)
    {
        if (Busy) return;
        Amounts.Remove(item.Id);
        sequence.Remove(item.Id);
        Changed?.Invoke();
    }

    public void Reset()
    {
        if (Busy) return;
        Amounts.Clear();
        sequence.Clear();
        Status = "";
        Stopped = false;
        Changed?.Invoke();
    }

    public void Reviewed() { ReviewItem = null; Changed?.Invoke(); }
    public void Stop() => stop = true;

    public void Start(bool checkOnly)
    {
        if (Busy || (!checkOnly && !Valid)) return;
        if (!OperatingSystem.IsWindows())
        {
            Status = "Reading and clicking the game needs Windows.";
            Changed?.Invoke();
            return;
        }
        var order = checkOnly ? [] : Order!;
        stop = false;
        (Busy, Checking, Confirmed, SecondsLeft, Stopped) = (true, checkOnly, 0, null, false);
        Status = $"Switch to Roblox with {Factory} open.";
        Changed?.Invoke();
        var factory = Factory;
        new Thread(() => Work(order, checkOnly, factory)) { IsBackground = true, Name = "Assembly" }.Start();
    }

    private void Post(string message, int confirmed, double? left) => Dispatcher.UIThread.Post(() =>
    {
        if (!Busy) return;
        (Status, Confirmed, SecondsLeft) = (message, confirmed, left);
        Changed?.Invoke();
    });

    private void Work(List<Request> order, bool checkOnly, Factory factory)
    {
        Assembly? session = null;
        var began = false;
        var cause = Cause.Finished;
        string result;
        var recorder = new Recorder(Store, checkOnly, order);
        // The run needs the screen, so don't let the display sleep during a long order.
        if (OperatingSystem.IsWindows()) Native.SetThreadExecutionState(0x80000000 | 0x1 | 0x2);
        // Disposed at the end, because the recorder may still need the last picture.
        GameScreen? screen = null;
        try
        {
            screen = new GameScreen(Reader.Value, () => stop);
            session = new Assembly(screen, factory) { Observer = recorder };
            session.Report = (message, count) => Post(message, count, session.SecondsLeft);
            for (var s = 6; s > 0; s--)
            {
                Post($"Switch to Roblox now. {(checkOnly ? "Menu check" : "Assembly")} starts in {s} s.", 0, null);
                screen.Pause(1);
            }
            screen.WaitForRoblox();
            if (checkOnly) result = session.Check();
            else
            {
                began = true;
                session.Run(order);
                result = $"Confirmed {session.Confirmed:N0} {(session.Confirmed == 1 ? "request" : "requests")}.";
                // Some new types have no known build time.
                if (order.All(o => o.Item.Seconds > 0)) result += $" The game finishes building in about {BuildTime.Text(session.SecondsLeft ?? 0)}.";
            }
        }
        catch (Exception e)
        {
            cause = (e as Halt)?.Cause ?? Cause.Other;
            result = e is Halt ? e.Message : $"Unexpected error. {e.GetType().Name}: {e.Message}";
            if (began && session != null)
            {
                result = $"{session.Stage} — {result}";
                result += session.Confirmed == 0 && session.Unverified == null ? " No orders sent."
                    : $" {session.Confirmed} confirmed.{(session.Remaining.Count == 0 ? "" : " Unsent quantities remain in your order.")}";
            }
        }
        recorder.End(cause, session?.Stage ?? "Starting", result);
        screen?.Dispose();
        if (OperatingSystem.IsWindows()) Native.SetThreadExecutionState(0x80000000);
        Dispatcher.UIThread.Post(() => Finish(result, began ? session : null, session?.Prices ?? [], cause));
    }

    private void Finish(string result, Assembly? run, Dictionary<string, int> seen, Cause cause)
    {
        Stopped = cause is not (Cause.Finished or Cause.User);
        if (run != null)
        {
            Amounts = new Dictionary<string, string>(run.Remaining);
            sequence.Trim(Amounts);
            if (run.Unverified != null) (ReviewItem, ReviewCount) = (run.Unverified, run.UnverifiedCount);
        }
        (Busy, Checking, Confirmed, SecondsLeft, Status) = (false, false, 0, null, result);
        foreach (var (id, price) in seen) prices[id] = price;
        Changed?.Invoke();
        Finished?.Invoke();
    }
}
