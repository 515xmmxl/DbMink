using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Collections.ObjectModel;

namespace DbMink.Models;

public enum DatabaseKind { MySQL, PostgreSQL, SqlServer, TDengine, Redis, SQLite }
public static class DatabaseKindExtensions
{
    public static string DisplayName(this DatabaseKind kind)=>kind switch{DatabaseKind.MySQL=>"MySQL",DatabaseKind.PostgreSQL=>"PostgreSQL",DatabaseKind.SqlServer=>"SQL Server",DatabaseKind.TDengine=>"TDengine",DatabaseKind.Redis=>"Redis",DatabaseKind.SQLite=>"SQLite",_=>kind.ToString()};
    public static string BadgeLetter(this DatabaseKind kind)=>kind switch{DatabaseKind.MySQL=>"M",DatabaseKind.PostgreSQL=>"P",DatabaseKind.SqlServer=>"S",DatabaseKind.TDengine=>"T",DatabaseKind.Redis=>"R",DatabaseKind.SQLite=>"L",_=>"?"};
    public static string DefaultColor(this DatabaseKind kind)=>kind switch{DatabaseKind.MySQL=>"#2A8F5F",DatabaseKind.PostgreSQL=>"#3E7FBF",DatabaseKind.SqlServer=>"#BF6618",DatabaseKind.TDengine=>"#7C5CD6",DatabaseKind.Redis=>"#DC382D",DatabaseKind.SQLite=>"#0F80CC",_=>"#7C5CD6"};
    public static readonly DatabaseKind[] SqlKinds=[DatabaseKind.MySQL,DatabaseKind.PostgreSQL,DatabaseKind.SqlServer,DatabaseKind.TDengine,DatabaseKind.SQLite];
}
public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    { if (EqualityComparer<T>.Default.Equals(field, value)) return false; field = value; Changed(name); return true; }
}
public sealed class ConnectionProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "新建连接";
    public string Group { get; set; } = "本地开发";
    public DatabaseKind Kind { get; set; }
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 3306;
    public string Database { get; set; } = "";
    public string Schema { get; set; } = "";
    public string Username { get; set; } = "root";
    public string Password { get; set; } = "";
    public string FilePath { get; set; } = "";
    public List<string> AttachedFiles { get; set; } = [];
    public bool ReadOnly { get; set; }
    public bool ForeignKeys { get; set; } = true;
    public bool Ssl { get; set; }
    public bool AllowPublicKeyRetrieval { get; set; }
    public bool IntegratedSecurity { get; set; }
    public int Timeout { get; set; } = 15;
    public string Timezone { get; set; } = "Asia/Shanghai";
    public SshOptions Ssh { get; set; } = new();
    public int MinimumPoolSize { get; set; }
    public int MaximumPoolSize { get; set; } = 100;
    public bool UsePooling { get; set; } = true;
    public bool Favorite { get; set; }
    public string Color { get; set; } = "";
    public override string ToString() => $"{Name} · {Kind}";
}
public sealed record DbObject(string Database, string Schema, string Name, string Kind,string Signature="",string Parent="")
{
    public override string ToString() => string.IsNullOrEmpty(Schema) ? Name : $"{Schema}.{Name}";
}
public sealed record ColumnInfo(string Name, string Type, bool Nullable, bool PrimaryKey, string Default, string Comment, bool IsTag = false, bool IsGenerated = false, bool HasDefault = false, bool IsIdentity = false, string GenerationExpression = "", bool Stored = false)
{
    public string Collation { get; init; }="";
    public string Extra { get; init; }="";
}
public sealed record IndexInfo(string Name, string Columns, string Kind);
public sealed record TableInfoEntry(string Label, string Value);
public sealed record TableInfo(IReadOnlyList<TableInfoEntry> Entries, string Comment = "");
public sealed record QueryResult(IReadOnlyList<string> Columns, IReadOnlyList<object?[]> Rows, long Affected, bool Truncated, IReadOnlyList<Type>? Types = null, IReadOnlyList<int>? PreviewColumns = null, IReadOnlyList<string>? ColumnTypes = null);
public sealed record QueryHistoryEntry(DateTimeOffset ExecutedAt,Guid ConnectionId,string ConnectionName,string Sql,long Elapsed,int Rows,string Database="")
{
    public override string ToString()=>$"{ExecutedAt.ToLocalTime():MM-dd HH:mm}  {ConnectionName} · {Elapsed} ms · {Rows} 行";
}
public sealed record BrowseSort(string Column, bool Descending);
public sealed record SavedQuery(Guid Id, Guid ConnectionId, string Database, string Name, string Sql, DateTimeOffset UpdatedAt);
public sealed class QueryTab : Observable
{
    public const string DefaultSql = "-- 在这里编写 SQL，按 Ctrl+R 或 ⌘R 执行\nSELECT 1;";
    private string _sql = DefaultSql;
    private string _savedSql=DefaultSql;
    public string SavedSql { get=>_savedSql; set{if(Set(ref _savedSql,value)){Changed(nameof(IsDirty));Changed(nameof(DisplayTitle));}} }
    public bool IsDirty => Sql != SavedSql;
    private string _title="查询";
    public string Title { get=>_title; set{if(Set(ref _title,value))Changed(nameof(DisplayTitle));} }
    public string DisplayTitle=>Title+(IsDirty || IsAuxDirty || Edits?.PendingCount>0 || Edits?.CommitUncertain==true?" •":"");
    public string Sql { get => _sql; set {if(Set(ref _sql,value)){Changed(nameof(IsDirty));Changed(nameof(DisplayTitle));}} }
    public string? FilePath { get; set; }
    private Guid? _savedQueryId;
    public Guid? SavedQueryId { get => _savedQueryId; set { if (Set(ref _savedQueryId, value)) { Changed(nameof(IsSavedQueryTab)); Changed(nameof(TypeLabel)); } } }
    public bool? EditorVisible { get; set; }
    private ConnectionProfile? _connection;
    public ConnectionProfile? Connection { get=>_connection; set{if(Set(ref _connection,value)){Changed(nameof(ContextLabel));Changed(nameof(DatabaseLabel));Changed(nameof(HasDatabaseLabel));}} }
    private string _schema="";
    public string Schema { get=>_schema; set{if(Set(ref _schema,value))Changed(nameof(ContextLabel));} }
    public string ContextLabel=>Connection is null?"尚未选择连接":IsRedisBrowserTab||IsRedisConsoleTab?$"{Connection.Name} / db{RedisDbIndex}":$"{Connection.Name} / {(Connection.Kind==DatabaseKind.SQLite?(string.IsNullOrWhiteSpace(Connection.FilePath)?"未选择数据库":System.IO.Path.GetFileName(Connection.FilePath)):(string.IsNullOrWhiteSpace(Connection.Database)?"未选择数据库":Connection.Database))}"+(string.IsNullOrWhiteSpace(Schema)?"":" / "+Schema);
    // 表标签在标题后用浅色小字显示库名，便于区分不同库的同名表
    public string DatabaseLabel
    {
        get
        {
            if(!IsTableTab)return "";
            var database=Connection?.Kind==DatabaseKind.SQLite?(string.IsNullOrWhiteSpace(Connection.FilePath)?"":System.IO.Path.GetFileName(Connection.FilePath)):(string.IsNullOrWhiteSpace(Table?.Database)?Connection?.Database:Table!.Database);
            return string.IsNullOrWhiteSpace(database)?"":"/ "+database;
        }
    }
    public bool HasDatabaseLabel=>DatabaseLabel.Length>0;
    private DbObject? _table;
    public DbObject? Table { get=>_table; set{if(Set(ref _table,value)){Changed(nameof(IsTableTab));Changed(nameof(IsQueryTab));Changed(nameof(IsSavedQueryTab));Changed(nameof(TypeLabel));Changed(nameof(DatabaseLabel));Changed(nameof(HasDatabaseLabel));}} }
    public bool IsCatalogTab { get; init; }
    public DbObject? StructureObject { get; init; }
    public bool IsStructureTab => StructureObject is not null;
    public bool IsRedisBrowserTab { get; init; }
    public bool IsRedisConsoleTab { get; init; }
    private int _redisDbIndex;
    public int RedisDbIndex { get => _redisDbIndex; set { if (Set(ref _redisDbIndex, value)) Changed(nameof(ContextLabel)); } }
    private bool _isAuxDirty;
    public bool IsAuxDirty { get => _isAuxDirty; set { if (Set(ref _isAuxDirty, value)) Changed(nameof(DisplayTitle)); } }
    public bool IsTableTab => Table is not null && !IsCatalogTab && !IsStructureTab && !IsRedisBrowserTab && !IsRedisConsoleTab;
    public bool IsQueryTab => Table is null && !IsCatalogTab && !IsStructureTab && !IsRedisBrowserTab && !IsRedisConsoleTab;
    public bool IsRedisTab => IsRedisBrowserTab || IsRedisConsoleTab;
    public bool IsSavedQueryTab => IsQueryTab && SavedQueryId is not null;
    public string TypeLabel => IsCatalogTab ? "表列表" : IsStructureTab ? "表结构" : IsRedisBrowserTab ? "Key 浏览" : IsRedisConsoleTab ? "命令行" : IsTableTab ? "表数据" : IsQueryTab ? (IsSavedQueryTab ? "已保存查询" : "查询") : "标签";
    public IReadOnlyList<ColumnInfo>? TableColumns { get; set; }
    public IReadOnlyList<int>? PreviewColumns { get; set; }
    public int Page { get; set; }
    public bool HasNextPage { get; set; }
    public BrowseSort? Sort { get; set; }
    public QueryResult? Result { get; set; }
    public IReadOnlyList<QueryResult> ResultSets { get; set; } = [];
    public int ResultIndex { get; set; }
    private Services.TableEditSession? _edits;
    public Services.TableEditSession? Edits
    {
        get=>_edits;
        set{
            if(ReferenceEquals(_edits,value))return;
            if(_edits is not null)_edits.Changed-=EditsChanged;
            _edits=value;
            if(value is not null)value.Changed+=EditsChanged;
            EditsChanged();
        }
    }
    private void EditsChanged()=>Changed(nameof(DisplayTitle));
    public string BrowseSql { get; set; } = "";
    public string Filter { get; set; } = "";
    public Services.TableFilter? AppliedFilter { get; set; }
    public int PageSize { get; set; } = 100;
    public void ClearBrowseState()
    {
        Table=null;TableColumns=null;PreviewColumns=null;Edits=null;
        BrowseSql="";Page=0;Filter="";AppliedFilter=null;Sort=null;HasNextPage=false;
    }
    public override string ToString() => Title;
}
public enum UnsavedDraftChoice { Cancel, Save, Discard }
public enum ObjectNodeKind { Connection, Database, Category, Table, View, Object, Column, Hint, QueryFolder, SavedQuery }
public sealed class ObjectNode : Observable
{
    public bool IsConnection { get; init; }
    public ObjectNodeKind Kind { get; init; } = ObjectNodeKind.Hint;
    public bool IsDatabase => Kind==ObjectNodeKind.Database;
    public bool IsCategory => Kind==ObjectNodeKind.Category;
    public bool IsQueryFolder => Kind==ObjectNodeKind.QueryFolder;
    public bool IsSavedQuery => Kind==ObjectNodeKind.SavedQuery;
    public bool IsCategoryLike => IsCategory || IsQueryFolder;
    public bool IsTable => Kind==ObjectNodeKind.Table;
    public bool IsView => Kind==ObjectNodeKind.View;
    public bool IsOtherObject => Kind==ObjectNodeKind.Object;
    public bool IsColumn => Kind==ObjectNodeKind.Column;
    public bool IsHint => Kind==ObjectNodeKind.Hint;
    public bool IsQueryHint { get; init; }
    public SavedQuery? SavedQuery { get; init; }
    private string _iconColor="#858B93";
    public string IconColor { get=>_iconColor; set=>Set(ref _iconColor,value); }
    public string ConnectionBadgeText => IsConnection ? Profile.Kind.BadgeLetter() : "";
    public string ConnectionKindLabel => IsConnection ? Profile.Kind.DisplayName() : "";
    public string ConnectionTooltip => IsConnection ? $"{Profile.Kind.DisplayName()} 连接" : "";
    private bool _isOpen;
    public bool IsOpen { get=>_isOpen; set {if(Set(ref _isOpen,value)){Changed(nameof(StatusColor));Changed(nameof(StatusTip));}} }
    public string StatusColor => IsOpen ? "#2FA84F" : "#A6ACB6";
    public string StatusTip => IsDatabase ? (IsOpen ? "已打开" : "已关闭") : (IsOpen ? "已连接" : "未连接");
    public bool ShowStatus => IsConnection || IsDatabase;
    private bool _visible = true;
    public bool Visible { get => _visible; set => Set(ref _visible,value); }
    private string _label="";
    public string Label { get=>_label; set=>Set(ref _label,value); }
    public ConnectionProfile Profile { get; init; } = null!;
    public DbObject? Object { get; init; }
    public string? Database { get; init; }
    public ObservableCollection<ObjectNode> Children { get; } = [];
    public bool Loaded { get; set; }
    public string? ParentStable { get; init; }
    public string BaseLabel { get; init; } = "";
    public bool IsLazyCategory { get; init; }
    public bool IsColumnCategory { get; init; }
    public DbObject? ColumnTable { get; init; }
    public bool IsLoadMoreHint { get; init; }
    public ObjectNode? LoadMoreOf { get; init; }
    private bool _isExpanded;
    public bool IsExpanded { get=>_isExpanded; set=>Set(ref _isExpanded,value); }
    private bool _isLoading;
    public bool IsLoading { get=>_isLoading; set=>Set(ref _isLoading,value); }
    private int _loadedCount;
    public int LoadedCount { get=>_loadedCount; set {if(Set(ref _loadedCount,value))RefreshCategoryLabel();} }
    private long? _totalCount;
    public long? TotalCount { get=>_totalCount; set {if(Set(ref _totalCount,value))RefreshCategoryLabel();} }
    public bool HasMore { get; set; }
    public void RefreshCategoryLabel()
    {
        if(!IsLazyCategory)return;
        Label=TotalCount is {} total ? $"{BaseLabel} ({LoadedCount} / {total})" : LoadedCount>0 ? $"{BaseLabel} ({LoadedCount})" : BaseLabel;
    }
    public override string ToString() => Label;
}
public sealed class AppSettings
{
    public bool Dark { get; set; }
    public const double DefaultEditorSize=15;
    public static string DefaultEditorFont=>OperatingSystem.IsMacOS()?"Menlo,Monaco,PingFang SC,monospace":
        OperatingSystem.IsWindows()?"Cascadia Code,Consolas,Microsoft YaHei UI,monospace":"JetBrains Mono,DejaVu Sans Mono,Noto Sans CJK SC,monospace";
    public double FontSize { get; set; } = DefaultEditorSize;
    public bool AutoCompletion { get; set; } = true;
    public bool HighlightCurrentLine { get; set; } = true;
    public bool WordWrap { get; set; }
    public bool LineNumbers { get; set; } = true;
    public double SidebarWidth { get; set; } = 220;
    public double Width { get; set; } = 1360;
    public double Height { get; set; } = 860;
    public bool WindowMaximized { get; set; } = true;
    public string FontFamily { get; set; } = DefaultEditorFont;
    public Dictionary<string,string> Shortcuts { get; set; } = new();
    public bool PersistLogs { get; set; } = true;
    public bool ContinueOnScriptError { get; set; }
    public double EditorRatio { get; set; } = 2.0/3;
    public bool TableDrawerOpen { get; set; }
    public double TableDrawerWidth { get; set; } = 440;
    public int TableDrawerTab { get; set; }
}