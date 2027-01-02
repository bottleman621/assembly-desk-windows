using AssemblyDesk;
using SkiaSharp;
using StressTest;
using Menu = AssemblyDesk.Menu;

/// <summary>The two factories: real pictures, prices, build times, and whole orders in a pretend menu.</summary>
static class FactoryTests
{
    sealed record Shown(string File, Factory Factory, int Stored, int Pending, string Selected, int? Price, bool Five = true, bool Full = false, params string[] Cards);

    static readonly Factory Rocket = Factory.Rocket, Munitions = Factory.Munitions;
    static readonly Shown[] Real =
    [
        new("munitions-idle", Munitions, 76_097, 0, "Fateh-110", 14_000, Cards: ["Scud-B", "Cluster Missile", "Anti-Radiation Missile"]),
        new("munitions-one", Munitions, 76_097, 1, "Fateh-110", 14_000, Cards: ["Shahed-238", "Vulture-X"]),
        new("munitions-pointer", Munitions, 76_098, 0, "Fateh-110", 14_000),
        new("munitions-five", Munitions, 76_099, 0, "Fateh-110", 14_000, Five: false),
        new("munitions-queue", Munitions, 76_101, 8, "Fateh-110", 14_000, Five: false),
        // The prices are 6% lower.
        new("rocket-live", Rocket, 76_446, 0, "Decoys x3", 5_410, Cards: ["Tomahawk", "FPV Drone"]),
        new("rocket-top", Rocket, 76_109, 0, "Fateh-110", 14_000, Cards: ["Scud-B", "Cluster Missile"]),
        new("rocket-middle", Rocket, 76_109, 0, "Hydra 70", 150, Cards: ["Tomahawk", "Stealth Cruise"]),
        new("rocket-bottom", Rocket, 76_109, 0, "Hydra 70", 150, Cards: ["THAAD Interceptor", "GBI Interceptor"]),
        // The AUTO KEEP row pushes the name up.
        new("rocket-auto-keep", Rocket, 96_471, 0, "Supersonic Cruise", 572_000, Cards: ["Tomahawk", "Supersonic Cruise"]),
        // Three lines are building and the button says QUEUE FULL.
        new("rocket-full", Rocket, 96_848, 48, "Supersonic Cruise", null, false, true),
        // Both factories' places are in use, and then all of them. The button has two lines of text now.
        new("rocket-both-queues", Rocket, 96_741, 107, "Stealth Cruise", 45_760),
        new("rocket-assembly-full", Rocket, 96_746, 120, "Stealth Cruise", null, false, true),
        // Only the Munitions Factory's line is building, in one wide bar.
        new("rocket-third-line", Rocket, 98_033, 33, "Supersonic Cruise", 286_000),
        // The digits of 98,116 touch.
        new("rocket-touching-digits", Rocket, 98_116, 0, "Supersonic Cruise", 286_000),
    ];

    static void Limits(int limit = 63, int extra = 0) => (Places.Limit, Places.Extra) = (limit, extra);
    static Ammo Item(string name) => Rocket.Find(name)!;
    static List<Request> Order(params (string Name, int Count)[] lines) => lines.Select(l => new Request(Item(l.Name), l.Count)).ToList();
    static Game Play(Factory factory, Trouble? trouble = null, IEnumerable<Ammo>? queue = null, Ammo? chosen = null) =>
        new(trouble ?? new(), 52_092, queue ?? [], 1, "Rockets", 1e6, factory, chosen ?? factory.Items[0]);

    public static void Run(Action<bool, string> check)
    {
        Lists(check);
        try { Orders(check); } finally { Limits(); }
        Console.WriteLine("Factories done");
    }

    static void Lists(Action<bool, string> check)
    {
        check(Rocket.Items.Count == 39 && Munitions.Items.Count == 20 && Munitions.Items.All(Rocket.Items.Contains), "number of items");
        check(Rocket.Items.Select(i => i.Id).Distinct().Count() == 39, "an item is listed twice");
        check(Rocket.Items.All(i => FactoryCatalog.Limit(i) == i.Price * 2), "limits are twice the sale price");
        foreach (var old in Catalog.Items) check(Rocket.Items.FirstOrDefault(i => i.Id == old.Id)?.Seconds == old.Seconds, $"{old.Name} changed its build time");
        // As shown in the game and measured in real runs in January 2027.
        foreach (var (name, seconds) in new[] { ("Fajr-5", 2.7), ("Supersonic Cruise", 5.4), ("Stealth Cruise", 2.7), ("Decoys x3", 1.2) })
            check(BuildTime.Shown(Item(name), Rocket) == seconds, $"{name} takes {BuildTime.Shown(Item(name), Rocket)} s");

        check(FactoryText.Waiting("+76 WAITING") == 76 && FactoryText.Waiting("+0 WAITING") == null && FactoryText.Waiting("76 WAITING") == null, "waiting numbers");
        check(FactoryText.Number("96,741") == 96_741 && FactoryText.Number("847") == 847 && FactoryText.Number("96 41") == null && FactoryText.Number("9,41") == null, "numbers that lost a digit");
        check(FactoryText.Money("$1.95M") == 1_950_000 && FactoryText.Money("$528K") == 528_000 && FactoryText.Money("BUILD $5,410", true) == 5_410
            && FactoryText.Money("55,750") == null && FactoryText.Money("$5,410", true) == null, "prices");
        check(FactoryText.Name("Interceptor") == null && FactoryText.Name("DECOYS Y3") == null && FactoryText.Name("DECOYS Y3", true) == "Decoys x3", "names");
        check(FactoryText.Agreed([1, 2, 1, 2]) == null && FactoryText.Agreed([1, null, 1, 2]) == 1 && FactoryText.Agreed([1]) == null, "votes");
        check(Places.Parse(" 78 ") == 78 && Places.Parse("") == null && Places.Parse("4") == null && Places.Parse("7800") == null, "queue limits");
    }

    /// <summary>The real pictures as they are, or with a width only inside a window of that size, as the menu sits in the game.</summary>
    public static void Pictures(string folder, Action<bool, string> check, int size = 0)
    {
        using var reader = new Reader();
        SKBitmap Load(string name)
        {
            using var raw = SKBitmap.Decode(Path.Combine(folder, name + ".png"));
            return raw.Copy(SKColorType.Bgra8888);
        }
        void Compare(Menu menu, Shown shown, string where)
        {
            if (menu.Factory is not { } view) { check(false, $"{where}: no factory"); return; }
            check(view.Factory == shown.Factory && menu.Storage == new Storage(shown.Stored, shown.Pending) && view.Selected == shown.Selected && view.Price == shown.Price,
                $"{where}: {view.Factory} {menu.Reading.Badge}, {menu.Reading.Queue}, {view.Selected} {view.Price}");
            check((view.Build != null) == (shown.Price != null) && view.Full == shown.Full && (view.Idle == (shown.Pending == 0)), $"{where}: Build");
            check(shown.Cards.All(c => view.Card(c) != null), $"{where}: cards {string.Join(", ", view.Cards.Select(c => c.Name))}");
            var offered = shown.Factory.Items.Where(i => menu.Button(i) != null).Select(i => i.Name).ToList();
            check(offered.SequenceEqual(shown.Price == null ? [] : [shown.Selected]), $"{where}: offers {string.Join(", ", offered)}");
        }
        if (size == 0) foreach (var shown in Real)
        {
            using var picture = Load(shown.File);
            var menu = Menu.Read(picture, reader.Labels(picture), reader);
            Compare(menu, shown, shown.File);
            if (menu.Factory is not { } view) continue;
            check((view.Five != null) == shown.Five, $"{shown.File}: x5");
            check(menu.Storage is { } s && FactoryReader.Agree(picture, view, reader, s), $"{shown.File}: the second opinion");
            check(!FactoryReader.Agree(picture, view, reader, new Storage(shown.Stored + 10, shown.Pending)), $"{shown.File}: agreed with a wrong number");
            var place = FactoryReader.Place(picture, menu.Area);
            check(shown.Full ? place == null : place is { } p && p.Idle == (shown.Pending == 0) && Math.Abs(p.Y - view.Build!.Value.Y) < 0.001, $"{shown.File}: quick look {place}");
        }

        foreach (var (w, h) in new[] { (1920, 1080), (2560, 1440), (3840, 2160), (1680, 1050), (1600, 900), (1366, 768) }.Where(s => s.Item1 == size))
            foreach (var shown in new[] { Real[0], Real[4], Real[11] })
            {
                using var picture = Load(shown.File);
                using var screen = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque));
                var height = h * 0.9f;
                var width = height * picture.Width / picture.Height;
                float left = (w - width) * 0.6f, top = h * 0.05f;
                using (var canvas = new SKCanvas(screen))
                {
                    canvas.Clear(new SKColor(52, 70, 60));
                    using var image = SKImage.FromBitmap(picture);
                    canvas.DrawImage(image, SKRect.Create(left, top, width, height), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                }
                var where = $"{shown.File} at {w}x{h}";
                try
                {
                    var menu = Menu.Locate(screen, reader);
                    Compare(menu, shown, where);
                    // Truth comes from the drawn rectangle, not from detection.
                    var y = top + (shown.Pending == 0 ? picture.Height - 82 : picture.Height - 163) / (double)picture.Height * height;
                    if (menu.Factory?.Build is { } b) check(Math.Abs(b.X * w - left - 1300 / 1660.0 * width) < width * 0.01 && b.Y * h > y && b.Y * h < y + height * 0.034, $"{where}: click at {b}");
                    // The next look goes straight to the same place.
                    var again = Menu.Locate(screen, reader, menu.Area);
                    Compare(again, shown, where + " again");
                    again.Panel?.Dispose();
                    menu.Panel?.Dispose();
                }
                catch (Halt halt) { check(false, $"{where}: {halt.Message}"); }
            }
        Console.WriteLine($"Factory pictures done{(size == 0 ? "" : $" at {size}")}");
    }

    static void Orders(Action<bool, string> check)
    {
        // The estimate has to agree with a game that has the same rules. 500 Arrow 3 took 1,044 s in the real one.
        foreach (var (factory, order) in new[] { (Rocket, Order(("Arrow 3 Interceptor", 500))), (Rocket, Order(("Decoys x3", 30))), (Rocket, Order(("Supersonic Cruise", 300), ("Hydra 70", 60))),
            (Rocket, Order(("Hydra 70", 300), ("Supersonic Cruise", 60))), (Rocket, Order(("Supersonic Cruise", 4000))), (Munitions, Order(("Scud-B", 100))) })
        {
            if (factory == Rocket) Limits(80, 40); else Limits(40);
            var pace = BuildTime.Upgrades / (factory == Munitions ? BuildTime.Fast : 1);
            var game = Play(factory, new() { Pace = (pace, pace) }, chosen: order[0].Item);
            var engine = new Assembly(game, factory);
            double began = 0, guess = BuildTime.Estimate(order, factory);
            engine.Report = (_, _) => { if (began == 0 && game.Accepted.Count > 0) began = game.Now; };
            engine.Run(order);
            double sent = game.Now, said = engine.SecondsLeft!.Value;
            while (game.Pending > 0) game.Wait(0.5);
            var took = game.Now - began;
            check(Math.Abs(guess - took) < 3 + took * 0.04 && Math.Abs(said - (game.Now - sent)) < 8,
                $"{order[0].Item.Name}: guessed {guess:0} s for {took:0} s, and {said:0} s at the end for {game.Now - sent:0} s");
        }

        // The whole limit is used, and no more.
        foreach (var factory in Factory.All)
        {
            Limits(factory.UsualLimit + factory.Lines, factory == Rocket ? 40 : 0);
            var game = Play(factory);
            new Assembly(game, factory).Run([new(factory.Items.First(i => i.Seconds > 3 && !factory.Shares(i)), 200)]);
            check(game.Accepted.Count == 200 && game.Refused == 0 && game.Most >= Places.Limit - 5 && game.Most <= Places.Limit, $"{factory}: {game.Most} queued at most, {game.Refused} refused");
        }

        Limits(80, 40);
        // Both factories make Supersonic Cruise, so it uses all places and three lines.
        var missile = Item("Supersonic Cruise");
        var pace3 = 1.8 / missile.Seconds;
        var together = Play(Rocket, new() { Pace = (pace3, pace3) });
        new Assembly(together, Rocket).Run([new(missile, 400)]);
        check(together.Accepted.Count == 400 && together.Refused == 0 && 400 / together.Now > 1.4 && together.ClicksKeep == 0, $"shared ammo: {together.Accepted.Count} in {together.Now:0} s, {together.Refused} refused");

        // Rockets and Munitions ammo in one order: 80 places for the rockets and 40 on top.
        foreach (var order in new[] { Order(("Hydra 70", 300), ("Supersonic Cruise", 60)), Order(("Supersonic Cruise", 60), ("Hydra 70", 300)), Order(("Fajr-5", 60), ("Kinzhal", 90), ("Hydra 70", 90), ("Zolfaghar", 50)) })
        {
            var game = Play(Rocket);
            var engine = new Assembly(game, Rocket);
            engine.Run(order);
            var wanted = order.Sum(o => o.Count);
            Console.WriteLine($"  {string.Join(" + ", order.Select(o => $"{o.Count} {o.Item.Name}"))}: ordered in {game.Now:0} s, {game.Most} queued at most, {game.Refused} refused");
            check(game.Accepted.Count == wanted && engine.Confirmed == wanted && game.Most is > 110 and <= 120 && game.Idle < 5 && game.ClicksKeep == 0, $"mixed order: {game.Accepted.Count} of {wanted}, {game.Most} at most, idle {game.Idle:0} s");
            foreach (var kind in new[] { true, false })
                check(game.Accepted.Where(i => Rocket.Shares(i) == kind).SequenceEqual(order.Where(o => Rocket.Shares(o.Item) == kind).SelectMany(o => Enumerable.Repeat(o.Item, o.Count))), "mixed order: not in the order that was asked for");
        }
        // 80 rockets are queued already: the Munitions Factory's 40 places are still free. And the other way round.
        foreach (var (queued, count, item) in new[] { (Item("Hydra 70"), 80, missile), (Item("Kinzhal"), 60, Item("Hydra 70")) })
        {
            var game = Play(Rocket, queue: Enumerable.Repeat(queued, count));
            var engine = new Assembly(game, Rocket);
            var reached = double.PositiveInfinity;
            engine.Report = (_, _) => { if (engine.Confirmed >= 30) reached = Math.Min(reached, game.Now); };
            engine.Run([new(item, 40)]);
            check(game.Accepted.Count == 40 && reached < 60, $"{item.Name} on top of {count} {queued.Name}: {reached} s");
        }

        Limits();
        foreach (var factory in Factory.All)
        {
            var order = factory == Rocket ? Order(("Hydra 70", 86), ("GBI Interceptor", 7), ("Stinger", 44)) : Order(("Nuclear Missile", 4), ("Scud-B", 130), ("MQ-9 Reaper", 23));
            var wanted = order.SelectMany(o => Enumerable.Repeat(o.Item, o.Count)).ToList();
            bool Right(Game game) => game.Accepted.OrderBy(factory.Shares).SequenceEqual(wanted.OrderBy(factory.Shares));
            Halt? Stop(Game game, Factory set, List<Request> lines)
            {
                try { new Assembly(game, set).Run(lines); return null; } catch (Halt halt) { return halt; }
            }
            var plain = Play(factory);
            check(Stop(plain, factory, order) == null && Right(plain), $"{factory}: {plain.Accepted.Count} of {wanted.Count}");

            // The other building is open: say so, and don't click.
            var other = factory == Rocket ? Munitions : Rocket;
            var wrong = Play(other);
            var said = Stop(wrong, factory, order)?.Message ?? "";
            check(said.Contains(other.Title) && said.Contains(factory.Title) && wrong.Clicks == 0, $"wrong building: {said}");
            var strange = Play(factory);
            check(Stop(strange, factory, [new(new Ammo("Rockets", "Something", 10, 1), 1)]) != null && strange.Clicks == 0, "clicked for an unknown item");

            // The sale ends on the way. The order goes on at twice the price, but never above that.
            var sale = Play(factory, new() { Price = (item, time) => time < 30 ? item.Price : item.Price * 2 });
            check(Stop(sale, factory, order) == null && Right(sale), $"{factory}: stopped when the sale ended");
            var dear = Play(factory, new() { Price = (item, _) => item.Price * 2 + 1 });
            check(Stop(dear, factory, order) is { Cause: Cause.Button } && dear.Clicks == 0, $"{factory}: paid too much");

            // A menu check reads prices and never clicks.
            var looked = Play(factory, new() { Price = (item, _) => item.Price * 2 });
            var checker = new Assembly(looked, factory);
            var found = checker.Check();
            check(looked.Clicks == 0 && found.Contains(factory.Title) && found.Contains("No clicks sent") && checker.Prices.GetValueOrDefault(factory.Items[0].Id) == factory.Items[0].Price * 2, $"check: {found}");
        }
    }
}
