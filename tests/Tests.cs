using AssemblyDesk;
using Avalonia;
using Menu = AssemblyDesk.Menu;
using Avalonia.Headless;
using SkiaSharp;

// Tests [frames-folder], Tests screens folder, Tests stress [seed] [rocket or munitions], or Tests factory [window width, or 0 for the pictures alone]
// The frames come from Tools/ExportFrames.swift. No screen or input code runs.
var failures = new List<string>();
void Check(bool ok, string what) { if (!ok) failures.Add(what); }

if (args is ["stress", ..])
{
    StressTest.Stress.Run(Check, args.Length > 1 ? int.Parse(args[1]) : 1, Factory.All.FirstOrDefault(f => args.Length > 2 && f.Id == args[2]));
    return Done();
}
if (args is ["screens", var screenshots])
{
    Interface.Run(screenshots, Check);
    return Done();
}
if (args is ["factory", ..])
{
    if (args.Length > 1) FactoryTests.Pictures(Path.Combine(AppContext.BaseDirectory, "Pictures"), Check, int.Parse(args[1]));
    else FactoryTests.Run(Check);
    return Done();
}
Simulation.Run(Check);
Console.WriteLine("Simulation done");
Runs.Run(Check);
Pictures.Run(Path.Combine(AppContext.BaseDirectory, "Pictures"), Check);
if (args.Length > 0) Frames.Run(args[0], Check);
return Done();

int Done()
{
    foreach (var f in failures) Console.WriteLine("FAIL " + f);
    Console.WriteLine(failures.Count == 0 ? "All tests passed." : $"{failures.Count} failed.");
    return failures.Count == 0 ? 0 : 1;
}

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
    public double Now { get; private set; }
    private double pause;

    public Menu? Inspect()
    {
        Frames++;
        Now += 0.5;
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
        else if (point == Menu.Normalize(301, 289)) { TabClicks++; Item = Catalog.Items.First(i => i.Name == "Hydra 70"); }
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
    private void CompleteTwo() { var done = Math.Min(2, Pending); Pending -= done; Stored += done; }
    public bool Agree(Menu menu, Storage storage) => storage == new Storage(Stored, Pending);

    public void Wait(double seconds)
    {
        if (mode == Mode.CancelAfterClick && Sent.Count > 0) throw new Halt("Cancelled");
        Now += seconds;
        pause += seconds;
        // The lines also build while skipped clicks are being checked.
        if (mode == Mode.DropsClicks && pause >= 1) { CompleteTwo(); pause = 0; }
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
            check(!d.OverCapacity && (mode == Mode.DropsClicks || !d.WentIdle && d.FullWaits > 0), name + "queue use");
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
        var sequence = new Sequence();
        var amounts = new Dictionary<string, string> { [defense.Id] = "44" };
        sequence.Update(amounts, Catalog.Items);
        amounts[rocket.Id] = "86";
        sequence.Update(amounts, Catalog.Items);
        List<Ammo> Planned() => Request.Plan(amounts, sequence.Sorted(Catalog.Items))!.Select(r => r.Item).ToList();
        check(Planned().SequenceEqual([defense, rocket]), "items follow the order they were added");
        var swapped = new SimulatedMenu(0);
        new Assembly(swapped).Run(Request.Plan(amounts, sequence.Sorted(Catalog.Items))!);
        check(swapped.Sent.SequenceEqual(Enumerable.Repeat(defense, 44).Concat(Enumerable.Repeat(rocket, 86))), "reversed order");
        sequence.Move(Planned(), 0, 1);
        check(Planned().SequenceEqual([rocket, defense]), "move down");
        sequence.Move(Planned(), 1, -1);
        check(Planned().SequenceEqual([defense, rocket]), "move up");
        sequence.Move(Planned(), 0, -1);
        amounts[defense.Id] = "";
        sequence.Update(amounts, Catalog.Items);
        amounts[defense.Id] = "5";
        sequence.Update(amounts, Catalog.Items);
        check(Planned().SequenceEqual([defense, rocket]), "retyping keeps the place");
        sequence.Trim(new Dictionary<string, string> { [rocket.Id] = "3" });
        check(sequence.Ids.SequenceEqual([rocket.Id]), "trim");
        var sample = new Ammo("On screen", "SAMPLE-42", 12300, 0);
        amounts[sample.Id] = "1";
        sequence.Update(amounts, Catalog.Items.Prepend(sample));
        sequence.Move([sample, rocket], 0, 1);
        sequence.Move([sample, rocket], 1, -1);
        check(sequence.Sorted(Catalog.Items.Prepend(sample)).Take(2).SequenceEqual([sample, rocket]), "extra stays first");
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

/// <summary>The run history, its explanations and the report.</summary>
static class Runs
{
    /// <summary>One order that loses the server and one that finishes.</summary>
    public static (RunRecord Lost, RunRecord Done) Fill(RunStore store)
    {
        RunRecord Play(DateTime date, StressTest.Trouble trouble)
        {
            List<Request> order = [new(Catalog.Items.First(i => i.Name == "AMRAAM-ER"), 200), new(Catalog.Items[0], 90)];
            var game = new StressTest.Game(trouble, 67_000, [], 5, "Rockets", 90_000);
            var recorder = new Recorder(store, false, order, () => game.Now, date);
            var engine = new Assembly(game) { Observer = recorder };
            var (cause, message) = (Cause.Finished, "Confirmed 290 requests.");
            try { engine.Run(order); } catch (Halt h) { (cause, message) = (h.Cause, h.Message); }
            recorder.End(cause, engine.Stage, message);
            return recorder.Run;
        }
        var done = Play(new DateTime(2026, 12, 28, 20, 0, 0), new() { Dark = [new(60, 90)], Skips = n => n % 40 == 7 });
        var lost = Play(new DateTime(2026, 12, 28, 21, 30, 0), new() { Drop = 100 });
        return (lost, done);
    }

    public static void Run(Action<bool, string> check)
    {
        var folder = Path.Combine(Path.GetTempPath(), "assembly-desk-test-" + Guid.NewGuid().ToString("N"));
        var store = new RunStore(folder);
        try
        {
            var (lost, done) = Fill(store);
            var loaded = store.Load();
            check(loaded.Select(r => r.Id).SequenceEqual([lost.Id, done.Id]) && loaded[0].Events.SequenceEqual(lost.Events) && loaded[0].Cause == Cause.Connection, "saved runs");
            check(done is { Cause: Cause.Finished, Accepted: 290 } && done.Clicks >= 290 && done.OwnSeconds > 20, $"finished run: {Diagnosis.Totals(done)}");
            check(lost.Clicks - lost.Accepted <= Assembly.Capacity && lost.LastNumbers != null && Diagnosis.Explain(lost).Advice.Contains(lost.LastNumbers), $"lost run: {Diagnosis.Report(lost)}");
            check(lost.Events.Any(e => e.Text.Contains("IDLE with items still waiting")), "no sign of the frozen queue");
            foreach (var cause in Enum.GetValues<Cause>())
                check(Diagnosis.Explain(new RunRecord { Cause = cause, CheckOnly = cause == Cause.Menu }) is { Title.Length: > 5, Advice.Length: > 5 }, $"{cause} has no explanation");
            check(Diagnosis.Clean("Read “STORAGE 12 / 00 (+4) SomePlayer: hi there” and “ASSEMBLY QUEUE / IDLE”.") == "Read “STORAGE 12 / 00 (+4) …: … …” and “ASSEMBLY QUEUE / IDLE”.", "a name stays in the report");

            // Pictures: kept for a stop, never more than allowed, and a disposed one does no harm.
            var time = 0.0;
            var recorder = new Recorder(store, true, [], () => time, new DateTime(2026, 12, 28, 22, 0, 0));
            for (var n = 0; n < 60; n++)
            {
                using var panel = new SKBitmap(40, 30);
                time += 100;
                for (var k = 0; k < 4; k++) recorder.Look(Menu.Missing(panel), new Reading(), 3, false);
                recorder.Look(new Menu([], new Storage(1, 0)), new Reading { Menu = true, Storage = new Storage(1, 0) }, 0, true);
            }
            check(Directory.GetFiles(store.FolderOf(recorder.Run.Id), "*.png").Length == Recorder.MostPictures, "number of pictures");
            var gone = new SKBitmap(40, 30);
            recorder.Look(Menu.Missing(gone), new Reading(), 3, false);
            gone.Dispose();
            recorder.End(Cause.Focus, "x", "y");
            for (var n = 0; n < 5000; n++) recorder.Note(NoteKind.Doubted, $"{n}");
            check(recorder.Run.Events.Count <= Recorder.MostEvents && recorder.Run.Dropped > 0 && recorder.Run.Events[^1].Text == "4999", "long run");

            // Only the newest runs stay, and nothing else in the folder is touched.
            Directory.CreateDirectory(Path.Combine(folder, "mine"));
            for (var n = 0; n < 25; n++) _ = new Recorder(store, true, [], () => 0, new DateTime(2027, 1, 1, 0, 0, n));
            check(store.Load().Count == RunStore.Most && Directory.Exists(Path.Combine(folder, "mine")), "trimmed history");
            File.WriteAllText(Path.Combine(store.FolderOf(store.Load()[0].Id), "run.json"), "{broken");
            check(store.Load().Count == RunStore.Most - 1, "broken record");
        }
        finally { Directory.Delete(folder, true); }
        Console.WriteLine("Runs done");
    }
}

/// <summary>Real pictures of the menu during a sale and on the night the connection was lost, and made-up labels.</summary>
static class Pictures
{
    public static void Run(string folder, Action<bool, string> check)
    {
        using var reader = new Reader();
        SKBitmap Load(string name)
        {
            using var raw = SKBitmap.Decode(Path.Combine(folder, name + ".png"));
            return raw.Copy(SKColorType.Bgra8888);
        }
        // The GBI button in "while building" is cut off at the bottom edge, so it must not be clicked there.
        foreach (var (name, item, from, to) in new[]
        {
            ("sale-one-line", "Tamir", 815, 910), ("sale-two-lines", "IRIS-T SLM Missile", 777, 873), ("sale-while-building", "Stunner Missile", 352, 434),
            ("sale-cruise-tab", "Tomahawk", 886, 972), ("normal", "AMRAAM-ER", 814, 914),
        })
        {
            using var picture = Load(name);
            var labels = reader.Labels(picture);
            var menu = Menu.Read(picture, labels, reader);
            var hits = Catalog.Items.Where(i => menu.Button(i) != null).ToList();
            check(menu.Recognized && hits is [var hit] && hit.Name == item, $"{name}: expected {item}, found {string.Join(", ", hits.Select(h => h.Name))} in {string.Join(" | ", labels.Where(l => l.Box.X > 1020).Select(l => l.Text))}");
            foreach (var h in hits) check(((menu.Button(h)!.Value.Y - menu.Area.Y) / menu.Area.H * 1150) is var y && y > from && y < to, $"{name}: click at {y}");
            check(menu.Storage is { } s && reader.Agree(picture, labels, s), $"{name}: counters {menu.Reading}");
            check(!Menu.Disconnected(labels) && !menu.Reading.Frozen, $"{name} passed for a lost connection");
        }
        using (var frozen = Load("frozen"))
        {
            var labels = reader.Labels(frozen);
            var menu = Menu.Read(frozen, labels, reader);
            check(menu.Reading.Frozen && !Menu.Disconnected(labels), $"frozen queue: {menu.Reading}");
            check(reader.Reread(frozen, labels, _ => true) == null, "frozen queue read as good counters");
        }
        using (var message = Load("disconnected"))
        {
            check(Menu.Disconnected(reader.Labels(message)), $"Disconnected message: {string.Join(" | ", reader.Labels(message).Select(l => l.Text))}");
            // Common window sizes.
            foreach (var (w, h) in new[] { (1920, 1080), (1366, 768), (2560, 1440) })
            {
                using var small = message.Resize(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque), new SKSamplingOptions(SKCubicResampler.Mitchell));
                check(Menu.Disconnected(reader.Labels(small)), $"Disconnected message at {w}x{h}: {string.Join(" | ", reader.Labels(small).Select(l => l.Text))}");
            }
        }

        static Ammo Named(string name) => Catalog.Items.First(i => i.Name == name);
        static Menu Made(params (string Text, double Y)[] lines) => new(lines.Select(l => new LabelBox(l.Text, new Box(1212, l.Y - 10, 200, 20))).ToList(), null);
        Ammo amraam = Named("AMRAAM-ER"), cruise = Named("Supersonic Cruise"), radiation = Named("Anti-Radiation Missile");
        (Ammo Item, (string, double)[] Lines)[] good =
        [
            (amraam, [("ASSEMBLE AMRAAM-ER / $3,100", 800)]), (amraam, [("ASSEMBLE AMRAAM-ER / $1,550 -50%", 800)]),
            (amraam, [("ASSEMBLE AMRAAM-ER / $1,550-50%", 800)]), (amraam, [("ASSEMBLE AMRAAM-ER / $2,330 –25%", 800)]), (amraam, [("ASSEMBLE AMRAAM-ER | $3.100", 800)]),
            (cruise, [("ASSEMBLE SUPERSONIC CRUISE / $112,500", 800), ("-50%", 822)]), (cruise, [("ASSEMBLE SUPERSONIC CRUISE / $112,500 -50%", 800)]),
            (radiation, [("ASSEMBLE ANTI-RADIATION MISSILE /", 800), ("$26,250", 822)]), (radiation, [("ASSEMBLE ANTI-RADIATION MISSILE /", 800), ("$13,130 -50%", 822)]),
            (radiation, [("ASSEMBLE ANTI-RADIATION MISSILE /", 800), ("$13,130", 822), ("-50%", 834)]),
        ];
        foreach (var (item, lines) in good)
        {
            check(Catalog.Items.Where(i => Made(lines).Button(i) != null).SequenceEqual([item]), $"not accepted: {lines[0]}");
            check(Made(lines).OtherPrice(item) == null, $"called a wrong price: {lines[0]}");
        }
        (Ammo Item, (string, double)[] Lines)[] bad =
        [
            (amraam, [("ASSEMBLE AMRAAM-ER / $1,550", 800)]), (amraam, [("ASSEMBLE AMRAAM-ER / $3,100 -50%", 800)]), (amraam, [("ASSEMBLE AMRAAM-ER / $4,650 +50%", 800)]),
            (amraam, [("ASSEMBLE AMRAAM-ER / $4,650", 800)]), (amraam, [("ASSEMBLE AMRAAM-ER / $4,650 50%", 800)]), (amraam, [("ASSEMBLE AMRAAM-ER / $1,850 -50%", 800)]),
            (amraam, [("ASSEMBLE AMRAAM-ER / $155050%", 800)]), (amraam, [("ASSEMBLE AMRAAM-ER / -50%", 800)]), (amraam, [("ASSEMBLE AMRAAM / $1,550 -50%", 800)]),
            (cruise, [("ASSEMBLE SUPERSONIC CRUISE / $112,500", 940), ("-50%", 962)]),
        ];
        foreach (var (item, lines) in bad) check(Made(lines).Button(item) == null, $"accepted: {lines[0]}");
        check(Made(("ASSEMBLE AMRAAM-ER / $4,650", 800)).OtherPrice(amraam) == 4650, "didn't report the higher price");
        Console.WriteLine("Pictures done");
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
        var folder = Path.Combine(Path.GetTempPath(), "assembly-desk-test-" + Guid.NewGuid().ToString("N"));
        var store = new RunStore(folder);
        var file = Path.Combine(folder, "settings.json");
        var planner = new Planner(store, file);
        var window = new PlannerWindow(planner);
        window.Show();
        void Shot(string name, Avalonia.Controls.TopLevel? from = null)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            (from ?? window).CaptureRenderedFrame()!.Save(Path.Combine(output, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
        Shot("empty");
        Ammo hydra = Factory.Rocket.Find("Hydra 70")!, cruise = Factory.Rocket.Find("Supersonic Cruise")!, scud = Factory.Rocket.Find("Scud-B")!;
        check(Places.Limit == 80 && Places.Extra == 40 && planner.QueueLimit == 78, "usual limits");
        planner.SetAmount(hydra, "86");
        planner.SetAmount(cruise, "44");
        check(planner is { Total: 130, Cost: 86 * 150 + 44 * 325_000, Valid: true } && planner.Limit == planner.Cost * 2, "order totals");
        planner.Move(1, -1);
        check(planner.Order!.Select(o => o.Item).SequenceEqual([cruise, hydra]), "order not moved");
        Shot("order");
        // Each building has its own order and limit, and the choice stays after a restart.
        planner.Use(Factory.Munitions);
        check(planner.Selected.Count == 0 && Places.Limit == 40 && Places.Extra == 0, "munitions limits");
        planner.SetAmount(scud, "12");
        planner.SetLimit(45);
        Shot("munitions");
        check(new Planner(store, file) is { QueueLimit: 45 } later && later.Factory == Factory.Munitions && Places.Limit == 46, "settings not kept");
        planner.Use(Factory.Rocket);
        check(planner.Total == 130 && planner.QueueLimit == 78 && Places.Extra == 46, "first order not kept");
        File.WriteAllText(file, "{broken");
        check(new Planner(store, file) is { QueueLimit: 78 }, "broken settings");
        window.AskToStart();
        Shot("confirm");
        planner.SetAmount(scud, "x");
        check(!planner.Valid, "invalid text accepted");
        Runs.Fill(store);
        var debug = new DebugWindow(store, false);
        debug.Show(window);
        Shot("debug", debug);
        debug.Close();
        window.Close();
        Directory.Delete(folder, true);
        Console.WriteLine("Interface done");
    }
}
