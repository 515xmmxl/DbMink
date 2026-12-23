using System.Collections.ObjectModel;

namespace DbMink.ViewModels;

public sealed class RedisConsoleEntry
{
    public int Number { get; init; }
    public string IndexText => "#" + Number;
    public string CommandText { get; init; } = "";
    public string ResultText { get; init; } = "";
    public bool IsError { get; init; }
    public long ElapsedMs { get; init; }
    public string TimeText => ElapsedMs + " ms";
}

public sealed class RedisConsoleState
{
    public event Action? Changed;
    public void Notify() => Changed?.Invoke();

    public string Input { get; set; } = "";
    public bool Running { get; set; }
    public int CurrentDb { get; set; }
    public string LastSummary { get; set; } = "就绪";
    public CancellationTokenSource? CurrentCts { get; set; }
    public int NextEntryNumber = 1;
    public ObservableCollection<RedisConsoleEntry> Entries { get; } = new();
    public List<string> History { get; } = new();
}
