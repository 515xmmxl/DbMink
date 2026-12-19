using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DbMink.Models;
using DbMink.Providers;
using DbMink.ViewModels;
using DbMink.Views;

namespace DbMink.Checks;
internal static class SavedQueryChecks
{
    public static void RunUi(MainWindow window,MainViewModel vm,Action<bool,string> check)
    {
        var flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
        var persist=vm.Settings.PersistLogs;vm.Settings.PersistLogs=false;
        var profile=new ConnectionProfile{Name="query-folder",Kind=DatabaseKind.PostgreSQL,Database="shop"};
        var previousTab=vm.Tab;var previousConnection=vm.Connection;
        var previousTabs=vm.Tabs.ToArray();
        var factoryField=typeof(MainViewModel).GetField("_createProvider",flags)!;
        var originalFactory=factoryField.GetValue(vm);
        void Pump()=>Dispatcher.UIThread.RunJobs();
        void Wait(Task task)
        {
            var deadline=Environment.TickCount64+5000;
            while(!task.IsCompleted&&Environment.TickCount64<deadline){Pump();Thread.Sleep(5);}
            Pump();
            if(!task.IsCompleted)throw new TimeoutException(vm.Status);
            task.GetAwaiter().GetResult();
        }
        T WaitResult<T>(Task<T> task){Wait((Task)task);return task.Result;}
        void PumpUntil(Func<bool> condition)
        {
            var deadline=Environment.TickCount64+5000;
            while(Environment.TickCount64<deadline){Pump();if(condition())return;Thread.Sleep(5);}
            Pump();
        }
        try{
            factoryField.SetValue(vm,new Func<ConnectionProfile,IDbProvider>(p=>new FolderProvider(p)));
            vm.Connections.Add(profile);vm.RebuildTree();
            var connection=vm.Nodes.Single(n=>n.Profile.Id==profile.Id);
            connection.Children.Clear();
            var database=new ObjectNode{Label="shop",Profile=profile,Database="shop",Kind=ObjectNodeKind.Database};
            connection.Children.Add(database);
            Wait(vm.ExpandAsync(database));Pump();
            var folder=database.Children.OfType<ObjectNode>().SingleOrDefault(n=>n.IsQueryFolder);
            check(folder is {Label:"查询"} && database.Children.OfType<ObjectNode>().Any(n=>n.IsCategory&&n.Label=="public / 表"),
                "expanding a database appends a query folder after metadata categories");
            check(folder!.Children.Count==1 && folder.Children[0].IsQueryHint,"empty query folder shows a creation hint");
            var buildMenu=typeof(MainWindow).GetMethod("BuildTreeContextMenu",flags)!;
            MenuItem[] MenuItemsFor(ObjectNode node){buildMenu.Invoke(window,[node]);return window.FindControl<TreeView>("ObjectTree")!.ContextMenu!.ItemsSource!.OfType<MenuItem>().ToArray();}
            string[] MenuFor(ObjectNode node)=>MenuItemsFor(node).Select(m=>m.Header?.ToString()??"").ToArray();
            var folderMenu=MenuFor(folder);
            check(folderMenu.Contains("新建查询")&&folderMenu.Contains("刷新")&&!folderMenu.Contains("删除数据库"),"query folder context menu offers create and refresh");
            var createItem=MenuItemsFor(folder).Single(m=>m.Header?.ToString()=="新建查询");
            createItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            PumpUntil(()=>vm.SavedQueries.Any(q=>q.ConnectionId==profile.Id)&&vm.Tabs.Any(t=>t.SavedQueryId==vm.SavedQueries.First(q=>q.ConnectionId==profile.Id).Id));
            Pump();
            var first=vm.SavedQueries.Single(q=>q.ConnectionId==profile.Id);
            var tab=vm.Tab!;
            check(first.Name=="查询 1" && folder.Children.Count==1 && folder.Children[0].IsSavedQuery && folder.Children[0].Label=="查询 1",
                "creating a saved query from the folder replaces the hint and refreshes the tree");
            check(tab.SavedQueryId==first.Id && tab.Title=="查询 1" && !tab.IsDirty && tab.Sql==QueryTab.DefaultSql && window.FindControl<AvaloniaEdit.TextEditor>("SqlEditor")!.Text==QueryTab.DefaultSql,
                "creating a saved query opens its linked SQL tab with the starter query");
            var queryNode=folder.Children.OfType<ObjectNode>().Single(n=>n.SavedQuery?.Id==first.Id);
            var queryMenu=MenuFor(queryNode);
            check(queryMenu.Contains("打开")&&queryMenu.Contains("重命名…")&&queryMenu.Contains("删除")&&queryMenu.Contains("刷新")&&!queryMenu.Contains("删除表"),
                "saved query context menu offers open rename delete and refresh");
            var second=WaitResult(vm.CreateSavedQueryAsync(profile,"shop"));Pump();
            check(second.Name=="查询 2" && folder.Children.Count==2,"additional saved queries receive distinct default names");
            var editor=window.FindControl<AvaloniaEdit.TextEditor>("SqlEditor")!;
            editor.Text="SELECT 'edited';";Pump();
            check(tab.IsDirty&&tab.DisplayTitle.EndsWith(" •"),"editing a saved query tab marks it dirty");
            var save=typeof(MainWindow).GetMethod("SaveScript",flags)!;
            save.Invoke(window,[null,new RoutedEventArgs()]);
            PumpUntil(()=>!tab.IsDirty&&vm.SavedQueries.Single(q=>q.Id==first.Id).Sql=="SELECT 'edited';");
            Pump();
            check(vm.SavedQueries.Single(q=>q.Id==first.Id).Sql=="SELECT 'edited';" && !tab.IsDirty && tab.Title=="查询 1",
                "saving a linked tab updates the stored query without opening a file picker");
            var renamed=WaitResult(vm.UpdateSavedQueryAsync(second with{Name="报表查询",UpdatedAt=DateTimeOffset.Now}));Pump();
            check(renamed && folder.Children.OfType<ObjectNode>().Any(n=>n.IsSavedQuery&&n.Label=="报表查询") && vm.SavedQueries.Any(q=>q.Id==second.Id&&q.Name=="报表查询"),
                "renaming a saved query refreshes its tree node");
            var deleted=WaitResult(vm.DeleteSavedQueryAsync(vm.SavedQueries.Single(q=>q.Id==second.Id)));Pump();
            check(deleted && folder.Children.Count==1 && folder.Children[0].SavedQuery?.Id==first.Id,"deleting a saved query removes its tree node");
            var open=typeof(MainWindow).GetMethod("OpenSavedQueryAsync",flags)!;
            Wait((Task)open.Invoke(window,[folder.Children[0]])!);Pump();
            check(ReferenceEquals(vm.Tab,tab) && vm.Tabs.Count(t=>t.SavedQueryId==first.Id)==1,"reopening a saved query reuses its existing tab");
        }
        finally{
            foreach(var tab in vm.Tabs.Where(t=>!previousTabs.Contains(t)).ToArray())vm.Tabs.Remove(tab);
            if(vm.Tab is null||!previousTabs.Contains(vm.Tab))vm.Tab=previousTab;
            vm.Connection=previousConnection;
            foreach(var query in vm.SavedQueries.Where(q=>q.ConnectionId==profile.Id).ToArray())vm.SavedQueries.Remove(query);
            vm.Connections.Remove(profile);vm.RebuildTree();
            factoryField.SetValue(vm,originalFactory);vm.Settings.PersistLogs=persist;
            Pump();
        }
    }
    private sealed class FolderProvider(ConnectionProfile profile):IDbProvider
    {
        public Task TestAsync(CancellationToken ct)=>Task.CompletedTask;
        public Task<IReadOnlyList<string>> DatabasesAsync(CancellationToken ct)=>Task.FromResult<IReadOnlyList<string>>([profile.Database]);
        public Task<IReadOnlyList<DbObject>> ObjectsAsync(string database,CancellationToken ct)
            =>Task.FromResult<IReadOnlyList<DbObject>>([new("shop","public","items","表"),new("shop","public","v_items","视图")]);
        public Task<IReadOnlyList<ColumnInfo>> ColumnsAsync(DbObject table,CancellationToken ct)=>Task.FromResult<IReadOnlyList<ColumnInfo>>([new("id","int",false,true,"","")]);
        public Task<IReadOnlyList<IndexInfo>> IndexesAsync(DbObject table,CancellationToken ct)=>Task.FromResult<IReadOnlyList<IndexInfo>>([]);
        public Task<QueryResult> QueryAsync(string sql,int limit,CancellationToken ct)=>Task.FromResult(new QueryResult([],[],0,false));
        public string Quote(string name)=>'"'+name.Replace("\"","\"\"")+'"';
        public string Qualified(DbObject table)=>Quote(table.Schema)+"."+Quote(table.Name);
        public string PageSql(DbObject table,string filter,int page,int size)=>"SELECT 1";
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
    }
}
