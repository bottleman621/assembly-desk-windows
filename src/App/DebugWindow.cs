using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;

namespace AssemblyDesk;

/// <summary>What happened in the last runs, why each one ended, and what to do next.</summary>
public sealed class DebugWindow : Window
{
    private readonly RunStore store;
    private readonly ListBox list = new() { Background = Brushes.Transparent };
    private readonly StackPanel page = new() { Spacing = 12, Margin = new(20) };
    private List<RunRecord> runs = [];
    private string? live;
    private bool confirming;

    public DebugWindow(RunStore store, bool busy)
    {
        this.store = store;
        Title = "Assembly Desk · Debug";
        (Width, Height, MinWidth, MinHeight) = (900, 640, 700, 460);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = PlannerWindow.Back;
        var side = new Border { Background = PlannerWindow.Panel, Child = list, Padding = new(6) };
        var grid = new Grid { ColumnDefinitions = new("290,*"), Children = { side, new ScrollViewer { Content = page } } };
        Grid.SetColumn(grid.Children[1], 1);
        Content = grid;
        list.SelectionChanged += (_, _) => { confirming = false; Show(list.SelectedIndex >= 0 && list.SelectedIndex < runs.Count ? runs[list.SelectedIndex] : null); };
        Reload(busy);
    }

    private void Reload(bool busy)
    {
        runs = store.Load();
        live = busy && runs is [{ Cause: null } newest, ..] ? newest.Id : null;
        list.Items.Clear();
        foreach (var run in runs)
        {
            var what = run.CheckOnly ? "Menu check" : run.Requested == 1 ? "1 item" : $"{run.Requested:N0} items";
            var how = run.Id == live ? "Running now" : run.Cause switch { null => "App closed during it", Cause.Finished => "Finished", Cause.User => "You stopped it", _ => "Stopped by itself" };
            list.Items.Add(new StackPanel
            {
                Spacing = 2,
                Children = { PlannerWindow.Text($"{run.Began:d MMM HH:mm}  ·  {what}", weight: FontWeight.Medium), PlannerWindow.Text(how, run.Cause is null or Cause.Finished or Cause.User ? PlannerWindow.Muted : PlannerWindow.Amber, 12) },
            });
        }
        if (runs.Count > 0) list.SelectedIndex = 0; else Show(null);
    }

    private void Show(RunRecord? run)
    {
        page.Children.Clear();
        if (run == null)
        {
            page.Children.Add(PlannerWindow.Text("Nothing here yet", size: 18, weight: FontWeight.Bold));
            page.Children.Add(PlannerWindow.Text("Every order and menu check gets recorded here, with an explanation of how it ended.", PlannerWindow.Muted));
            return;
        }
        var running = run.Id == live;
        var (title, advice) = running ? ("This one is still going.", "Open this page again when it’s done to see how it ended.") : Diagnosis.Explain(run);
        page.Children.Add(PlannerWindow.Text(title, size: 20, weight: FontWeight.Bold));
        page.Children.Add(PlannerWindow.Text(advice));
        page.Children.Add(PlannerWindow.Text(Diagnosis.Totals(run), PlannerWindow.Muted));
        if (run.Message != "") page.Children.Add(PlannerWindow.Text($"Message: {run.Message}", PlannerWindow.Muted));

        var copy = PlannerWindow.Action("Copy report", PlannerWindow.Mint, PlannerWindow.Ink);
        copy.Click += async (_, _) =>
        {
            if (Clipboard == null) return;
            await Clipboard.SetTextAsync(Diagnosis.Report(run));
            copy.Content = "Copied";
        };
        var pictures = PlannerWindow.Action("Open pictures", PlannerWindow.Line, Brushes.White);
        pictures.IsVisible = run.Events.Any(e => e.Kind == "picture");
        ToolTip.SetTip(pictures, "Pictures can show other players’ names. Look at them before you share them.");
        pictures.Click += (_, _) => { if (Directory.Exists(store.FolderOf(run.Id))) Process.Start(new ProcessStartInfo(store.FolderOf(run.Id)) { UseShellExecute = true }); };
        var delete = PlannerWindow.Action(confirming ? "Really delete all runs?" : "Delete history", confirming ? PlannerWindow.Red : PlannerWindow.Line, Brushes.White);
        delete.IsEnabled = live == null;
        delete.Click += (_, _) =>
        {
            if (!confirming) { confirming = true; Show(run); return; }
            confirming = false;
            store.Trim(0);
            Reload(false);
        };
        page.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { copy, pictures, delete } });

        page.Children.Add(PlannerWindow.Text("What happened, newest first", size: 15, weight: FontWeight.Bold));
        foreach (var e in run.Events.AsEnumerable().Reverse().Take(200))
        {
            var row = new Grid { ColumnDefinitions = new("70,*") };
            var text = PlannerWindow.Text(e.Kind == "picture" ? $"Saved {e.Text}" : e.Text,
                e.Kind is "trouble" or "doubted" or "owncount" or "searched" or "slowed" ? PlannerWindow.Amber : null, 13);
            row.Children.Add(PlannerWindow.Text(Diagnosis.Clock(e.At), PlannerWindow.Muted, 13));
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            page.Children.Add(row);
        }
        if (run.Events.Count > 200 || run.Dropped > 0) page.Children.Add(PlannerWindow.Text("Older steps aren’t shown.", PlannerWindow.Muted, 12));
    }
}
