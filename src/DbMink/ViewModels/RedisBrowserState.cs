using System.Collections.ObjectModel;
using Avalonia.Media;
using DbMink.Models;
using DbMink.Providers;
using DbMink.Services;

namespace DbMink.ViewModels;

public sealed class RedisKeyListItem
{
    public bool IsGroup { get; init; }
    public string GroupName { get; init; } = "";
    public int GroupCount { get; init; }
    public bool IsExpanded { get; init; }
    public string Label { get; init; } = "";
    public string TypeLabel { get; init; } = "";
    public string Indent { get; init; } = "";
    public FontWeight FontWeight => IsGroup ? FontWeight.SemiBold : FontWeight.Normal;
    public RedisKeyEntry? Entry { get; init; }
    public override string ToString() => Label;
}

public sealed class RedisHashRow
{
    public byte[] FieldBytes { get; init; } = Array.Empty<byte>();
    public string Field { get; init; } = "";
    public bool FieldIsBinary { get; init; }
    public byte[] RawValueBytes { get; init; } = Array.Empty<byte>();
    public string Value { get; set; } = "";
    public bool ValueIsBinary { get; init; }
}
public sealed class RedisListRow
{
    public long Index { get; init; }
    public byte[] RawValueBytes { get; init; } = Array.Empty<byte>();
    public string Value { get; set; } = "";
    public bool IsBinary { get; init; }
}
public sealed class RedisSetRow
{
    public byte[] MemberBytes { get; init; } = Array.Empty<byte>();
    public string Member { get; init; } = "";
    public bool IsBinary { get; init; }
}
public sealed class RedisZSetRow
{
    public byte[] MemberBytes { get; init; } = Array.Empty<byte>();
    public string Member { get; init; } = "";
    public bool IsBinary { get; init; }
    public double Score { get; set; }
}

public sealed class RedisBrowserState
{
    public event Action? Changed;
    public void Notify() => Changed?.Invoke();

    public string Pattern { get; set; } = "*";
    public RedisKeyKind? TypeFilter { get; set; }
    public bool GroupByDelimiter { get; set; } = true;
    public string ScanCursor { get; set; } = "0";
    public bool HasMore { get; set; }
    public bool LoadingKeys { get; set; }
    public string KeyCountText { get; set; } = "尚未加载";
    public string StatusMessage { get; set; } = "";
    public List<RedisKeyEntry> LoadedKeys { get; } = new();
    public string? ExpandedGroup { get; set; }
    public ObservableCollection<RedisKeyListItem> KeyItems { get; } = new();

    public RedisKeyEntry? SelectedKey { get; set; }
    public RedisKeyMeta? Meta { get; set; }
    public bool IsMissing { get; set; }
    public bool LoadingDetail { get; set; }
    public long Version { get; set; }
    public CancellationTokenSource? LoadCts { get; set; }

    public string TtlText { get; set; } = "—";
    public string TtlInput { get; set; } = "";
    public string OriginalTtlInput { get; set; } = "";

    public string ViewMode { get; set; } = "Text"; // Text / JsonPreview / Hex
    public string DisplayValueText { get; set; } = "";
    public string PreviewMessage { get; set; } = "";
    public bool EditorReadOnly => ViewMode != "Text";
    public bool SaveStringEnabled => ViewMode == "Text" && !IsMissing && Meta?.Kind == RedisKeyKind.String;

    private string _editText = "";
    public string EditText { get => _editText; set { if (_editText == value) return; _editText = value; if (!SuppressDirtySync) DirtyChanged?.Invoke(); } }
    public bool SuppressDirtySync { get; set; }
    public Action? DirtyChanged { get; set; }
    public string OriginalText { get; set; } = "";
    public byte[] RawValueBytes { get; set; } = Array.Empty<byte>();
    public bool IsValueBinary { get; set; }
    public bool IsDirtyDraft => Meta?.Kind == RedisKeyKind.String && !IsMissing && EditText != OriginalText;

    public string FieldFilter { get; set; } = "";
    public string HashCursor { get; set; } = "0";
    public string HashNextCursor { get; set; } = "0";
    public bool HashHasMore { get; set; }
    public Stack<string> HashHistory { get; } = new();
    public ObservableCollection<RedisHashRow> HashRows { get; } = new();
    public RedisHashRow? SelectedHashRow { get; set; }

    public ObservableCollection<RedisListRow> ListRows { get; } = new();
    public long ListOffset { get; set; }
    public long ListTotal { get; set; }
    public bool ListHasNext { get; set; }
    public RedisListRow? SelectedListRow { get; set; }

    public ObservableCollection<RedisSetRow> SetRows { get; } = new();
    public string SetCursor { get; set; } = "0";
    public string SetNextCursor { get; set; } = "0";
    public bool SetHasMore { get; set; }
    public RedisSetRow? SelectedSetRow { get; set; }

    public ObservableCollection<RedisZSetRow> ZRows { get; } = new();
    public long ZOffset { get; set; }
    public long ZTotal { get; set; }
    public bool ZHasNext { get; set; }
    public RedisZSetRow? SelectedZRow { get; set; }

    public string FieldInput { get; set; } = "";
    public string ValueInput { get; set; } = "";
    public string IndexInput { get; set; } = "";
    public string MemberInput { get; set; } = "";
    public string ZMemberInput { get; set; } = "";
    public string ZScoreInput { get; set; } = "";
}