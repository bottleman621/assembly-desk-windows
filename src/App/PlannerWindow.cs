using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace AssemblyDesk;

public sealed class PlannerWindow : Window
{
    internal static readonly IBrush Back = Brush.Parse("#111417"), Mint = Brush.Parse("#6EE3BF"), Amber = Brush.Parse("#FFC766"), Panel = Brush.Parse("#1B2025"),
        Field = Brush.Parse("#121519"), Muted = Brush.Parse("#9AA3AB"), Ink = Brush.Parse("#111417"), Red = Brush.Parse("#C93A3A"),
        Line = Brush.Parse("#2C3238");

    private sealed record Row(Ammo Item, Border View, TextBox Quantity, Button Minus, Button Plus);

    private readonly Planner model;
    private readonly List<Row> rows = [];
    private readonly StackPanel list = new(), order = new() { Spacing = 10 };
    private readonly TextBox search = new() { PlaceholderText = "Search ammo", Background = Field, BorderThickness = new(0), MinHeight = 34 };
    private readonly ComboBox category = new() { Width = 150, MinHeight = 34 };
    private readonly TextBlock none = Text("No matching ammo", Muted), empty = Text("Type a quantity or use + to add ammo.", Muted);
    private readonly TextBlock items = Text("0", weight: FontWeight.Medium), cost = Text("$0", size: 18, weight: FontWeight.Bold),
        build = Text("–", weight: FontWeight.Medium), invalid = Text("Enter whole numbers from 0 to 999,999.", Amber),
        progressText = Text(""), left = Text("", Muted), status = Text(""), review = Text("", Amber), question = Text("");
    private readonly ProgressBar progress = new() { Foreground = Mint, MinWidth = 0 };
    private readonly StackPanel totals = new() { Spacing = 8 }, running = new() { Spacing = 8 }, idle = new() { Spacing = 10 };
    private readonly Button check = Action("Check menu", Line, Brushes.White), start = Action("Start", Mint, Ink), stop = Action("Stop", Red, Brushes.White),
        reset = Action("Reset", Line, Brushes.White), debug = Action("Debug", Line, Brushes.White), why = Action("See why", Line, Brushes.White), confirm = Action("Start countdown", Mint, Ink), cancel = Action("Cancel", Line, Brushes.White);
    private readonly Grid reviewBar = new() { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12 };
    private readonly Border dialog;
    private readonly ScrollViewer orderScroll;
    private Ammo? shownExtra;

    public PlannerWindow(Planner planner)
    {
        model = planner;
        Title = "Assembly Desk";
        (Width, Height, MinWidth, MinHeight) = (960, 740, 800, 620);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Back;
        var version = typeof(PlannerWindow).Assembly.GetName().Version!;

        var title = new StackPanel { Children = { Text("Rocket Works", size: 21, weight: FontWeight.Bold), Text($"Assembly planner · Windows {version.Major}.{version.Minor}", Muted) } };
        var limit = Text($"Queue limit {Assembly.Capacity}", Amber, weight: FontWeight.Medium);
        limit.VerticalAlignment = VerticalAlignment.Center;
        debug.VerticalAlignment = VerticalAlignment.Center;
        var header = Columns("*,Auto,Auto", title, limit, debug);

        category.Items.Add("All types");
        foreach (var g in Catalog.Items.Select(i => i.Group).Distinct()) category.Items.Add(g);
        category.SelectedIndex = 0;
        var filters = Columns("*,Auto", search, category);
        filters.Margin = new(14, 14, 14, 10);
        var heads = Columns("*,Auto,120", Text("AMMO", Muted, 11), Text("UNIT COST", Muted, 11), Center(Text("QUANTITY", Muted, 11)));
        heads.Margin = new(16, 0, 24, 8);
        var catalogPanel = Card(Rows("Auto,Auto,*", filters, heads, new ScrollViewer { Content = list }));

        var orderHead = Columns("*,Auto", Text("Your order", size: 17, weight: FontWeight.Bold), reset);
        orderScroll = new ScrollViewer { Content = order };
        empty.TextAlignment = TextAlignment.Center;
        empty.VerticalAlignment = VerticalAlignment.Center;
        totals.Children.Add(Pair("Items", items));
        totals.Children.Add(Pair("Est. game cash", cost));
        totals.Children.Add(Pair("Est. build time", build));
        ToolTip.SetTip(build, "Both assembly lines working, not counting items already in the queue");
        running.Children.AddRange([progress, progressText, left, stop]);
        idle.Children.Add(Text("Fills the queue to 63, then refills as both lines build. Check menu sends no clicks.", Muted, 12));
        idle.Children.Add(Columns("Auto,*", check, start));
        foreach (var b in new[] { start, stop }) b.HorizontalAlignment = HorizontalAlignment.Stretch;
        var middle = new Panel { Children = { orderScroll, empty }, Margin = new(0, 12) };
        var orderPanel = Card(Rows("Auto,*,Auto,Auto,Auto,Auto", orderHead, middle, invalid, totals, running, idle));
        orderPanel.Padding = new(16);
        foreach (var c in new Control[] { running, idle }) c.Margin = new(0, 12, 0, 0);

        var body = new Grid { ColumnDefinitions = new("*,320"), ColumnSpacing = 14, Children = { catalogPanel, orderPanel }, Margin = new(0, 16) };
        Grid.SetColumn(orderPanel, 1);

        var done = Action("Reviewed", Line, Brushes.White);
        done.Click += (_, _) => model.Reviewed();
        reviewBar.Children.AddRange([review, done]);
        Grid.SetColumn(done, 1);
        var footer = new StackPanel
        {
            Spacing = 7,
            Children = { reviewBar, Columns("*,Auto", status, why), Text("Switch to Roblox during the countdown, then leave the controls alone. Press Esc or switch apps to stop.", Muted, 12) },
        };

        var box = new Border
        {
            Background = Panel, BorderBrush = Line, BorderThickness = new(1), CornerRadius = new(14), Padding = new(22), Width = 430,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel
            {
                Spacing = 14,
                Children =
                {
                    Text("Start assembly?", size: 18, weight: FontWeight.Bold), question,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, confirm } },
                },
            },
        };
        dialog = new Border { Background = Brush.Parse("#B0000000"), Child = box, IsVisible = false };
        var main = Rows("Auto,*,Auto", header, body, footer);
        main.Margin = new(20);
        Content = new Panel { Children = { main, dialog } };

        foreach (var b in new[] { debug, why }) b.Click += (_, _) => new DebugWindow(model.Store, model.Busy).Show(this);
        search.TextChanged += (_, _) => Filter();
        category.SelectionChanged += (_, _) => Filter();
        reset.Click += (_, _) => model.Reset();
        check.Click += (_, _) => model.Start(true);
        stop.Click += (_, _) => model.Stop();
        cancel.Click += (_, _) => dialog.IsVisible = false;
        start.Click += (_, _) => AskToStart();
        confirm.Click += (_, _) => { dialog.IsVisible = false; model.Start(false); };
        model.Changed += Refresh;
        BuildRows();
        Refresh();
    }

    public void AskToStart()
    {
        if (!model.Valid || model.Busy) return;
        question.Text = $"Request {model.Total:N0} items for an estimated ${model.Cost:N0} of in-game cash. You have 6 seconds to switch to Roblox with Assembly Control open. Leave the mouse and keyboard alone while it scrolls and clicks. Press Esc to stop.";
        dialog.IsVisible = true;
    }

    private void BuildRows()
    {
        rows.Clear();
        list.Children.Clear();
        list.Children.Add(none);
        none.Margin = new(16);
        foreach (var item in model.Items)
        {
            var meta = item.VisibleOnly ? "Keep this button in view at Start"
                : $"{(item.Group == "Ballistic" ? "Ballistic · Standard" : item.Group)}  ·  {item.Seconds} s";
            var name = new StackPanel { Spacing = 2, Children = { Text(item.Name, weight: FontWeight.Medium), Text(meta, Muted, 12) } };
            var price = Text($"${item.Price:N0}", Muted);
            price.VerticalAlignment = VerticalAlignment.Center;
            var quantity = new TextBox
            {
                PlaceholderText = "0", Background = Field, Foreground = Mint, BorderThickness = new(0), Width = 62, MinWidth = 0, MinHeight = 28,
                Padding = new(4), TextAlignment = TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, MaxLength = 7,
            };
            Avalonia.Automation.AutomationProperties.SetName(quantity, $"{item.Name} quantity");
            var minus = Step("−", $"Remove one {item.Name}");
            var plus = Step("+", $"Add one {item.Name}");
            void Add(int n)
            {
                var value = Math.Clamp((Request.Parse(quantity.Text) ?? 0) + n, 0, 999_999);
                model.SetAmount(item, value == 0 ? "" : value.ToString());
            }
            minus.Click += (_, _) => Add(-1);
            plus.Click += (_, _) => Add(1);
            quantity.TextChanged += (_, _) => model.SetAmount(item, quantity.Text ?? "");
            var stepper = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { minus, quantity, plus } };
            var view = new Border { Padding = new(16, 9, 14, 9), BorderBrush = Line, BorderThickness = new(0, 0, 0, 1), Child = Columns("*,Auto,120", name, price, stepper) };
            rows.Add(new Row(item, view, quantity, minus, plus));
            list.Children.Add(view);
        }
        shownExtra = model.ExtraItem;
        Filter();
    }

    /// <summary>Items are made from top to bottom. The arrows change that.</summary>
    private Grid OrderRow(List<Ammo> chosen, int index)
    {
        var item = chosen[index];
        var count = Request.Parse(model.Amounts.GetValueOrDefault(item.Id));
        Button Small(string text, string label, bool enabled, Action act)
        {
            var b = Step(text, label);
            (b.Width, b.IsEnabled) = (24, enabled && !model.Busy);
            ToolTip.SetTip(b, label);
            b.Click += (_, _) => act();
            return b;
        }
        var first = chosen[0].VisibleOnly ? 1 : 0;
        var tools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                Small("↑", $"Make {item.Name} earlier", index > first, () => model.Move(index, -1)),
                Small("↓", $"Make {item.Name} later", index >= first && index + 1 < chosen.Count, () => model.Move(index, 1)),
                Small("×", $"Remove {item.Name}", true, () => model.Remove(item)),
            },
        };
        var row = Columns("Auto,*,Auto,Auto", Text($"{index + 1}", Muted, 12), Text(item.Name, size: 13, weight: FontWeight.Medium),
            count is { } n ? Text($"×{n:N0}", Mint, 13) : Text("Invalid", Amber, 13), tools);
        row.ColumnSpacing = 6;
        foreach (var c in row.Children) c.VerticalAlignment = VerticalAlignment.Center;
        return row;
    }

    private void Filter()
    {
        var text = search.Text ?? "";
        var group = category.SelectedIndex > 0 ? (string)category.SelectedItem! : null;
        foreach (var row in rows)
            row.View.IsVisible = (group == null || row.Item.Group == group) && row.Item.Name.Contains(text, StringComparison.OrdinalIgnoreCase);
        none.IsVisible = rows.All(r => !r.View.IsVisible);
    }

    private void Refresh()
    {
        if (model.ExtraItem != shownExtra)
        {
            search.Text = "";
            category.SelectedIndex = 0;
            BuildRows();
        }
        order.Children.Clear();
        foreach (var row in rows)
        {
            var text = model.Amounts.GetValueOrDefault(row.Item.Id, "");
            if ((row.Quantity.Text ?? "") != text) row.Quantity.Text = text;
            var count = Request.Parse(text);
            row.Quantity.Foreground = count == null ? Amber : Mint;
            row.View.Background = count == null ? Brush.Parse("#18FFC766") : count > 0 ? Brush.Parse("#0E6EE3BF") : null;
            row.Quantity.IsEnabled = !model.Busy;
            row.Minus.IsEnabled = !model.Busy && count > 0;
            row.Plus.IsEnabled = !model.Busy && count is null or < 999_999 && !model.Busy;
        }
        var chosen = model.Selected;
        for (var n = 0; n < chosen.Count; n++) order.Children.Add(OrderRow(chosen, n));
        var selected = order.Children.Count > 0;
        var valid = model.Order != null;
        var ordering = model.Busy && !model.Checking;
        empty.IsVisible = !selected;
        orderScroll.IsVisible = selected;
        invalid.IsVisible = !valid;
        totals.IsVisible = valid && !ordering;
        items.Text = $"{model.Total:N0}";
        cost.Text = $"${model.Cost:N0}";
        build.Text = !selected || !valid ? "–" : model.Untimed ? "Unknown" : BuildTime.Text(BuildTime.Estimate(model.Order!));
        running.IsVisible = model.Busy;
        idle.IsVisible = !model.Busy;
        progress.IsVisible = progressText.IsVisible = ordering;
        progress.Maximum = Math.Max(1, model.Total);
        progress.Value = model.Confirmed;
        progressText.Text = $"{model.Confirmed:N0} confirmed  ·  {Math.Max(0, model.Total - model.Confirmed):N0} left";
        left.IsVisible = ordering && model.SecondsLeft != null && !model.Untimed;
        left.Text = $"About {BuildTime.Text(model.SecondsLeft ?? 0)} until all are built";
        start.IsEnabled = model.Valid;
        reset.IsEnabled = !model.Busy && (selected || model.ExtraItem != null);
        reviewBar.IsVisible = model.ReviewItem != null;
        why.IsVisible = model.Stopped && !model.Busy;
        review.Text = $"{model.ReviewCount} × {model.ReviewItem?.Name} unverified and excluded from retries. Check your game queue before adding any again.";
        status.Text = model.Status == "" ? "Open Rocket Works in a large or full-screen Roblox window." : model.Status;
    }

    internal static TextBlock Text(string text, IBrush? color = null, double size = 14, FontWeight weight = FontWeight.Normal) =>
        new() { Text = text, Foreground = color ?? Brushes.White, FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap };

    private static TextBlock Center(TextBlock t) { t.TextAlignment = TextAlignment.Center; return t; }

    internal static Button Action(string text, IBrush back, IBrush fore) => new()
    {
        Content = text, Background = back, Foreground = fore, FontWeight = FontWeight.SemiBold, CornerRadius = new(8), Padding = new(14, 8),
        HorizontalContentAlignment = HorizontalAlignment.Center,
    };

    private static Button Step(string text, string label)
    {
        var b = new Button { Content = text, Background = Brushes.Transparent, Width = 28, Height = 28, Padding = new(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetName(b, label);
        return b;
    }

    private static Grid Pair(string label, Control value) => Columns("*,Auto", Text(label, Muted), value);

    private static Border Card(Control child) => new() { Background = Panel, CornerRadius = new(14), Child = child, ClipToBounds = true };

    private static Grid Columns(string widths, params Control[] children)
    {
        var grid = new Grid { ColumnDefinitions = new(widths), ColumnSpacing = 10 };
        for (var i = 0; i < children.Length; i++) { Grid.SetColumn(children[i], i); grid.Children.Add(children[i]); }
        return grid;
    }

    private static Grid Rows(string heights, params Control[] children)
    {
        var grid = new Grid { RowDefinitions = new(heights) };
        for (var i = 0; i < children.Length; i++) { Grid.SetRow(children[i], i); grid.Children.Add(children[i]); }
        return grid;
    }
}
