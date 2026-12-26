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
    public Ammo? ExtraItem { get; private set; }
    public Ammo? ReviewItem { get; private set; }
    public int ReviewCount { get; private set; }
    public event Action? Changed;
    /// <summary>Asks the window to come forward after a run.</summary>
    public event Action? Finished;

    private volatile bool stop;
    private static readonly Lazy<Reader> Reader = new(() => new Reader());

    public IEnumerable<Ammo> Items => ExtraItem == null ? Catalog.Items : Catalog.Items.Prepend(ExtraItem);
    public List<Request>? Order => Request.Plan(Amounts, Items);
    public int Total => Order?.Sum(o => o.Count) ?? 0;
    public long Cost => Order?.Sum(o => (long)o.Count * o.Item.Price) ?? 0;
    public bool Untimed => Order?.Any(o => o.Item.Seconds == 0) ?? false;
    public bool Valid => Order is { Count: > 0 } && ReviewItem == null;

    public void SetAmount(Ammo item, string text)
    {
        if (Busy || Amounts.GetValueOrDefault(item.Id, "") == text) return;
        if (text == "") Amounts.Remove(item.Id); else Amounts[item.Id] = text;
        Changed?.Invoke();
    }

    public void Reset()
    {
        if (Busy) return;
        Amounts.Clear();
        ExtraItem = null;
        Status = "";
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
        (Busy, Checking, Confirmed, SecondsLeft) = (true, checkOnly, 0, null);
        Status = "Switch to Roblox with Assembly Control open.";
        Changed?.Invoke();
        new Thread(() => Work(order, checkOnly)) { IsBackground = true, Name = "Assembly" }.Start();
    }

    private void Post(string message, int confirmed, double? left) => Dispatcher.UIThread.Post(() =>
    {
        if (!Busy) return;
        (Status, Confirmed, SecondsLeft) = (message, confirmed, left);
        Changed?.Invoke();
    });

    private void Work(List<Request> order, bool checkOnly)
    {
        Assembly? session = null;
        var began = false;
        string result;
        try
        {
            using var screen = new GameScreen(Reader.Value, () => stop);
            session = new Assembly(screen);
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
                result = $"Confirmed {session.Confirmed} requests. The game finishes building in about {BuildTime.Text(session.SecondsLeft ?? 0)}.";
            }
        }
        catch (Exception e)
        {
            result = e is Halt ? e.Message : $"Unexpected error. {e.GetType().Name}: {e.Message}";
            if (began && session != null)
            {
                result = $"{session.Stage} — {result}";
                result += session.Confirmed == 0 && session.Unverified == null ? " No orders sent."
                    : $" {session.Confirmed} confirmed. Unsent quantities remain in your order.";
            }
        }
        Dispatcher.UIThread.Post(() => Finish(result, began ? session : null, session?.ExtraItem));
    }

    private void Finish(string result, Assembly? run, Ammo? found)
    {
        if (run != null)
        {
            Amounts = new Dictionary<string, string>(run.Remaining);
            if (run.Unverified != null) (ReviewItem, ReviewCount) = (run.Unverified, run.UnverifiedCount);
        }
        (Busy, Checking, Confirmed, SecondsLeft, Status) = (false, false, 0, null, result);
        if (found != null && found != ExtraItem)
        {
            if (ExtraItem is { } old && Request.Parse(Amounts.GetValueOrDefault(old.Id)) != 0)
                Status = $"Keep one extra type at a time. Remove {old.Name} from your order before scanning {found.Name}.";
            else
            {
                if (ExtraItem != null) Amounts.Remove(ExtraItem.Id);
                ExtraItem = found;
            }
        }
        Changed?.Invoke();
        Finished?.Invoke();
    }
}
