using System.Text.RegularExpressions;

namespace AssemblyDesk;

/// <summary>Why a run ended.</summary>
public enum Cause
{
    Finished, User, Input, Focus, Window, Covered,
    /// <summary>Roblox lost its connection to the server.</summary>
    Connection,
    Menu, Counters, Storage, Receipt, Stalled, Button, Capture, Other,
}

/// <summary>A deliberate stop with a message for the user.</summary>
public sealed class Halt(string reason, Cause cause = Cause.Other) : Exception(reason)
{
    public Cause Cause { get; } = cause;
}

/// <summary>What one look at the game window produced.</summary>
public sealed partial record Reading
{
    /// <summary>The heading and both tabs were recognized.</summary>
    public bool Menu { get; init; }
    /// <summary>Text in the storage badge and the queue line.</summary>
    public string? Badge { get; init; }
    public string? Queue { get; init; }
    /// <summary>The counters, if both lines were readable and agreed with each other.</summary>
    public Storage? Storage { get; init; }
    /// <summary>Why the window couldn't be captured, if it couldn't.</summary>
    public string? Problem { get; init; }
    /// <summary>Roblox showed its Disconnected message instead of the menu.</summary>
    public bool Lost { get; init; }

    [GeneratedRegex(@"\(\+[1-9][0-9]?\)$")]
    private static partial Regex Waiting();

    /// <summary>Items are waiting, yet the queue line says that nothing is being built. The two can differ
    /// for a moment, but they only stay like this when the game has lost its server.</summary>
    public bool Frozen => Storage == null && Badge != null && Queue != null &&
        Waiting().IsMatch(AssemblyDesk.Storage.Compact(Badge)) &&
        AssemblyDesk.Storage.Compact(Queue) is "ASSEMBLYQUEUE/IDLE" or "ASSEMBLYQUEUEIDLE";
}

public enum NoteKind { Stage, OwnCount, Regained, Doubted, Clicked, Accepted, Slowed, Searched }

/// <summary>Receives everything a run does, on the run's worker thread.</summary>
public interface IRunObserver
{
    /// <summary>One look at the screen. <paramref name="own"/> is the app's own queue count at that moment.
    /// <paramref name="trusted"/> means the counters were readable and fit the clicks we sent.</summary>
    void Look(Menu? menu, Reading reading, int? own, bool trusted);
    void Note(NoteKind kind, string text, int count = 0);
}
