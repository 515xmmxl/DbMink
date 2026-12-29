using System.Collections.ObjectModel;
using System.Diagnostics;
using DbMink.Models;
using DbMink.Providers;
using DbMink.Services;

namespace DbMink.ViewModels;
public sealed partial class MainViewModel : Observable
{
    private readonly Func<ConnectionProfile,IDbProvider> _createProvider;
    private IRedisSessionFactory _redisFactory;
    public MainViewModel(Func<ConnectionProfile,IDbProvider>? providerFactory=null, IRedisSessionFactory? redisFactory=null)
    {
        _createProvider=providerFactory??DbProviderFactory.Create;
        _redisFactory=redisFactory??new RedisSessionFactory();
    }
    internal IDbProvider CreateProvider(ConnectionProfile profile)=>_createProvider(profile);
    public WorkspaceStore Store { get; } = new();
    public ObservableCollection<ConnectionProfile> Connections { get; } = [];
    public ObservableCollection<string> Groups { get; } = [];
    public ObservableCollection<ObjectNode> Nodes { get; } = [];
    public ObservableCollection<QueryTab> Tabs { get; } = [];
    public ObservableCollection<string> Logs { get; } = [];
    public ObservableCollection<QueryHistoryEntry> History { get; } = [];
    public AppSettings Settings { get; private set; } = new();
    private ConnectionProfile? _connection;
    public ConnectionProfile? Connection { get => _connection; set {if(Set(ref _connection,value))Changed(nameof(ConnectionStatus));} }
    private readonly HashSet<Guid> _connected=[];
    private readonly HashSet<Guid> _disconnected=[];
    public string ConnectionStatus=>Connection is null?"未选择连接":_disconnected.Contains(Connection.Id)?"已断开":_connected.Contains(Connection.Id)?"已连接（定时检测）":"尚未连接";
    private void Connected(ConnectionProfile profile,bool reopen=false){if(_disconnected.Contains(profile.Id)&&!reopen)return;_connected.Add(profile.Id);_disconnected.Remove(profile.Id);Changed(nameof(ConnectionStatus));UpdateConnectionNodes(profile);}
    private void EnsureConnected(ConnectionProfile profile){if(_disconnected.Contains(profile.Id))throw new InvalidOperationException("该连接已断开，请先点击连接。");_usedProfiles[(profile.Id,profile.Database)]=CloneForDatabase(profile,null);}
    public async Task DisconnectAsync(){if(Connection is not {} profile)return;await DisconnectProfileAsync(profile);}
    public async Task DisconnectProfileAsync(ConnectionProfile profile){if(profile.Kind==DatabaseKind.Redis){await DisconnectRedisAsync(profile);return;}DisconnectRelational(profile);}
    public void Disconnect(){if(Connection is not {} profile)return;if(profile.Kind==DatabaseKind.Redis){_=DisconnectRedisAsync(profile);return;}DisconnectRelational(profile);}
    private void DisconnectRelational(ConnectionProfile profile){Cancel();CancelObjectPaging(profile.Id);_connected.Remove(profile.Id);_disconnected.Add(profile.Id);Changed(nameof(ConnectionStatus));UpdateConnectionNodes(profile,true);foreach(var p in _usedProfiles.Where(p=>p.Key.Item1==profile.Id).Select(p=>p.Value).Concat(Tabs.Where(t=>t.Connection?.Id==profile.Id).Select(t=>t.Connection!)).Append(profile).DistinctBy(p=>p.Database)){if(p.Kind!=DatabaseKind.TDengine)try{RelationalProvider.ClearPool(p);}catch(Exception ex){Log("连接池释放失败："+ex.Message,"Warn");}}Log("已断开 · 已关闭连接 "+profile.Name);}
    public async Task ConnectAsync()
    {
        if(Connection?.Kind==DatabaseKind.Redis){await ConnectRedisAsync(Connection);return;}
        await Guard(async ct=>{var profile=Connection??throw new InvalidOperationException("请选择连接。");var watch=Stopwatch.StartNew();await using var provider=_createProvider(profile);await provider.TestAsync(ct);Connected(profile,true);Log($"连接成功 · {profile.Name} · {watch.ElapsedMilliseconds} ms");});
    }
    public async Task HeartbeatAsync()
    {
        if(Busy||PageLoading||Connection is not {} profile||!_connected.Contains(profile.Id))return;
        if(profile.Kind==DatabaseKind.Redis){await RedisHeartbeatAsync(profile);return;}
        await Guard(async ct=>{try{using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(Math.Min(15,profile.Timeout)));await using var provider=_createProvider(profile);await provider.TestAsync(timeout.Token);}catch{_connected.Remove(profile.Id);_disconnected.Add(profile.Id);Changed(nameof(ConnectionStatus));UpdateConnectionNodes(profile,true);throw;}});
    }
    private QueryTab? _tab;
    public QueryTab? Tab { get => _tab; set {if(Set(ref _tab,value))Changed(nameof(HasTab));} }
    public bool HasTab=>_tab is not null;
    private string _status = "就绪 · 请新建或打开连接";
    public string Status { get=>_status; set=>Set(ref _status,value); }
    private bool _busy;
    public bool Busy { get=>_busy; private set=>Set(ref _busy,value); }
    // 表数据刷新/翻页使用独立的加载状态，避免短暂禁用标签栏、筛选栏和结果区造成灰闪
    private bool _pageLoading;
    public bool PageLoading { get=>_pageLoading; private set=>Set(ref _pageLoading,value); }
    private CancellationTokenSource? _pageOperation;
    private CancellationTokenSource? _operation;
    public event Action<QueryResult?>? ResultChanged;
    public int? LastScriptErrorLine { get; private set; }
    public async Task InitializeAsync()
    {
        await Guard(async ct => {
            Settings = await Store.LoadSettingsAsync();
            if(Settings.PersistLogs)foreach(var entry in await Store.LoadLogsAsync())Logs.Add(entry);
            foreach(var group in await Store.LoadGroupsAsync()) if(!Groups.Contains(group)) Groups.Add(group);
            foreach(var p in await Store.LoadConnectionsAsync()) { if(p.Kind==DatabaseKind.SQLite) { p.AttachedFiles??=[]; if(!string.IsNullOrWhiteSpace(p.FilePath)) p.Database=SqliteProvider.LogicalDatabase(p); } Connections.Add(p); if(!Groups.Contains(p.Group)) Groups.Add(p.Group); }
            foreach(var item in await Store.LoadHistoryAsync()) History.Add(item);
            foreach(var item in await Store.LoadSavedQueriesAsync()) SavedQueries.Add(item);
            RebuildTree();
        });
    }
    public void Log(string message,string level="Info") { Status = message; Logs.Insert(0,$"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}]  {message}"); while (Logs.Count>500) Logs.RemoveAt(Logs.Count-1); }
    public async Task Guard(Func<CancellationToken,Task> action)
    {
        if (Busy) { Log("已有任务运行，请等待或终止当前任务。"); return; }
        // 用户发起新的全局操作时，放弃仍在进行的表数据刷新
        CancelPageLoad();
        Busy = true; using var source = new CancellationTokenSource(); _operation = source;
        try { await action(source.Token); }
        catch (OperationCanceledException) { Log("操作已取消。","Warn"); }
        catch (Exception ex) { Log($"操作失败：{ex.Message}","Error"); }
        finally { await PersistLogsAsync(); _operation = null; Busy = false; }
    }
    private async Task PersistLogsAsync()
    {
        if(!Settings.PersistLogs)return;
        try{await Store.SaveLogsAsync(Logs.ToArray());}catch(Exception ex){Log("日志保存失败："+ex.Message,"Warn");}
    }
    public void Cancel(){_operation?.Cancel();CancelPageLoad();}
    public void CancelPageLoad()
    {
        var operation=_pageOperation;
        _pageOperation=null;
        PageLoading=false;
        operation?.Cancel();
    }
    public bool HasNoConnections=>Connections.Count==0&&Nodes.Count==0;
    private static int ConnectionKindPriority(DatabaseKind kind)=>kind switch
    {
        DatabaseKind.MySQL=>0,DatabaseKind.PostgreSQL=>1,DatabaseKind.SqlServer=>2,DatabaseKind.TDengine=>3,DatabaseKind.Redis=>4,_=>5
    };
    // 按数据库类型优先排列，同类型内按连接名称排序（如 172.16.66.183 排在 172.16.66.210 前）
    public static IReadOnlyList<ConnectionProfile> SortConnections(IEnumerable<ConnectionProfile> connections)
        =>connections.OrderBy(p=>ConnectionKindPriority(p.Kind)).ThenBy(p=>p.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
    // 隐藏占位子节点只用于让 TreeView 显示展开箭头，展开时再按需加载真实子节点
    public static ObjectNode CreateLoadPlaceholder(ConnectionProfile profile)=>new(){Profile=profile,Kind=ObjectNodeKind.Hint,Loaded=true,Visible=false};
    public void RebuildTree(string filter = "")
    {
        CancelObjectPaging();
        Nodes.Clear();
        var ordered=SortConnections(Connections.Where(p=>string.IsNullOrWhiteSpace(filter) || p.Name.Contains(filter,StringComparison.OrdinalIgnoreCase)));
        foreach(var p in ordered) {
            var node = new ObjectNode { Label = ConnectionNodeLabel(p), Profile = p, IsConnection=true, Kind=ObjectNodeKind.Connection, IsOpen=_connected.Contains(p.Id), IconColor=ConnectionIconColor(p) };
            node.Children.Add(CreateLoadPlaceholder(p));
            Nodes.Add(node);
        }
        Changed(nameof(HasNoConnections));
    }

    public async Task ExpandAsync(ObjectNode node)
    {
        if(node.Profile.Kind==DatabaseKind.Redis){await ExpandRedisAsync(node);return;}
        await Guard(async ct =>
    {
        EnsureConnected(node.Profile);
        if(Tab is null)Connection = node.Profile;
        if (node.Loaded) return;
        node.Children.Clear(); node.Children.Add(new ObjectNode { Label="正在加载…",Profile=node.Profile,Kind=ObjectNodeKind.Hint,Loaded=true });
        try {
            var profile = CloneForDatabase(node.Profile,node.Database);
            var watch=Stopwatch.StartNew();
            string detail;
            await using var provider = _createProvider(profile);
            if(node.Object is {} table){
                // 表/视图下只放一个“字段”子层级，展开该层级时才读取列，避免打开表时铺满对象树
                node.Children.Clear();
                var fields=new ObjectNode{Label="字段",BaseLabel="字段",Profile=node.Profile,Database=node.Database,Kind=ObjectNodeKind.Category,IsColumnCategory=true,ColumnTable=table};
                fields.Children.Add(CreateLoadPlaceholder(node.Profile));
                node.Children.Add(fields);
                detail="字段目录";
            } else if(node.Database is null && !(node.Profile.Kind==DatabaseKind.SQLite && SqliteProvider.AttachedAliases(node.Profile).Count==0)) {
                var databases = await provider.DatabasesAsync(ct); node.Children.Clear();
                foreach(var database in databases) { var child = new ObjectNode { Label=database, Profile=node.Profile,Database=database,Kind=ObjectNodeKind.Database }; child.Children.Add(CreateLoadPlaceholder(node.Profile)); node.Children.Add(child); }
                detail=$"{databases.Count} 个数据库";
            } else if(provider is IPagedObjectProvider paged && node.Profile.Kind==DatabaseKind.TDengine) {
                await BuildObjectSkeletonAsync(node,paged,ct);
                detail="对象骨架";
            } else {
                var objects = await provider.ObjectsAsync(node.Database ?? profile.Database,ct); node.Children.Clear();
                foreach(var schema in objects.GroupBy(o=>o.Parent.Length>0?o.Kind+" / "+o.Parent:string.IsNullOrWhiteSpace(o.Schema) ? o.Kind : o.Schema + " / " + o.Kind)) {
                    var category = new ObjectNode { Label=schema.Key,Profile=node.Profile,Database=node.Database,Kind=ObjectNodeKind.Category,Loaded=true };
                    foreach(var obj in schema){
                        bool tableObject=obj.Kind is "表" or "视图" or "普通表" or "子表" or "超级表";
                        var item=new ObjectNode { Label=obj.Name+(obj.Signature.Length>0?"("+obj.Signature+")":""),Profile=node.Profile,Database=node.Database,Object=obj,Loaded=!tableObject,
                            Kind=tableObject ? (obj.Kind=="视图"?ObjectNodeKind.View:ObjectNodeKind.Table) : ObjectNodeKind.Object };
                        if(tableObject)item.Children.Add(CreateLoadPlaceholder(node.Profile));category.Children.Add(item);
                    }
                    node.Children.Add(category);
                }
                node.Children.Add(CreateSavedQueryFolderNode(node));
                detail=$"{objects.Count} 个对象";
            }
            node.Loaded=true;if(node.IsDatabase){node.IsOpen=true;node.IsExpanded=true;}Connected(node.Profile); Log($"已加载 {node.Label} · {detail} · {watch.ElapsedMilliseconds} ms");
        } catch { node.Children.Clear(); throw; }
        });
    }
    public static ConnectionProfile CloneForDatabase(ConnectionProfile profile,string? database)
    {
        var clone = System.Text.Json.JsonSerializer.Deserialize<ConnectionProfile>(System.Text.Json.JsonSerializer.Serialize(profile))!;
        if(database is not null) clone.Database=database; return clone;
    }
    public void NewQuery(string? sql=null, ConnectionProfile? profile=null, DbObject? table=null)
    {
        int number=1;
        while(Tabs.Any(t=>t.Title==$"查询 {number}"))number++;
        var connection=profile ?? CurrentProfile;
        var tab = new QueryTab { Title=table?.Name ?? $"查询 {number}",Connection=connection,Table=table,Schema=table?.Schema ?? connection?.Schema ?? "" };
        if(sql is not null) tab.Sql=sql;if(table is not null)tab.SavedSql=tab.Sql; Tabs.Add(tab); Tab=tab;
    }
    public void SelectTab(QueryTab? tab) { Tab=tab; if(tab?.Connection is not null) Connection=Connections.FirstOrDefault(c=>c.Id==tab.Connection.Id); ResultChanged?.Invoke(tab?.Result); }
    public async Task ExecuteAsync(string sql,int limit=500,bool tableBrowse=false,IReadOnlyList<ColumnInfo>? browseColumns=null,IReadOnlyList<int>? previewColumns=null,int lineOffset=0) => await Guard(async ct =>
    {
        var tab=Tab ?? throw new InvalidOperationException("请新建查询。");
        LastScriptErrorLine=null;
        EnsureNoPendingEdits(tab);
        var profile=tab.Connection ?? Connection ?? throw new InvalidOperationException("请先选择连接。");
        EnsureConnected(profile);
        tab.Connection=profile;
        await using var provider=_createProvider(profile); var watch=Stopwatch.StartNew();
        Log($"正在执行 · {profile.Name}");
        QueryResult result;
        string? firstError=null;
        if(tableBrowse){result=await provider.QueryAsync(sql,limit,ct);if(previewColumns is {Count:>0})result=result with{PreviewColumns=previewColumns};tab.ResultSets=[result];}
        else {
            using var reader=new StringReader(sql);
            var outcomes=await ScriptRunner.RunAsync(provider,reader,profile.Kind,Settings.ContinueOnScriptError,limit,null,ct,capReadOnlyQueries:true);
            foreach(var outcome in outcomes)if(outcome.Error is {} error){
                int line=outcome.Line+lineOffset;
                LastScriptErrorLine??=line;
                string message=$"批次 {outcome.Batch} · 起始行 {line}：{error}";
                firstError??=message;
                Log(message,"Error");
            }
            tab.ResultSets=outcomes.SelectMany(o=>o.Results).TakeLast(100).ToArray();
            result=tab.ResultSets.LastOrDefault()??new QueryResult([],[],0,false);
        }
        tab.ResultIndex=Math.Max(0,tab.ResultSets.Count-1);tab.Result=result;tab.Edits=null;
        if(tableBrowse){tab.SavedSql=sql;tab.BrowseSql=sql;tab.PageSize=limit;tab.TableColumns=browseColumns;tab.PreviewColumns=previewColumns??[];await PrepareEditsAsync(provider,tab,result,browseColumns,ct);}
        else{tab.ClearBrowseState();}
        if (ReferenceEquals(Tab,tab)) ResultChanged?.Invoke(result);
        if(firstError is not null){Status=firstError;return;}
        Log($"执行完成 · {watch.ElapsedMilliseconds} ms · {tab.ResultSets.Count} 个结果 · {result.Rows.Count} 行 · 受影响 {Math.Max(0,result.Affected)} 行" + (result.Truncated ? $" · 结果超过 {limit} 行，已截取前 {limit} 行" : ""));
        await RecordQueryAsync(profile,sql,watch.ElapsedMilliseconds,result.Rows.Count);
    });
    private async Task RecordQueryAsync(ConnectionProfile profile,string sql,long elapsed,int rows)
    {
        Connected(profile);
        History.Insert(0,new(DateTimeOffset.Now,profile.Id,profile.Name,sql,elapsed,rows,profile.Database));
        while(History.Count>200)History.RemoveAt(History.Count-1);
        try{await Store.SaveHistoryAsync(History);}catch(Exception ex){Log("查询已完成，但历史保存失败："+ex.Message);}
    }
    public void SelectResult(int index)
    {
        if(Busy || Tab is not {} tab || index<0 || index>=tab.ResultSets.Count || index==tab.ResultIndex)return;
        try{EnsureNoPendingEdits(tab);tab.ResultIndex=index;tab.Result=tab.ResultSets[index];ResultChanged?.Invoke(tab.Result);}
        catch(Exception ex){Log(ex.Message);}
    }
    public Task ExplainAsync(string sql)=>Guard(async ct=>{
        var profile=Tab?.Connection??Connection??throw new InvalidOperationException("请选择连接。");EnsureConnected(profile);
        using var reader=new StringReader(sql);var batches=new List<ScriptBatch>();await foreach(var batch in SqlScript.ReadAsync(reader,profile.Kind,ct))batches.Add(batch);
        if(batches.Count!=1)throw new InvalidOperationException("请选中单个语句或批次查看执行计划。");
        await using var provider=_createProvider(profile);var results=await provider.ExplainAsync(batches[0].Sql,ct);
        NewQuery(sql,profile);Tab!.Title="执行计划";Tab.ResultSets=results;Tab.ResultIndex=0;Tab.Result=results.FirstOrDefault();ResultChanged?.Invoke(Tab.Result);Log("执行计划已读取（未启用 ANALYZE）。");
    });
    public async Task OpenTableAsync(ObjectNode node,int size)
    {
        if(Busy){Log("请等待或终止当前任务后再打开表。");return;}
        if(node.Object is null) return;
        if(node.Object.Kind is not ("表" or "视图" or "超级表" or "普通表" or "子表")) { Log("该对象不可直接浏览，请在 SQL 编辑器中调用或查看定义。"); return; }
        if(IsClosed(node.Profile)){Log("请先打开连接再浏览数据。");return;}
        var profile=CloneForDatabase(node.Profile,node.Database);
        var existing=Tabs.FirstOrDefault(t=>t.Connection?.Id==profile.Id&&t.Connection.Database==profile.Database&&t.Table==node.Object);
        if(existing is not null){SelectTab(existing);Log("已切换到表浏览页 · "+node.Object);return;}
        var tab=new QueryTab {Title=node.Object.Name,Connection=profile,Table=node.Object};
        await LoadTablePageAsync(tab,"",0,size,null,opening:true);
    }
    public Task BrowseAsync(string filter,int page,int size)=>LoadTablePageAsync(Tab,filter,page,size,Tab?.Sort,
        conditions:filter==Tab?.Filter?Tab.AppliedFilter:null);
    public Task ApplyTableFilterAsync(TableFilter filter)=>LoadTablePageAsync(Tab,"",0,Tab?.PageSize??100,Tab?.Sort,conditions:filter);
    public Task SortTableAsync(BrowseSort? sort)=>LoadTablePageAsync(Tab,Tab?.Filter??"",0,Tab?.PageSize??100,sort,conditions:Tab?.AppliedFilter);
    private async Task LoadTablePageAsync(QueryTab? tab,string filter,int page,int size,BrowseSort? sort,bool opening=false,TableFilter? conditions=null)
    {
        if(Busy){Log("已有任务运行，请等待或终止当前任务。");return;}
        CancelPageLoad();
        using var operation=new CancellationTokenSource();
        _pageOperation=operation;
        PageLoading=true;
        try
        {
            await LoadTablePageCoreAsync(tab,filter,page,size,sort,opening,conditions,operation.Token);
        }
        catch(OperationCanceledException)
        {
            // 被新的刷新或用户操作取代时不再提示；主动取消仍记录日志
            if(!operation.IsCancellationRequested)Log("表数据加载已取消。","Warn");
        }
        catch(Exception ex){Log("操作失败："+ex.Message,"Error");}
        finally
        {
            bool current=ReferenceEquals(_pageOperation,operation);
            if(current){_pageOperation=null;PageLoading=false;await PersistLogsAsync();}
        }
    }
    private async Task LoadTablePageCoreAsync(QueryTab? tab,string filter,int page,int size,BrowseSort? sort,bool opening,TableFilter? conditions,CancellationToken ct)
    {
        if(tab?.Table is not {} table || tab.Connection is not {} profile)throw new InvalidOperationException("请先打开表。");
        EnsureNoPendingEdits(tab);
        if(tab.IsDirty)throw new InvalidOperationException("表浏览 SQL 已修改，请先另存或撤销修改。");
        if(conditions is null && (filter.Contains(';') || filter.Contains("--") || filter.Contains("/*")))throw new ArgumentException("筛选条件仅接受单个 WHERE 表达式。");
        EnsureConnected(profile);
        var watch=Stopwatch.StartNew();
        Log($"正在读取 {table} · 第 {page+1} 页");
        await using var provider=_createProvider(profile);
        var columns=tab.TableColumns??await BrowseColumnsAsync(provider,table,ct);
        if(conditions is not null)filter=conditions.Build(provider,profile.Kind,columns);
        var query=provider.BuildBrowse(table,columns,filter,page,size,sort,probeNext:true);
        var displaySql=provider.BuildBrowse(table,columns,filter,page,size,sort).Sql;
        var result=await provider.QueryAsync(query.Sql,size,ct);
        ct.ThrowIfCancellationRequested();
        // Keep the visible page and its edit session intact until the request succeeds.
        if(!opening){
            if(!Tabs.Contains(tab))return;
            EnsureNoPendingEdits(tab);
            if(tab.IsDirty)throw new InvalidOperationException("SQL 已修改，已保留原页面。");
        }
        tab.Page=page;
        tab.Filter=filter;
        tab.AppliedFilter=conditions;
        tab.PageSize=size;
        tab.Sort=sort;
        tab.TableColumns=columns;
        tab.PreviewColumns=query.PreviewColumns;
        tab.BrowseSql=query.Sql;
        tab.SavedSql=tab.Sql=displaySql;
        await SetPageResultAsync(provider,tab,result,ct);
        if(opening){Tabs.Add(tab);SelectTab(tab);}
        else if(ReferenceEquals(Tab,tab))ResultChanged?.Invoke(tab.Result);
        Log($"已读取 {table} · 第 {page+1} 页 · {result.Rows.Count} 行 · {watch.ElapsedMilliseconds} ms");
        await RecordQueryAsync(profile,displaySql,watch.ElapsedMilliseconds,result.Rows.Count);
    }
    private async Task SetPageResultAsync(IDbProvider provider,QueryTab tab,QueryResult result,CancellationToken ct)
    {
        tab.HasNextPage=result.Truncated;
        tab.Result=result with {Truncated=false,PreviewColumns=tab.PreviewColumns};
        tab.ResultSets=[tab.Result];
        tab.ResultIndex=0;
        tab.Edits=null;
        await PrepareEditsAsync(provider,tab,tab.Result,tab.TableColumns,ct);
    }
    private static void EnsureNoPendingEdits(QueryTab tab)
    {
        if(tab.Edits is {} edits && (edits.PendingCount>0 || edits.CommitUncertain))throw new InvalidOperationException("请先提交或撤销数据改动；提交结果未知时请先核对数据库并重新加载。");
    }
    private static Task<IReadOnlyList<ColumnInfo>> BrowseColumnsAsync(IDbProvider provider,DbObject table,CancellationToken ct)
        => provider is SqliteProvider sqlite?sqlite.BrowseColumnsAsync(table,ct):provider.ColumnsAsync(table,ct);
    private async Task PrepareEditsAsync(IDbProvider provider,QueryTab tab,QueryResult result,IReadOnlyList<ColumnInfo>? columns,CancellationToken ct)
    {
        if(provider is not IEditableDbProvider || tab.Table is not {Kind:"表"} table)return;
        if(tab.Connection?.Kind==DatabaseKind.SQLite && tab.Connection.ReadOnly){Log("当前连接为只读模式，结果保持只读。");return;}
        try{tab.Edits=new TableEditSession(result,columns??await BrowseColumnsAsync(provider,table,ct),tab.Connection?.Kind??DatabaseKind.MySQL);}
        catch(OperationCanceledException){throw;}
        catch(Exception ex){Log("结果保持只读："+ex.Message);}
    }
    public async Task CommitEditsAsync() => await CommitEditsAsync(Tab??throw new InvalidOperationException("请选择表浏览页。"));
    public async Task CommitEditsAsync(QueryTab? targetTab) => await Guard(async ct=>{
        var tab=targetTab??throw new InvalidOperationException("请选择表浏览页。");
        EnsureConnected(tab.Connection??throw new InvalidOperationException("请选择连接。"));
        var edits=tab.Edits??throw new InvalidOperationException("当前结果不可编辑。");
        var changes=edits.GetChanges();if(changes.Count==0){Log("没有需要提交的数据改动。");return;}
        await using var provider=_createProvider(tab.Connection!);
        if(provider is not IEditableDbProvider editable)throw new InvalidOperationException("该数据库不支持事务编辑。");
        int affected;
        try{affected=await editable.ApplyChangesAsync(tab.Table!,changes,ct);}
        catch(EditCommitUncertainException){edits.CommitUncertain=true;ResultChanged?.Invoke(tab.Result);throw;}
        // Acknowledged commit is final even if the subsequent refresh fails. Never retry this batch.
        tab.Result=edits.AcceptCommitted();tab.ResultSets=[tab.Result];tab.Edits=null;
        if(ReferenceEquals(Tab,tab))ResultChanged?.Invoke(tab.Result);
        try{
            var refreshed=await provider.QueryAsync(tab.BrowseSql,tab.PageSize,ct);
            await SetPageResultAsync(provider,tab,refreshed,ct);
            if(ReferenceEquals(Tab,tab))ResultChanged?.Invoke(tab.Result);
            Log($"事务提交成功 · {affected} 行变更 · 数据已刷新。");
        }catch(Exception ex){Log($"事务已提交成功（{affected} 行），刷新失败：{ex.Message}。请重新加载表，不要重复提交。");}
    });
    public void RevertEdits()
    {
        if(Busy){Log("请等待当前任务完成。");return;}
        try{Tab?.Edits?.Revert();Log("已撤销本地未提交改动，数据库未发生修改。");}catch(Exception ex){Log(ex.Message);}
    }
    public void DiscardUncertainSession()
    {
        if(Busy)return;
        if(Tab is {} tab){tab.Edits=null;tab.Result=null;tab.ResultSets=[];ResultChanged?.Invoke(null);Log("已丢弃本地待确认会话，请重新加载表核对服务器数据。");}
    }
    public async Task SaveProfileAsync(ConnectionProfile profile,Guid? replace=null)
    {
        if(replace is {} replacedId){await _redisFactory.ReleaseConnectionAsync(replacedId);DropRedisConsoleSessionsForProfile(replacedId);}
        await Guard(async ct=> {
            var next=Connections.Where(p=>p.Id!=replace).Append(profile).ToList();
            await Store.SaveConnectionsAsync(next); Connections.Clear(); foreach(var p in next) Connections.Add(p);
            Connection=profile; RefreshRedisTabsForProfile(profile); RebuildTree(); Log("连接配置已加密保存。");
        });
    }
    public async Task DeleteProfileAsync(ConnectionProfile profile) => await Guard(async ct=> {
        await _redisFactory.ReleaseConnectionAsync(profile.Id);
        DropRedisConsoleSessionsForProfile(profile.Id);
        var next=Connections.Where(p=>p.Id!=profile.Id).ToList(); await Store.SaveConnectionsAsync(next);
        var queries=SavedQueries.Where(q=>q.ConnectionId==profile.Id).ToArray();
        foreach(var query in queries)SavedQueries.Remove(query);
        if(queries.Length>0)try{await Store.SaveSavedQueriesAsync(SavedQueries);}catch(Exception ex){Log("保存查询清理失败："+ex.Message,"Warn");}
        foreach(var tab in Tabs.Where(t=>t.Connection?.Id==profile.Id).ToArray()){
            int index=Tabs.IndexOf(tab);
            ReleaseRedisBrowser(tab);
            Tabs.Remove(tab);
            if(ReferenceEquals(Tab,tab))Tab=Tabs.Count==0?null:Tabs[Math.Min(Math.Max(0,index),Tabs.Count-1)];
        }
        Connections.Remove(profile); Connection=null; RebuildTree(); Log("连接已删除。");
    });
}