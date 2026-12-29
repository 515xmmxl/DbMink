using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using DbMink.Models;
using DbMink.Providers;
using DbMink.Services;

namespace DbMink.Views;

public sealed class ObjectDesignerWindow : Window
{
    private readonly IDbProvider _provider;
    private readonly DatabaseKind _kind;
    private readonly string _database;
    private readonly DbObject? _selected;
    private readonly Func<string,Task<bool>>? _execute;
    private readonly ObservableCollection<FieldDefinition> _fields=[];
    private IReadOnlyList<ColumnInfo>? _original;
    private readonly ComboBox _operation=new(){Width=154};
    private readonly TextBox _schema=new(){Width=136,Watermark="Schema"};
    private readonly TextBox _name=new(){Width=230,Watermark="表名"};
    private readonly TextBox _extra=new(){Width=186};
    private readonly CheckBox _unique=new(){Content="唯一索引",VerticalAlignment=VerticalAlignment.Center};
    private readonly TextBox _expression=new(){AcceptsReturn=true,FontFamily=new("Menlo,Consolas,monospace")};
    private readonly DataGrid _grid=new(){AutoGenerateColumns=false,CanUserResizeColumns=true,CanUserSortColumns=false,GridLinesVisibility=DataGridGridLinesVisibility.All,RowHeight=32,ColumnHeaderHeight=32,BorderThickness=new Thickness(0)};
    private readonly TextBox _preview=new(){AcceptsReturn=true,IsReadOnly=true,FontFamily=new("Menlo,Consolas,monospace"),FontSize=13,Padding=new Thickness(12),Watermark="点击“生成 SQL”预览本次操作。"};
    private readonly TextBlock _status=DialogUi.Status();
    private readonly TextBlock _summary=DialogUi.Status();
    private readonly ListBox _indexes=new(){Classes={"flat"}};
    private readonly TabControl _tabs=new();
    private readonly CancellationTokenSource _lifetime=new();
    private readonly Button _save=new(){Classes={"primary"},MinWidth=98};
    private bool _executing;
    private string Operation=>_operation.SelectedItem?.ToString()??"";

    public ObjectDesignerWindow(IDbProvider provider,DatabaseKind kind,string database,DbObject? selected,Func<string,Task<bool>>? execute=null,bool createOnly=false,string? defaultSchema=null)
    {
        _provider=provider;_kind=kind;_database=database;_selected=selected;_execute=execute;
        bool existing=selected is not null;
        bool td=kind==DatabaseKind.TDengine;
        var title=existing?"设计表":"新建表";
        Title=title+" · "+(selected?.ToString()??database);
        Width=1060;Height=740;MinWidth=874;MinHeight=586;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Classes.Add("dialog");DialogUi.EnableEscapeToClose(this);
        _schema.Text=selected?.Schema??(!string.IsNullOrWhiteSpace(defaultSchema)?defaultSchema:kind==DatabaseKind.PostgreSQL?"public":kind==DatabaseKind.SqlServer?"dbo":"");
        _name.Text=selected?.Name??"new_table";
        _schema.IsReadOnly=_name.IsReadOnly=existing;
        var actions=existing?new List<string>{"设计表"}:new List<string>{"创建表"};
        if(!createOnly){
            if(!td)actions.AddRange(["创建索引","删除索引"]);
            if(!existing)actions.AddRange(["创建视图","删除视图"]);
            actions.Add("删除表");
        }
        if(td){
            if(!existing)actions.AddRange(["创建超级表","创建子表"]);
            if(!createOnly)actions.Add("设置 TTL");
        }
        _operation.ItemsSource=actions;_operation.SelectedIndex=0;
        var band=Row(_operation);
        if(kind is DatabaseKind.PostgreSQL or DatabaseKind.SqlServer){band.Children.Add(Hint("架构"));band.Children.Add(_schema);}
        band.Children.Add(Hint("名称"));band.Children.Add(_name);band.Children.Add(_extra);band.Children.Add(_unique);
        band.Margin=new Thickness(0,0,0,8);
        _grid.ItemsSource=_fields;
        DataGridTextColumn TextColumn(string title,string property,double width)=>new(){Header=title,Binding=new Binding(property){Mode=BindingMode.TwoWay},Width=new DataGridLength(width)};
        DataGridCheckBoxColumn Flag(string title,string property,double width)=>new(){Header=title,Binding=new Binding(property){Mode=BindingMode.TwoWay},Width=new DataGridLength(width)};
        var indexed=Flag("索引列","Indexed",90);_grid.Columns.Add(indexed);
        var fieldName=TextColumn("字段名","Name",190);_grid.Columns.Add(fieldName);
        _grid.Columns.Add(TextColumn("数据类型","Type",170));
        if(!td){
            _grid.Columns.Add(Flag("允许 NULL","Nullable",112));
            _grid.Columns.Add(Flag("主键","PrimaryKey",80));
            _grid.Columns.Add(Flag("自增","Identity",80));
            _grid.Columns.Add(TextColumn("默认表达式","Default",166));
        }else _grid.Columns.Add(Flag("标签","Tag",86));
        if(kind==DatabaseKind.MySQL)_grid.Columns.Add(TextColumn("注释","Comment",184));
        if(kind==DatabaseKind.SQLite){_grid.Columns.Add(TextColumn("生成表达式","GenerationExpression",200));_grid.Columns.Add(Flag("存储","Stored",64));}

        var add=DialogUi.Secondary("＋ 新增字段",()=>Insert(false));
        var copy=DialogUi.Secondary("复制字段",()=>Insert(true));
        var remove=DialogUi.Secondary("移除字段",()=>{
            if(Commit() && _grid.SelectedItem is FieldDefinition field)_fields.Remove(field);
        });
        var up=DialogUi.Secondary("上移",()=>Move(-1));var down=DialogUi.Secondary("下移",()=>Move(1));
        up.IsVisible=down.IsVisible=!existing;
        var types=new ComboBox{Width=164,PlaceholderText="快速设置类型",ItemsSource=Types()};
        types.SelectionChanged+=(_,_)=>{
            if(types.SelectedItem is not string type || !Commit())return;
            if(_grid.SelectedItem is FieldDefinition field){
                field.Type=type;
                int i=_fields.IndexOf(field);_fields[i]=field;_grid.SelectedItem=field;
                InvalidatePreview();
            }else DialogUi.Error(_status,"请先选中字段。");
            types.SelectedIndex=-1;
        };
        var toolbar=Row(add,copy,remove,up,down,types,_summary);
        toolbar.Margin=new Thickness(0,6,0,8);
        var fieldBody=new Grid{RowDefinitions=new("Auto,*,Auto")};
        fieldBody.Children.Add(toolbar);
        var frame=new Border{Classes={"flatPanel"},Padding=new Thickness(0),Child=_grid};
        Grid.SetRow(frame,1);fieldBody.Children.Add(frame);
        var hint=Hint("双击编辑字段。主键自动设为非空，默认值填写 SQL 表达式。");
        hint.Margin=new Thickness(2,6,0,0);Grid.SetRow(hint,2);fieldBody.Children.Add(hint);
        var fieldsTab=new TabItem{Header="字段",Content=fieldBody};
        var indexesTab=new TabItem{Header="索引",Content=_indexes,IsVisible=existing&&!td};
        var expressionTab=new TabItem{Header="表达式",Content=_expression};
        var tabs=new[]{fieldsTab,indexesTab,expressionTab};
        _tabs.ItemsSource=tabs;_tabs.SelectedIndex=0;
        _indexes.SelectionChanged+=(_,_)=>{if(_indexes.SelectedItem is IndexInfo idx && Operation=="删除索引")_extra.Text=idx.Name;};

        void UpdateMode(){
            bool index=Operation=="创建索引";
            bool expression=Operation is "创建视图" or "创建子表";
            bool fields=Operation is "创建表" or "创建超级表" or "设计表" || index;
            _extra.IsVisible=Operation is "创建索引" or "删除索引" or "创建子表" or "设置 TTL";
            _extra.Watermark=Operation switch{"创建子表"=>"超级表名称","设置 TTL"=>"保留天数",_=>"索引名称"};
            _extra.Text="";_unique.IsVisible=index;
            _expression.Watermark=Operation=="创建视图"?"输入视图的 SELECT 语句":"输入 TAGS 值，省略外层括号";
            toolbar.IsVisible=!index || !existing;
            indexed.IsVisible=index && existing;
            if(td)_grid.Columns.Last().IsVisible=Operation=="创建超级表" || _selected?.Kind=="超级表";
            foreach(var col in _grid.Columns)col.IsReadOnly=index && existing && col!=indexed;
            hint.Text=index?(existing?"勾选要加入索引的字段，按表中字段顺序生成索引。":"按索引顺序填写字段名称。"):
                td?"第一列使用 TIMESTAMP，超级表需要至少一个标签。":
                kind==DatabaseKind.SQLite&&existing?"双击编辑字段。修改类型、约束、主键或列顺序时会自动重建表并预览完整 SQL。":"双击编辑字段。主键自动设为非空，默认值填写 SQL 表达式。";
            _tabs.IsVisible=fields || expression || (existing && Operation=="删除索引");
            expressionTab.IsVisible=expression;fieldsTab.IsVisible=fields;
            _tabs.SelectedIndex=expression?2:fields?0:1;
            _save.Content=_execute is null?"采用 SQL":existing?"应用变更":"创建";
            InvalidatePreview();
        }
        _operation.SelectionChanged+=(_,_)=>UpdateMode();
        foreach(var box in new[]{_name,_schema,_expression,_extra})box.TextChanging+=(_,_)=>InvalidatePreview();
        _unique.IsCheckedChanged+=(_,_)=>InvalidatePreview();
        _fields.CollectionChanged+=(_,_)=>{_summary.Text=$"{_fields.Count} 个字段";InvalidatePreview();};
        _grid.CellEditEnded+=(_,_)=>InvalidatePreview();
        _grid.SelectionChanged+=(_,_)=>{copy.IsEnabled=remove.IsEnabled=_grid.SelectedItem is FieldDefinition;up.IsEnabled=_grid.SelectedIndex>0;down.IsEnabled=_grid.SelectedIndex>=0&&_grid.SelectedIndex<_fields.Count-1;};
        if(!existing){
            _fields.Add(kind==DatabaseKind.SQLite
                ?new(){Name="id",Type="INTEGER",Nullable=false,PrimaryKey=true,Identity=true}
                :new(){Name=td?"ts":"id",Type=td?"TIMESTAMP":"INT",Nullable=false,PrimaryKey=!td});
            _grid.SelectedIndex=0;
        }
        UpdateMode();
        var copySql=DialogUi.Secondary("复制 SQL",async()=>{
            if(await Generate() && Clipboard is {} clipboard){
                try{await clipboard.SetTextAsync(_preview.Text);DialogUi.Info(_status,"已复制 SQL。");}catch(Exception ex){DialogUi.Error(_status,ex.Message);}
            }
        });
        var bar=Row(new TextBlock{Text="SQL 预览",Classes={"sectionTitle"},VerticalAlignment=VerticalAlignment.Center},copySql);
        bar.Margin=new Thickness(0,9,0,6);
        var body=new Grid{RowDefinitions=new("Auto,2*,Auto,*"),Margin=new Thickness(20,12)};
        body.Children.Add(band);Grid.SetRow(_tabs,1);body.Children.Add(_tabs);
        Grid.SetRow(bar,2);body.Children.Add(bar);Grid.SetRow(_preview,3);body.Children.Add(_preview);
        _save.Click+=async(_,_)=>await Save();
        var generate=DialogUi.Secondary("生成 SQL",async()=>await Generate());
        var footer=DialogUi.Footer(_status,DialogUi.Secondary("取消",()=>Close()),generate,_save);
        Content=DialogUi.Shell(title+"   "+(selected?.ToString()??""),$"{kind}   /   {database}",body,footer);
        Closing+=(_,e)=>{if(_executing)e.Cancel=true;};
        Closed+=(_,_)=>{_lifetime.Cancel();_lifetime.Dispose();};
        if(existing)Opened+=async(_,_)=>await LoadExisting();
    }

    private void InvalidatePreview()=>_preview.Text="";
    private bool Commit()=>_grid.CommitEdit(DataGridEditingUnit.Cell,true)&&_grid.CommitEdit(DataGridEditingUnit.Row,true);
    private void Insert(bool duplicate)
    {
        if(!Commit())return;
        var source=_grid.SelectedItem as FieldDefinition;
        var field=duplicate && source is not null?new FieldDefinition{Name=source.Name+"_copy",Type=source.Type,Default=source.Default,Nullable=source.Nullable,Comment=source.Comment}:new FieldDefinition();
        int index=duplicate?_grid.SelectedIndex+1:_fields.Count;
        _fields.Insert(index,field);
        _grid.SelectedItem=field;_grid.CurrentColumn=_grid.Columns[1];_grid.ScrollIntoView(field,_grid.CurrentColumn);_grid.Focus();_grid.BeginEdit();
    }
    private void Move(int offset)
    {
        if(!Commit())return;
        int from=_grid.SelectedIndex,to=from+offset;
        if(from<0 || to<0 || to>=_fields.Count)return;
        _fields.Move(from,to);_grid.SelectedIndex=to;
    }
    private async Task LoadExisting()
    {
        var ct=_lifetime.Token;
        var root=(Control)Content!;root.IsEnabled=false;
        DialogUi.Info(_status,"正在读取表结构…");
        try{
            var columns=await _provider.ColumnsAsync(_selected!,ct);
            ct.ThrowIfCancellationRequested();
            if(columns.Count==0)throw new InvalidOperationException("未读取到字段，请确认表名与访问权限。");
            _original=columns;
            foreach(var column in columns)_fields.Add(FieldDefinition.FromColumn(column));
            _grid.SelectedIndex=0;
            DialogUi.Info(_status,"已加载现有字段，保存前可预览变更。");
            if(_kind!=DatabaseKind.TDengine){
                var indexes=await _provider.IndexesAsync(_selected!,ct);
                _indexes.ItemsSource=indexes.GroupBy(i=>i.Name).Select(g=>new IndexInfo(g.Key,string.Join(", ",g.Select(i=>i.Columns)),g.First().Kind)).ToArray();
                _indexes.ItemTemplate=new Avalonia.Controls.Templates.FuncDataTemplate<IndexInfo>((i,_)=>i is null?new Border():Row(
                    new TextBlock{Text=i.Name,Width=196,FontWeight=Avalonia.Media.FontWeight.SemiBold},new TextBlock{Text=i.Kind,Width=80},Hint(i.Columns)));
                if(indexes.Count==0){_indexes.ItemTemplate=null;_indexes.ItemsSource=new[]{"暂无索引"};}
            }
        }catch(OperationCanceledException) when(ct.IsCancellationRequested){}
        catch(Exception ex){DialogUi.Error(_status,(_original is null?"加载字段失败：":"加载索引失败：")+ex.Message);}
        finally{root.IsEnabled=true;_save.IsEnabled=_original is not null;}
    }
    private async Task<bool> Generate()
    {
        try{
            InvalidatePreview();
            if(!Commit())throw new ArgumentException("请先完成字段输入。");
            if(_selected is not null && _original is null)throw new ArgumentException("表结构尚未载入。");
            var table=_selected??new DbObject(_database,_schema.Text?.Trim()??"",Required(_name.Text),Operation=="创建超级表"?"超级表":"表");
            string target=_provider.Qualified(table);
            string IndexSql(){
                if(_selected is not null && _fields.Any(f=>f.Indexed && (f.Original is null || f.Name!=f.Original.Name)))
                    throw new ArgumentException("请先应用新增或重命名字段的变更，再创建索引。");
                var columns=_fields.Where(f=>_selected is null||f.Indexed).Select(f=>_provider.Quote(Required(f.Original?.Name??f.Name))).ToArray();
                if(columns.Length==0)throw new ArgumentException("请选择索引字段。");
                return $"CREATE {(_unique.IsChecked==true?"UNIQUE ":"")}INDEX {_provider.Quote(Required(_extra.Text))} ON {target} ({string.Join(", ",columns)});";
            }
            _preview.Text=Operation switch{
                "创建表" or "创建超级表" or "设计表"=>await TableDesign.BuildAsync(_provider,_kind,table,_fields,_original,_lifetime.Token),
                "创建视图"=>$"CREATE VIEW {target} AS\n{Required(_expression.Text)};",
                "创建索引"=>IndexSql(),
                "删除索引"=>_kind is DatabaseKind.MySQL or DatabaseKind.SqlServer?$"DROP INDEX {_provider.Quote(Required(_extra.Text))} ON {target};":$"DROP INDEX {_provider.Quote(table.Schema)}.{_provider.Quote(Required(_extra.Text))};",
                "删除表"=>$"DROP TABLE {target};",
                "删除视图"=>$"DROP VIEW {target};",
                "创建子表"=>$"CREATE TABLE {target} USING {_provider.Qualified(table with{Name=Required(_extra.Text)})} TAGS ({Required(_expression.Text)});",
                "设置 TTL"=>int.TryParse(_extra.Text,out var ttl)&&ttl>=0?$"ALTER TABLE {target} TTL {ttl};":throw new ArgumentException("TTL 必须为非负整数。"),
                _=>throw new ArgumentException("请选择操作。")};
            DialogUi.Info(_status,"已生成当前操作的 SQL，请核对对象和字段。");
            return true;
        }catch(Exception ex){DialogUi.Error(_status,ex.Message);return false;}
    }
    private async Task Save()
    {
        if(_executing || !await Generate() || _preview.Text is not {} sql)return;
        if(_execute is null){Close(sql);return;}
        if(_selected is not null && !await DialogUi.ConfirmAsync(this,$"即将在 {_database} 执行下列变更。结构变更可能无法回滚。\n\n{sql}",SqlTools.RequiresConfirmation(sql)?"确认删除":"应用变更","确认表结构变更"))return;
        var root=(Control)Content!;_executing=true;root.IsEnabled=false;
        try{
            if(await _execute(sql)){_executing=false;Close((string?)null);}
            else DialogUi.Error(_status,"执行失败，请查看主窗口日志并核对当前表结构。");
        }catch(Exception ex){DialogUi.Error(_status,ex.Message);}
        finally{_executing=false;root.IsEnabled=true;}
    }
    private string[] Types()=>_kind switch{
        DatabaseKind.MySQL=>["INT","BIGINT","BIGINT UNSIGNED","VARCHAR(255)","TEXT","DECIMAL(12,2)","DATETIME","TIMESTAMP","JSON","TINYINT(1)"],
        DatabaseKind.PostgreSQL=>["INTEGER","BIGINT","VARCHAR(255)","TEXT","NUMERIC(12,2)","TIMESTAMP","BOOLEAN","UUID","JSONB"],
        DatabaseKind.SqlServer=>["INT","BIGINT","NVARCHAR(255)","DATETIME2","BIT","DECIMAL(12,2)","UNIQUEIDENTIFIER"],
        DatabaseKind.SQLite=>["INTEGER","TEXT","REAL","BLOB","NUMERIC"],
        _=>["TIMESTAMP","INT","BIGINT","FLOAT","DOUBLE","BOOL","VARCHAR(255)","NCHAR(64)"]
    };
    private static TextBlock Hint(string text)=>new(){Text=text,Classes={"hint"},VerticalAlignment=VerticalAlignment.Center};
    private static StackPanel Row(params Control[] controls){
        var row=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};
        foreach(var control in controls)row.Children.Add(control);
        return row;
    }
    private static string Required(string? value)=>string.IsNullOrWhiteSpace(value)?throw new ArgumentException("请填写对象名称或表达式。"):value.Trim();
}