using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using DbMink.Models;
using DbMink.Providers;
using DbMink.Services;
using DbMink.ViewModels;

namespace DbMink.Views;

// Each operation owns its provider and cancellation token; no connection is shared with the editor.
public sealed class DatabaseToolsWindow : Window
{
    private readonly ComboBox _source=new(){MinWidth=190,MaxWidth=240},_target=new(){MinWidth=190,MaxWidth=240},_tables=new(){MinWidth=240,MaxWidth=300},_targetTables=new(){MinWidth=240,MaxWidth=300};
    private readonly TextBox _database=new(){Watermark="源数据库",MinWidth=140},_targetDatabase=new(){Watermark="目标数据库",MinWidth=140};
    private readonly TextBox _preview=new(){AcceptsReturn=true,FontFamily=new("Consolas,monospace"),TextWrapping=Avalonia.Media.TextWrapping.NoWrap,BorderThickness=new Thickness(1),Watermark="操作结果或生成的 SQL 会显示在这里…"};
    private readonly TextBlock _status=DialogUi.Status();
    private readonly Action<string,ConnectionProfile> _openSql;
    private CancellationTokenSource? _operation;
    private bool _closing;
    private readonly Action _updateBusy;
    public DatabaseToolsWindow(IEnumerable<ConnectionProfile> profiles,ConnectionProfile? selected,Action<string,ConnectionProfile> openSql,int initialTab=0,DbObject? initialTable=null)
    {
        Title="数据库工具 · DbMink";Width=1180;Height=790;MinWidth=940;MinHeight=640;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Classes.Add("dialog");
        DialogUi.EnableEscapeToClose(this);
        _status.Text="选择连接与数据库，然后加载对象。";
        _openSql=openSql;var connections=profiles.ToArray();_source.ItemsSource=connections;_target.ItemsSource=connections;
        _source.SelectionChanged+=(_,_)=>{_database.Text=(_source.SelectedItem as ConnectionProfile)?.Database;_tables.ItemsSource=null;};
        _target.SelectionChanged+=(_,_)=>{_targetDatabase.Text=(_target.SelectedItem as ConnectionProfile)?.Database;_targetTables.ItemsSource=null;};
        _source.SelectedItem=connections.FirstOrDefault(p=>p.Id==selected?.Id)??connections.FirstOrDefault();
        _target.SelectedItem=connections.FirstOrDefault();
        _database.TextChanging+=(_,_)=>_tables.ItemsSource=null;
        _targetDatabase.TextChanging+=(_,_)=>_targetTables.ItemsSource=null;
        if(selected is not null && (_source.SelectedItem as ConnectionProfile)?.Id==selected.Id){
            _database.Text=selected.Database;
            if(initialTable is not null && initialTable.Database==selected.Database){
                _tables.ItemsSource=new[]{initialTable};_tables.SelectedIndex=0;
                _status.Text=$"已定位 {initialTable}，加载对象可切换到同库的其他表。";
            }
        }

        var bandRows=new Grid{RowDefinitions=new("Auto,Auto")};
        var sourceRow=Row(Label("源"),_source,_database,Button("加载对象",()=>Load(false)),_tables);
        var targetRow=Row(Label("目标"),_target,_targetDatabase,Button("加载对象",()=>Load(true)),_targetTables);
        targetRow.Margin=new Thickness(0,8,0,0);Grid.SetRow(targetRow,1);
        bandRows.Children.Add(sourceRow);bandRows.Children.Add(targetRow);
        var band=new Border{Classes={"flatPanel"},Child=bandRows};

        var tabs=new TabControl{ItemsSource=new[]{
            Tab("对象定义",Row(Button("读取原始定义",Definition),Hint("读取选中对象的原始定义，结果显示在下方预览区。"))),
            Tab("对象设计",Row(Button("设计选中表",()=>Design(true)),Button("新建对象",()=>Design(false)),Hint("修改字段与索引后生成可审阅的 SQL。"))),
            Tab("查询构建",Row(Button("选择字段、条件和排序",BuildQuery),Hint("按字段、条件与排序生成 SELECT 语句。"))),
            Tab("ER 图",Row(Button("读取当前数据库关系图",ErDiagram),Hint("最多展示 100 张表；表较多时请按数据库拆分查看。"))),
            Tab("TDengine",Row(Button("检测版本与流 / 订阅元数据",TdMetadata),Hint("检测服务器版本与流、主题、订阅元数据。"))),
            Tab("整表导出",Row(Button("CSV",()=>Export("csv")),Button("JSON",()=>Export("json")),Button("Excel",()=>Export("xlsx")),Hint("导出所有行；取消时保留已有文件。"))),
            Tab("表格导入",Row(Button("选择 CSV / Excel 并映射字段",Import),Hint("CSV 首行为字段名，\\N 表示 NULL；Excel 读取首个工作表。关系数据库整批事务提交。"))),
            Tab("结构比较",Row(Button("比较源表 → 目标表",Compare),Hint("生成字段差异 SQL；请在编辑器中审阅后执行。"))),
            Tab("数据迁移",Row(Button("迁移到已有目标表",Migrate),Hint("按同名可写字段追加；不清空目标表。"))),
            Tab("逻辑备份",Row(Button("备份当前数据库的基础表结构与数据",Backup),Hint("包含字段、主键、外键与表数据，不含视图、索引、触发器与权限。"))),
            Tab("脚本恢复",Row(Button("执行 SQL 文件",Restore),Hint("按批次执行，遇错停止；已完成批次不会自动回滚。")))
        }};
        tabs.ItemsPanel=new Avalonia.Controls.Templates.FuncTemplate<Panel?>(()=>new WrapPanel());
        tabs.Margin=new Thickness(0,12,0,0);
        tabs.SelectionChanged+=(_,_)=>targetRow.IsVisible=tabs.SelectedIndex is 7 or 8;
        tabs.SelectedIndex=Math.Clamp(initialTab,0,Math.Max(0,tabs.ItemCount-1));
        targetRow.IsVisible=tabs.SelectedIndex is 7 or 8;
        _preview.Margin=new Thickness(0,12,0,0);

        var body=new Grid{RowDefinitions=new("Auto,Auto,*"),Margin=new Thickness(24,16,24,16)};
        body.Children.Add(band);
        Grid.SetRow(tabs,1);body.Children.Add(tabs);
        Grid.SetRow(_preview,2);body.Children.Add(_preview);

        var load=DialogUi.Primary("载入 SQL 编辑器",()=>{try{_openSql(_preview.Text??"",_previewProfile??Profile(false));Close();}catch(Exception ex){_status.Text=ex.Message;}});
        var copy=DialogUi.Secondary("复制内容",async()=>{
            try{if(Clipboard is {} clipboard){await clipboard.SetTextAsync(_preview.Text);_status.Text="已复制预览内容。";}}
            catch(Exception ex){_status.Text=ex.Message;}
        });
        void RefreshActions(){
            copy.IsEnabled=!string.IsNullOrWhiteSpace(_preview.Text);
            load.IsEnabled=copy.IsEnabled&&_operation is null&&_previewProfile!=null;
        }
        _preview.TextChanging+=(_,_)=>RefreshActions();
        RefreshActions();
        var cancel=DialogUi.Secondary("关闭",()=>{if(_operation is null)Close();else _operation.Cancel();});
        _updateBusy=()=>{
            band.IsEnabled=tabs.IsEnabled=_operation is null;
            cancel.Content=_operation is null?"关闭":"取消任务";
            RefreshActions();
        };
        Content=DialogUi.Shell("数据库工具","结构比较、数据迁移、导入导出与脚本恢复",body,DialogUi.Footer(_status,copy,cancel,load));
        Closing+=(_,e)=>{if(_operation is not null){e.Cancel=true;_closing=true;_operation.Cancel();_status.Text="正在取消任务，请等待数据库释放资源…";}};
    }
    private static TextBlock Label(string text)=>new(){Text=text,Classes={"fieldLabel"},Width=34};
    private static TextBlock Hint(string text)=>new(){Text=text,Classes={"hint"},VerticalAlignment=VerticalAlignment.Center,MaxWidth=620};
    private static WrapPanel Row(params Control[] controls){
        var row=new WrapPanel();
        foreach(var c in controls){c.Margin=new Thickness(0,2,8,2);row.Children.Add(c);}
        return row;
    }
    private static TabItem Tab(string name,Control content)=>new(){Header=name,Content=new Border{Padding=new Thickness(18,16),Child=content}};
    private Button Button(string text,Func<Task> action){var button=new Button{Content=text};button.Click+=async(_,_)=>{try{await action();}catch(Exception ex){_status.Text=ex.Message;}};return button;}
    private ConnectionProfile Profile(bool target)
    {
        var connection=(target?_target:_source).SelectedItem as ConnectionProfile??throw new InvalidOperationException("请选择连接。");
        var database=(target?_targetDatabase:_database).Text?.Trim();if(string.IsNullOrWhiteSpace(database))throw new InvalidOperationException("请输入数据库名称。");
        return MainViewModel.CloneForDatabase(connection,database);
    }
    private DbObject Table(bool target)=>(target?_targetTables:_tables).SelectedItem as DbObject??throw new InvalidOperationException("请先加载并选择对象。");
    private async Task Run(Func<CancellationToken,Task> work)
    {
        if(_operation is not null)throw new InvalidOperationException("已有任务执行中。");
        using var source=new CancellationTokenSource();_operation=source;_updateBusy();_status.Text="正在执行…";
        try{await work(source.Token);}
        catch(OperationCanceledException){_status.Text="操作已取消。";}
        catch(Exception ex){_status.Text="失败："+ex.Message;}
        finally{_operation=null;_updateBusy();if(_closing)Close();}
    }
    private Task Load(bool target)=>Run(async ct=>{
        var profile=Profile(target);await using var provider=DbProviderFactory.Create(profile);var objects=await provider.ObjectsLiteAsync(profile.Database,ct);
        var picker=target?_targetTables:_tables;
        var last=picker.SelectedItem as DbObject;
        picker.ItemsSource=objects;picker.SelectedItem=objects.FirstOrDefault(t=>t==last)??objects.FirstOrDefault();
        _status.Text=$"已加载 {objects.Count} 个对象。"+(profile.Kind==DatabaseKind.TDengine?" TDengine 子表请在对象树中按超级表查看。":"");
    });
    private Task Definition()=>Run(async ct=>{var profile=Profile(false);await using var provider=DbProviderFactory.Create(profile);_preview.Text=await provider.DefinitionAsync(Table(false),ct);_previewProfile=profile;_status.Text="对象定义已载入。";});
    private async Task Export(string format)
    {
        if(_operation is not null)return;var profile=Profile(false);var table=Table(false);
        var file=await StorageProvider.SaveFilePickerAsync(new(){Title="导出整表",SuggestedFileName=table.Name+"."+format,DefaultExtension=format});if(file is null)return;
        var path=file.TryGetLocalPath()??throw new InvalidOperationException("请选择本地文件。");
        await Run(async ct=>{
            await using var provider=DbProviderFactory.Create(profile);
            long count=0;await AtomicFile.WriteAsync(path,async stream=>count=await DataTransfer.ExportAsync(provider,profile,table,stream,format,new UiProgress<TransferProgress>(p=>_status.Text=$"{p.Stage} · {p.Rows} 行"),ct),ct);
            _status.Text=$"已导出 {count} 行到 {path}";
        });
    }
    private async Task Import()
    {
        if(_operation is not null)return;var profile=Profile(false);var table=Table(false);
        var files=await StorageProvider.OpenFilePickerAsync(new(){Title="导入表格",AllowMultiple=false,FileTypeFilter=[new("CSV / Excel"){Patterns=["*.csv","*.xlsx"]}]});if(files.Count==0)return;
        var excel=IsExcel(files[0].Name);
        await Run(async ct=>{
            await using var provider=DbProviderFactory.Create(profile);var columns=(await provider.ColumnsAsync(table,ct)).Where(c=>!c.IsGenerated&&!c.IsTag&&!(c.IsIdentity&&profile.Kind!=DatabaseKind.SQLite)).ToArray();
            string[] header;
            await using(var headerRows=ReadImportRowsAsync(files[0],ct).GetAsyncEnumerator(ct)){
                if(!await headerRows.MoveNextAsync())throw new FormatException(excel?"Excel 文件没有数据。":"CSV 文件为空。");
                header=headerRows.Current;
            }
            if(header.Length==0||header.All(string.IsNullOrWhiteSpace))throw new FormatException("首行没有可用的字段名。");
            var mapping=await MapColumns(header,columns,excel?"Excel 字段映射 · 首个工作表":"CSV 字段映射 · 首行为标题");ct.ThrowIfCancellationRequested();if(mapping is null){_status.Text="已取消导入。";return;}
            var selected=mapping.Select(m=>columns[m.Target]).ToArray();var targets=selected.Select(c=>c.Name).ToArray();var sources=mapping.Select(m=>m.Source).ToArray();
            if(!await Confirm($"向 {profile.Name} / {table} 追加{(excel?" Excel":" CSV")}数据？\n映射 {mapping.Length} 个字段。"))return;
            var progress=new UiProgress<TransferProgress>(p=>_status.Text=$"{p.Stage} · {p.Rows} 行");
            long count;
            if(excel)count=await provider.InsertRowsAsync(table,targets,CsvData.MapAsync(ReadImportRowsAsync(files[0],ct),true,sources,selected,profile.Kind,true,ct),progress,ct);
            else{
                await using var input=await files[0].OpenReadAsync();using var reader=new StreamReader(input);
                count=await provider.InsertRowsAsync(table,targets,CsvData.MapAsync(reader,true,sources,selected,profile.Kind,ct),progress,ct);
            }
            _status.Text=$"已提交 {count} 行。";
        });
    }
    private static bool IsExcel(string name)=>Path.GetExtension(name).Equals(".xlsx",StringComparison.OrdinalIgnoreCase);
    private static async IAsyncEnumerable<string[]> ReadImportRowsAsync(Avalonia.Platform.Storage.IStorageFile file,[System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        if(IsExcel(file.Name)){
            await using var stream=await file.OpenReadAsync();
            await foreach(var row in XlsxWorkbook.ReadAsync(stream,ct))yield return row;
        }else{
            await using var stream=await file.OpenReadAsync();
            using var reader=new StreamReader(stream);
            await foreach(var row in CsvData.ReadAsync(reader,ct))yield return row;
        }
    }
    private async Task<(int Source,int Target)[]?> MapColumns(string[] header,ColumnInfo[] columns,string title="CSV 字段映射 · 首行为标题")
    {
        var dialog=DialogUi.Dialog(title,700,600);
        var rows=new StackPanel{Spacing=10};var pickers=new List<ComboBox>();
        foreach(var name in header){var picker=new ComboBox{ItemsSource=new[]{"（跳过）"}.Concat(columns.Select(c=>c.Name)).ToArray(),SelectedIndex=Array.FindIndex(columns,c=>c.Name==name)+1,Width=270};pickers.Add(picker);rows.Children.Add(Row(new TextBlock{Text=name,Width=240,TextWrapping=Avalonia.Media.TextWrapping.Wrap,Classes={"fieldLabel"}},picker));}
        rows.Margin=new Thickness(24,16,24,16);
        var body=new ScrollViewer{Content=rows,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        var error=DialogUi.Status();
        var okay=DialogUi.Primary("确认映射",()=>{
            var mapping=pickers.Select((p,i)=>(Source:i,Target:p.SelectedIndex-1)).Where(m=>m.Target>=0).ToArray();
            if(mapping.Length==0||mapping.Select(m=>m.Target).Distinct().Count()!=mapping.Length){DialogUi.Error(error,"请选择至少一个字段，同一目标字段只能映射一次。");return;}
            dialog.Close(mapping);
        });
        var cancel=DialogUi.Secondary("取消",()=>dialog.Close(null));
        dialog.Content=DialogUi.Shell("字段映射","首行为标题；为每个源字段选择映射的目标字段。",body,DialogUi.Footer(error,cancel,okay));
        return await dialog.ShowDialog<(int Source,int Target)[]?>(this);
    }
    private Task Compare()=>Run(async ct=>{
        var sourceProfile=Profile(false);var targetProfile=Profile(true);var sourceTable=Table(false);var targetTable=Table(true);
        await using var source=DbProviderFactory.Create(sourceProfile);await using var target=DbProviderFactory.Create(targetProfile);
        var columns=await source.ColumnsAsync(sourceTable,ct);var destination=await target.ColumnsAsync(targetTable,ct);
        var mapped=columns.Select(c=>c with{Type=SchemaTools.MapType(c.Type,sourceProfile.Kind,targetProfile.Kind)}).ToArray();
        var primaryKey=(await target.IndexesAsync(targetTable,ct)).FirstOrDefault(i=>i.Kind=="主键")?.Name;
        var differences=SchemaTools.Compare(target,targetProfile.Kind,targetTable,mapped,destination,primaryKey);
        _preview.Text=string.Join("\n\n",differences.Select(d=>$"-- {d.Kind} · {d.Object} · {d.Detail}"+(d.Destructive?" · 可能丢失数据":"")+"\n"+d.Sql));
        if(differences.Count==0)_preview.Text="-- 字段定义一致。";
        _status.Text=$"发现 {differences.Count} 项字段差异。生成 SQL 的执行连接应选择目标连接。";
        _previewProfile=targetProfile;
    });
    private ConnectionProfile? _previewProfile;
    private Task TdMetadata()=>Run(async ct=>{
        var profile=Profile(false);if(profile.Kind!=DatabaseKind.TDengine)throw new InvalidOperationException("请选择 TDengine 连接。");
        await using var provider=DbProviderFactory.Create(profile);var text=new System.Text.StringBuilder();
        foreach(var sql in new[]{"SELECT SERVER_VERSION()","SHOW DATABASES","SHOW STREAMS","SHOW TOPICS","SHOW SUBSCRIPTIONS"}){
            ct.ThrowIfCancellationRequested();text.AppendLine("-- "+sql);
            try{var result=await provider.QueryAsync(sql,500,ct);text.AppendLine(string.Join(" | ",result.Columns));foreach(var row in result.Rows)text.AppendLine(string.Join(" | ",row.Select(SqlTools.Display)));if(result.Truncated)text.AppendLine("（仅显示前 500 行）");}
            catch(OperationCanceledException){throw;}catch(Exception ex){text.AppendLine("服务器未提供此项元数据："+ex.Message);}
            text.AppendLine();_preview.Text=text.ToString();
        }
        _previewProfile=null;_status.Text="版本和能力检测完成。流、主题及订阅语法由服务器版本与权限决定。";
    });
    private async Task ErDiagram()
    {
        if(_operation is not null)return;
        var tables=new List<(DbObject Table,IReadOnlyList<ColumnInfo> Columns)>();IReadOnlyList<ForeignKeyInfo> keys=[];bool completed=false;
        await Run(async ct=>{var profile=Profile(false);await using var provider=DbProviderFactory.Create(profile);var objects=(await provider.ObjectsLiteAsync(profile.Database,ct)).Where(o=>o.Kind is "表" or "普通表" or "超级表").ToArray();
            if(objects.Length>100)throw new InvalidOperationException("关系图最多展示 100 张表，请按数据库拆分查看。");
            foreach(var table in objects){ct.ThrowIfCancellationRequested();tables.Add((table,await provider.ColumnsAsync(table,ct)));_status.Text=$"读取表结构 · {tables.Count}/{objects.Length}";}
            keys=await provider.ForeignKeysAsync(profile.Database,ct);
            completed=true;
        });
        if(!completed||tables.Count==0)return;var window=new VisualizationWindow();window.ShowEr(tables,keys);await window.ShowDialog(this);
    }
    private async Task Design(bool existing)
    {
        if(_operation is not null)return;var profile=Profile(false);await using var provider=DbProviderFactory.Create(profile);
        var selected=existing?Table(false):null;
        if(selected is not null && selected.Kind is not ("表" or "超级表" or "普通表" or "子表"))
            throw new InvalidOperationException("请选择数据表，视图和其他对象可通过“对象定义”查看原始 SQL。");
        var sql=await new ObjectDesignerWindow(provider,profile.Kind,profile.Database,selected).ShowDialog<string?>(this);
        if(sql is not null){_previewProfile=profile;_preview.Text=sql;_updateBusy();_status.Text="设计 SQL 已生成，请载入编辑器审阅后执行。";}
    }
    private async Task BuildQuery()
    {
        if(_operation is not null)return;var profile=Profile(false);var table=Table(false);IReadOnlyList<ColumnInfo> columns=[];
        await Run(async ct=>{await using var provider=DbProviderFactory.Create(profile);columns=await provider.ColumnsAsync(table,ct);});
        if(columns.Count==0)return;
        await using var builder=DbProviderFactory.Create(profile);
        var sql=await new QueryBuilderWindow(builder,profile.Kind,table,columns).ShowDialog<string?>(this);
        if(sql is not null){_previewProfile=profile;_preview.Text=sql;_updateBusy();_status.Text="查询 SQL 已生成。";}
    }
    private async Task Migrate()
    {
        if(_operation is not null)return;var sourceProfile=Profile(false);var targetProfile=Profile(true);var sourceTable=Table(false);var targetTable=Table(true);
        if(sourceProfile.Kind==targetProfile.Kind&&sourceProfile.Host==targetProfile.Host&&sourceProfile.Port==targetProfile.Port&&sourceTable==targetTable)throw new InvalidOperationException("源表与目标表不能相同。");
        if(!await Confirm($"从 {sourceProfile.Name}/{sourceTable} 向 {targetProfile.Name}/{targetTable} 追加数据？\n目标表中的原有数据会保留。"))return;
        await Run(async ct=>{await using var source=DbProviderFactory.Create(sourceProfile);await using var target=DbProviderFactory.Create(targetProfile);
            var count=await DataTransfer.MigrateAsync(source,sourceProfile,sourceTable,target,targetProfile,targetTable,new UiProgress<TransferProgress>(p=>_status.Text=$"迁移中 · {p.Rows} 行"),ct);_status.Text=$"迁移完成 · {count} 行。";
        });
    }
    private async Task Restore()
    {
        if(_operation is not null)return;var profile=Profile(false);
        var files=await StorageProvider.OpenFilePickerAsync(new(){Title="执行 SQL 恢复脚本",AllowMultiple=false,FileTypeFilter=[new("SQL"){Patterns=["*.sql"]}]});if(files.Count==0)return;
        if(!await Confirm($"在 {profile.Name}/{profile.Database} 执行 {files[0].Name}？\n脚本可包含修改、删除及显式数据库名称。已完成批次不会自动回滚。"))return;
        await Run(async ct=>{
            await using var provider=DbProviderFactory.Create(profile);await using var stream=await files[0].OpenReadAsync();using var reader=new StreamReader(stream);
            var outcomes=await ScriptRunner.RunAsync(provider,reader,profile.Kind,false,100,new UiProgress<TransferProgress>(p=>_status.Text=$"批次 {p.Rows} · {p.Stage}"),ct);
            _previewProfile=null;_preview.Text=string.Join("\n",outcomes.Select(o=>$"批次 {o.Batch} · 第 {o.Line} 行 · {o.Error??"成功"}"));_status.Text=outcomes.Any(o=>o.Error is not null)?"恢复遇错停止，请检查批次记录。":"脚本执行完成。";
        });
    }
    private async Task Backup()
    {
        if(_operation is not null)return;var profile=Profile(false);
        if(profile.Kind==DatabaseKind.TDengine)throw new NotSupportedException("TDengine 请使用逐表导出与 SHOW CREATE 定义；子表标签绑定不能用关系型逻辑备份还原。");
        if(!await Confirm("备份字段、计算列、主键、外键和表数据，不含视图、索引、触发器、用户与权限。\n这不是服务器完整备份；并发写入期间各表不保证同一时间快照。\nMySQL 脚本保留源数据库名称，恢复前请审阅目标名称。"))return;
        var file=await StorageProvider.SaveFilePickerAsync(new(){Title="保存基础逻辑备份",SuggestedFileName=profile.Database+"-logical.sql",DefaultExtension="sql"});if(file is null)return;
        var path=file.TryGetLocalPath()??throw new InvalidOperationException("请选择本地文件。");
        await Run(async ct=>{await using var provider=DbProviderFactory.Create(profile);var tables=(await provider.ObjectsAsync(profile.Database,ct)).Where(t=>t.Kind=="表").ToArray();
            await AtomicFile.WriteAsync(path,stream=>DataTransfer.BackupAsync(provider,profile,tables,stream,new UiProgress<TransferProgress>(p=>_status.Text=$"{p.Stage} · {p.Rows} 行"),ct),ct);_status.Text=$"已备份 {tables.Length} 张表。";
        });
    }
    private Task<bool> Confirm(string text)=>DialogUi.ConfirmAsync(this,text,"确认执行","确认数据库操作");
}
