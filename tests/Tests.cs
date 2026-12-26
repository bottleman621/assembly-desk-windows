using AssemblyDesk;
using Avalonia;
using Menu = AssemblyDesk.Menu;
using Avalonia.Headless;
using SkiaSharp;

// Tests [frames-folder] [screenshot-folder]
// The frames come from Tools/ExportFrames.swift. No screen or input code runs.
var failures = new List<string>();
void Check(bool ok, string what) { if (!ok) failures.Add(what); }

Simulation.Run(Check);
Console.WriteLine("Simulation done");
if (args.Length > 1) Interface.Run(args[1], Check);
if (args.Length > 0) Frames.Run(args[0], Check);
foreach (var f in failures) Console.WriteLine("FAIL " + f);
Console.WriteLine(failures.Count == 0 ? "All tests passed." : $"{failures.Count} failed.");
return failures.Count == 0 ? 0 : 1;

enum Mode
{
    Normal, NoReceipt, UnexpectedIncrease, CancelAfterClick, CancelWhileFull, MovingButton, WrongPrice, WrongName,
    DuplicateButton, Unreadable, Frozen, MissingMenu, DropsClicks, CancelMidBurst,
}

sealed class SimulatedMenu(int pending, Mode mode = Mode.Normal) : IMenuDriver
{
    public Ammo Item = Catalog.Items.First(i => i.Name == "Hydra 70");
    public int Pending = pending, Stored = 52_092, TabClicks, FullWaits, Frames;
    public readonly List<Ammo> Sent = [];
    public readonly List<int> Bursts = [];
    public bool WentIdle, OverCapacity, WrongTarget;

    public Menu? Inspect()
    {
        Frames++;
        if (mode == Mode.MissingMenu) return null;
        LabelBox L(string s, double x, double y) => new(s, new Box(x - 50, y - 10, 100, 20));
        var labels = new List<LabelBox> { L("Rocket Works / Assembly Control", 397, 76), L("Attack Missiles", 301, 289), L("Defense Rockets", 830, 289) };
        if (Item.Group == "Rockets") labels.Add(L("Rockets", 248, 375));
        var title = $"ASSEMBLE {Item.Button}{(mode == Mode.WrongName ? " Extra" : "")} / ${Item.Price + (mode == Mode.WrongPrice ? 1 : 0)}";
        labels.Add(L(title, 1312, mode == Mode.MovingButton && Frames % 2 == 0 ? 610 : 810));
        if (mode == Mode.DuplicateButton) labels.Add(L(title, 1312, 520));
        return new Menu(labels, mode == Mode.Unreadable ? null : new Storage(Stored, Pending));
    }

    public void VerifyRecipient(Pt point) { }

    public void Click(Pt point)
    {
        if (point == Menu.Normalize(830, 289)) { TabClicks++; Item = Catalog.Items.First(i => i.Name == "Ground Interceptor"); }
        else if (point == Menu.Normalize(248, 375)) TabClicks++;
        else WrongTarget = true;
    }

    public void Burst(Pt point, int count, double gap, Action sent)
    {
        if (point != Menu.Normalize(1312, 827)) WrongTarget = true;
        if (Pending + count > Assembly.Capacity) OverCapacity = true;
        if (Sent.Count > 5 && Pending < 2) WentIdle = true;
        Bursts.Add(count);
        for (var n = 0; n < count; n++)
        {
            if (mode == Mode.CancelMidBurst && n == 5) throw new Halt("Cancelled");
            // Drop every third click while clicking at full speed.
            if (!(mode == Mode.DropsClicks && gap < 0.03 && n % 3 == 2))
            {
                Sent.Add(Item);
                if (mode != Mode.NoReceipt)
                {
                    Pending += mode == Mode.UnexpectedIncrease ? 2 : 1;
                    if (Sent.Count % 7 == 0 && Pending >= 3) CompleteTwo();
                }
            }
            sent();
        }
    }

    public void Scroll(int lines, Pt point) { }
    private void CompleteTwo() { Pending -= 2; Stored += 2; }

    public void Wait(double seconds)
    {
        if (mode == Mode.CancelAfterClick && Sent.Count > 0) throw new Halt("Cancelled");
        if (seconds < 0.5) return;
        FullWaits++;
        if (mode == Mode.CancelWhileFull) throw new Halt("Cancelled");
        if (mode != Mode.Frozen) CompleteTwo();
    }
}

static class Simulation
{
    public static void Run(Action<bool, string> check)
    {
        check(Request.Parse("") == 0 && Request.Parse("0") == 0 && Request.Parse("999999") == 999_999, "valid quantities");
        foreach (var bad in new[] { "-1", "+1", "1.5", " 1", "1 ", "1e2", "a", "1000000", "๑", new string('9', 40) }) check(Request.Parse(bad) == null, "accepted " + bad);
        var rocket = Catalog.Items.First(i => i.Name == "Hydra 70");
        var defense = Catalog.Items.First(i => i.Name == "Ground Interceptor");
        var orders = Request.Plan(new Dictionary<string, string> { [rocket.Id] = "86", [defense.Id] = "44" })!;
        check(Catalog.Items.Count == 29 && BuildTime.Text(BuildTime.Estimate(orders)) == "2 min 23 s", "time estimate");
        check(BuildTime.Text(59.2) == "1 min" && BuildTime.Text(3900) == "1 h 5 min" && BuildTime.Estimate([]) == 0, "time text");
        var expected = Enumerable.Repeat(rocket, 86).Concat(Enumerable.Repeat(defense, 44)).ToList();
        foreach (var (first, mode) in new[] { (0, Mode.Normal), (52, Mode.Normal), (62, Mode.Normal), (63, Mode.Normal), (0, Mode.DropsClicks) })
        {
            var d = new SimulatedMenu(first, mode);
            var a = new Assembly(d);
            a.Run(orders);
            var name = $"{mode} from {first}: ";
            check(d.Sent.SequenceEqual(expected) && d.TabClicks == 1 && !d.WrongTarget, name + "requests");
            check(!d.OverCapacity && !d.WentIdle && d.FullWaits > 0, name + "queue use");
            check(d.Stored + d.Pending == 52_092 + first + 130, name + "stock");
            check(a.Confirmed == 130 && a.Remaining.Count == 0 && a.Unverified == null && a.UnverifiedCount == 0, name + "result");
            check(Math.Abs(a.SecondsLeft!.Value - d.Pending * 1.1) < 0.001, name + "time left");
            if (mode == Mode.Normal) check(d.Bursts.Count <= 12, name + $"{d.Bursts.Count} bursts");
        }
        foreach (var mode in Enum.GetValues<Mode>().Except([Mode.Normal, Mode.DropsClicks]))
        {
            var d = new SimulatedMenu(mode is Mode.CancelWhileFull or Mode.Frozen ? 63 : 0, mode);
            var a = new Assembly(d);
            var stopped = false;
            try { a.Run(orders); } catch (Halt) { stopped = true; }
            var burst = mode == Mode.CancelMidBurst;
            var held = burst ? 5 : mode is Mode.NoReceipt or Mode.UnexpectedIncrease or Mode.CancelAfterClick ? 1 : 0;
            var done = burst ? 1 : 0;
            check(stopped && d.Sent.Count == held + done && a.Confirmed == done, $"{mode} stop");
            check(a.UnverifiedCount == held && a.Unverified == (held > 0 ? rocket : null), $"{mode} unverified");
            check(a.Remaining[rocket.Id] == (86 - held - done).ToString() && a.Remaining[defense.Id] == "44", $"{mode} remaining");
        }
        var sample = new Ammo("On screen", "SAMPLE-42", 12300, 0);
        var scan = new SimulatedMenu(62) { Item = sample };
        var look = new Assembly(scan);
        look.Check();
        check(look.ExtraItem == sample && scan.Sent.Count == 0 && scan.TabClicks == 0, "extra type");
        const string top = "STORAGE 52092 / ∞ (+63)";
        check(Storage.Parse(top, "ASSEMBLY QUEUE / BUILDING · 61 MORE QUEUED")?.Pending == 63, "full queue");
        check(Storage.Parse(top, "ASSEMBLY QUEUE / BUILDING · 60 MORE QUEUED") == null && Storage.Parse(top, "ASSEMBLY QUEUE IDLE") == null, "queue mismatch");
        check(Storage.Parse("STORACE 52100 / α (+40)", "ASSEMBLY QUEUE / BUILDING - 38 MORE QUEUED") == new Storage(52100, 40), "known misreads");
        check(Storage.Parse("STORAGE 52098 / ∞ (+1)", "ASSEMBLY QUEUE / BUILDING - 9 MORE QUEUED") == null, "dropped digit");
        check(Storage.Parse("STORAGE 52097 (+1)", "ASSEMBLY QUEUE / BUILDING") == null, "missing slash");
        check(System.Runtime.InteropServices.Marshal.SizeOf<Native.INPUT>() == 40 && System.Runtime.InteropServices.Marshal.SizeOf<Native.BITMAPINFOHEADER>() == 40, "native layout");
    }
}

static class Frames
{
    static readonly (string Stamp, string Name, double Y)[] Buttons =
    [
        ("2.5", "Hydra 70", 935), ("3.9", "Grad 9M22U", 850), ("6", "Scud-B", 934), ("7", "Fateh-110", 531), ("7.5", "Cluster Missile", 731),
        ("8.05", "Anti-Radiation Missile", 666), ("8.5", "Zolfaghar", 867), ("10", "Tomahawk", 935), ("11", "Kalibr", 648), ("11.5", "Stealth Cruise", 626),
        ("12", "Supersonic Cruise", 868), ("13.5", "Shahed-136", 934), ("14.5", "Shahed-238", 475), ("14.883", "FPV Drone", 623), ("15", "Vulture-X", 933),
        ("15.5", "Lancet", 567), ("16", "MQ-9 Reaper", 868), ("17.2", "Tamir", 863), ("18.33", "Arrow 3 Interceptor", 778), ("19", "GBI Interceptor", 674),
        ("20", "Stunner Missile", 776), ("20.67", "IRIS-T SLM Missile", 626), ("22.67", "AMRAAM-ER", 882), ("23", "S-400 Interceptor", 749),
        ("23.67", "S-500 Interceptor", 863), ("24", "THAAD Interceptor", 823), ("24.45", "PAC-3", 877), ("25", "Ground Interceptor", 867),
    ];
    static readonly (string Stamp, int Stored, int Pending)[] Counters =
    [
        ("27", 52092, 2), ("28", 52092, 4), ("29", 52094, 2), ("30", 52094, 2), ("31", 52095, 3), ("32", 52096, 2),
        ("33", 52097, 1), ("34", 52098, 11), ("35", 52098, 42), ("36", 52100, 40), ("37", 52100, 40),
    ];

    static SKBitmap Load(string folder, string stamp)
    {
        using var raw = SKBitmap.Decode(Path.Combine(folder, stamp + ".png"));
        return raw.Copy(SKColorType.Bgra8888);
    }

    static string[] Hits(Menu m) => Catalog.Items.Where(i => m.Button(i) != null).Select(i => i.Name).ToArray();

    public static void Run(string folder, Action<bool, string> check)
    {
        using var reader = new Reader();
        foreach (var (stamp, name, y) in Buttons)
        {
            using var frame = Load(folder, stamp);
            Menu m;
            try { m = Menu.Locate(frame, reader); } catch (Halt h) { check(false, $"{stamp}s {h.Message}"); continue; }
            check(m.Storage == new Storage(52092, 0), $"{stamp}s count {m.Storage}");
            check(Hits(m) is [var hit] && hit == name, $"{stamp}s expected {name}, found {string.Join(",", Hits(m))}");
            if (m.Button(Catalog.Items.First(i => i.Name == name)) is { } p)
                check(Math.Abs(p.X * 2940 - 1952) < 16 && Math.Abs(p.Y * 1912 - 475 - y) < 40, $"{stamp}s target {p}");
        }
        // The pointer covers this price, so it must not be offered as a target.
        using (var covered = Load(folder, "0")) check(Hits(Menu.Locate(covered, reader)).Length == 0, "covered price accepted");
        foreach (var (stamp, stored, pending) in Counters)
        {
            using var frame = Load(folder, stamp);
            var m = Menu.Locate(frame, reader);
            check(m.Storage == new Storage(stored, pending), $"{stamp}s counters {m.Storage}");
            check(Hits(m).All(h => h == "Ground Interceptor"), $"{stamp}s wrong button");
        }

        // Common Windows sizes: the game scaled, letterboxed and offset inside the capture.
        using var original = Load(folder, "25");
        using var busy = Load(folder, "36");
        foreach (var (w, h, gw, gh) in new[] { (1920, 1080, 1661, 1080), (2560, 1440, 2214, 1440), (3840, 2160, 3321, 2160), (1600, 900, 1384, 900), (1366, 768, 1181, 768), (1280, 720, 1107, 720) })
            foreach (var (source, stock) in new[] { (original, new Storage(52092, 0)), (busy, new Storage(52100, 40)) })
            {
                using var screen = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque));
                using (var canvas = new SKCanvas(screen))
                {
                    canvas.Clear(new SKColor(30, 30, 30));
                    using var image = SKImage.FromBitmap(source);
                    canvas.DrawImage(image, SKRect.Create((w - gw) / 2f, 0, gw, gh), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                }
                var label = $"{w}x{h} pending {stock.Pending}";
                try
                {
                    var m = Menu.Locate(screen, reader);
                    check(m.Storage == stock, $"{label} counters {m.Storage}");
                    var p = m.Button(Catalog.Items.First(i => i.Name == "Ground Interceptor"));
                    // Truth comes from the drawn rectangle, not from detection.
                    var tx = (w - gw) / 2.0 + 1952.0 / 2940 * gw;
                    var ty = (475 + 885.0) / 1912 * gh;
                    check(p is { } q && Math.Abs(q.X * w - tx) < 12 * gw / 1661.0 && Math.Abs(q.Y * h - ty) < 14 * gh / 1080.0, $"{label} target {p}");
                }
                catch (Halt e) { check(false, $"{label} {e.Message}"); }
            }

        // Hidden border: nothing may be found.
        using (var canvas = new SKCanvas(original)) canvas.DrawRect(SKRect.Create(1200, 460, 300, 60), new SKPaint { Color = SKColors.Black });
        try { Menu.Locate(original, reader); check(false, "obscured menu accepted"); } catch (Halt) { }
        Console.WriteLine("Frames done");
    }
}

static class Interface
{
    public static void Run(string output, Action<bool, string> check)
    {
        Directory.CreateDirectory(output);
        AppBuilder.Configure<DeskApp>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
        var planner = new Planner();
        var window = new PlannerWindow(planner);
        window.Show();
        void Shot(string name)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            window.CaptureRenderedFrame()!.Save(Path.Combine(output, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
        Shot("empty");
        planner.SetAmount(Catalog.Items[0], "86");
        planner.SetAmount(Catalog.Items[18], "44");
        check(planner is { Total: 130, Cost: 78_600, Valid: true }, "order totals");
        Shot("order");
        window.AskToStart();
        Shot("confirm");
        planner.SetAmount(Catalog.Items[1], "x");
        check(!planner.Valid, "invalid text accepted");
        window.Close();
        Console.WriteLine("Interface done");
    }
}
