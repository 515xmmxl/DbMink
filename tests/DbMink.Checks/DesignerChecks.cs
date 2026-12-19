using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DbMink.Models;
using DbMink.Providers;
using DbMink.Services;
using DbMink.Views;
using System.Collections.ObjectModel;

namespace DbMink.Checks;

internal static class DesignerChecks
{
    public static void Run(MainWindow owner,Action<bool,string> check)
    {
        var table=new DbObject("shop","","orders","表");
        using var db=new DesignerProvider();
        var designer=new ObjectDesignerWindow(db,DatabaseKind.MySQL,"shop",table);
        designer.Show(owner);Dispatcher.UIThread.RunJobs();
        T Find<T>() where T:Control=>designer.GetVisualDescendants().OfType<T>().First();
        void Click(string name){
            designer.GetVisualDescendants().OfType<Button>().Single(b=>b.Content?.ToString()==name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Dispatcher.UIThread.RunJobs();
        }
        try{
            var grid=Find<DataGrid>();
            var fields=(ObservableCollection<FieldDefinition>)grid.ItemsSource!;
            check(fields.Count==4 && fields[0].Identity && fields[0].Comment=="订单编号" && fields[3].Default=="CURRENT_TIMESTAMP",
                "existing designer loads the original fields, comments and identity automatically");
            var sql=designer.GetVisualDescendants().OfType<TextBox>().Single(t=>t.IsReadOnly && t.AcceptsReturn);
            Click("生成 SQL");
            check(string.IsNullOrEmpty(sql.Text),"unchanged table produces no destructive or redundant DDL");
            fields.Add(new(){Name="delivery_note",Type="VARCHAR(200)",Comment="收货备注"});
            Click("生成 SQL");
            check(sql.Text!.Contains("ALTER TABLE `shop`.`orders`") && sql.Text.Contains("ADD COLUMN `delivery_note`") && !sql.Text.Contains("MODIFY"),
                "existing table generates only the new field");
            if(Environment.GetEnvironmentVariable("DBMINK_DESIGN_PREVIEW") is {Length:>0} path){
                designer.UpdateLayout();AvaloniaHeadlessPlatform.ForceRenderTimerTick();Dispatcher.UIThread.RunJobs();
                using var frame=designer.CaptureRenderedFrame();frame!.Save(path);
            }
            fields.RemoveAt(4);fields[0].Identity=false;Click("生成 SQL");
            check(sql.Text!.Contains("MODIFY COLUMN `id` BIGINT UNSIGNED NOT NULL COMMENT '订单编号'") && !sql.Text.Contains("AUTO_INCREMENT"),
                "removing identity preserves unsigned data type and column comment");
            fields[0].Identity=true;fields[1].Type="VARCHAR(128)";Click("生成 SQL");
            check(sql.Text!.Contains("COLLATE utf8mb4_unicode_ci") && sql.Text.Contains("VARCHAR(128)"),"designer keeps per-column collation");
            fields[1].Type="BIGINT";Click("生成 SQL");
            check(!sql.Text!.Contains("COLLATE"),"designer drops text collation when changing a column to integer");
            fields[1].Type="VARCHAR(64)";
            var action=designer.GetVisualDescendants().OfType<ComboBox>().Single(c=>c.Items.Contains("创建索引"));
            action.SelectedItem="创建索引";Dispatcher.UIThread.RunJobs();
            designer.GetVisualDescendants().OfType<TextBox>().Single(t=>t.Watermark=="索引名称").Text="idx_tenant";
            fields[1].Indexed=true;Click("生成 SQL");
            check(sql.Text!.EndsWith("(`tenant_code`);"),"index creation uses explicitly selected fields only");
            fields.Add(new(){Name="unapplied",Type="INT",Indexed=true});Click("生成 SQL");
            check(string.IsNullOrEmpty(sql.Text),"designer rejects an index over an unapplied new column");
            Find<TabControl>().SelectedIndex=1;Dispatcher.UIThread.RunJobs();
            check(Find<ListBox>().ItemCount==2,"index list groups a composite index by name");
        }finally{designer.Close();Dispatcher.UIThread.RunJobs();}
    }
    private sealed class DesignerProvider:IDbProvider,IDisposable
    {
        private readonly RelationalProvider _db=new(new(){Kind=DatabaseKind.MySQL});
        public Task<IReadOnlyList<ColumnInfo>> ColumnsAsync(DbObject table,CancellationToken ct)=>Task.FromResult<IReadOnlyList<ColumnInfo>>([
            new("id","BIGINT UNSIGNED",false,true,"","订单编号",IsIdentity:true,IsGenerated:true){Extra="auto_increment"},
            new("tenant_code","VARCHAR(64)",false,false,"","租户编码"){Collation="utf8mb4_unicode_ci"},
            new("amount","DECIMAL(12,2)",false,false,"0.00","订单金额",HasDefault:true),
            new("created_at","DATETIME",false,false,"CURRENT_TIMESTAMP","创建时间",HasDefault:true)]);
        public Task<IReadOnlyList<IndexInfo>> IndexesAsync(DbObject table,CancellationToken ct)=>Task.FromResult<IReadOnlyList<IndexInfo>>([
            new("PRIMARY","id","主键"),new("idx_order","tenant_code","普通"),new("idx_order","created_at","普通")]);
        public string Qualified(DbObject table)=>_db.Qualified(table);
        public string Quote(string name)=>_db.Quote(name);
        public Task TestAsync(CancellationToken ct)=>throw new NotSupportedException();
        public Task<IReadOnlyList<string>> DatabasesAsync(CancellationToken ct)=>throw new NotSupportedException();
        public Task<IReadOnlyList<DbObject>> ObjectsAsync(string database,CancellationToken ct)=>throw new NotSupportedException();
        public Task<QueryResult> QueryAsync(string sql,int limit,CancellationToken ct)=>throw new NotSupportedException();
        public string PageSql(DbObject table,string filter,int page,int size)=>throw new NotSupportedException();
        public ValueTask DisposeAsync()=>_db.DisposeAsync();
        public void Dispose()=>DisposeAsync().GetAwaiter().GetResult();
    }
}
