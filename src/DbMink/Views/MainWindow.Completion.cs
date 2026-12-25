using AvaloniaEdit.CodeCompletion;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using DbMink.Models;
using DbMink.Providers;
using DbMink.Services;

namespace DbMink.Views;
public sealed partial class MainWindow
{
    private CancellationTokenSource? _completionRequest;
    private readonly Dictionary<string,(DateTime Time,IReadOnlyList<DbObject> Objects)> _objectSuggestions=new();
    private readonly Dictionary<string,(DateTime Time,IReadOnlyList<ColumnInfo> Columns)> _columnSuggestions=new();
    private void InitializeCompletion()
    {
        SqlEditor.KeyDown+=(_,e)=>{
            if(e.Key==Avalonia.Input.Key.Escape && _completionRequest!=null){
                CancelCompletion();e.Handled=true;
            }
        };
        SqlEditor.LostFocus+=(_,_)=>_completionRequest?.Cancel();
        SqlEditor.TextArea.TextEntered+=async(_,e)=>{
            if(_loading||!_vm.Settings.AutoCompletion||string.IsNullOrEmpty(e.Text))return;
            if(_completion is {} popup && popup.CompletionList.CompletionData.Count>=300)popup.Close();
            if(SqlCompletionContext.IsIdentifier(e.Text[^1])||e.Text[^1] is '.' or ',' or '(' or '@' or ' ')await ShowCompletion(true);
        };
        SqlEditor.TextArea.TextEntering+=(_,e)=>{
            // Separators belong to the user's SQL. Only explicit acceptance inserts a candidate.
            if(_completion is not null && !string.IsNullOrEmpty(e.Text) && !e.Text.All(SqlCompletionContext.IsIdentifier))
                _completion.Close();
        };
        SqlEditor.TextChanged+=(_,_)=>_completionRequest?.Cancel();
        SqlEditor.TextArea.Caret.PositionChanged+=(_,_)=>_completionRequest?.Cancel();
        Closed+=(_,_)=>CancelCompletion();
    }
    private void CancelCompletion(){_completionRequest?.Cancel();_completion?.Close();}
    private async Task ShowCompletion(bool automatic=false)
    {
        if(_completion is not null || SqlEditor.SelectionLength>0)return;
        int caret=SqlEditor.CaretOffset;
        var tab=_vm.Tab;
        var profile=tab?.Connection??_vm.Connection;
        var kind=profile?.Kind??DatabaseKind.MySQL;
        _completionRequest?.Cancel();
        using var request=new CancellationTokenSource();
        _completionRequest=request;
        var ct=request.Token;
        try{
            // Debounce before reading or scanning the document, especially for migration scripts.
            if(automatic)await Task.Delay(caret>0 && SqlEditor.Document.GetCharAt(caret-1)=='.'?60:145,ct);
            string sql=SqlEditor.Text;
            var context=sql.Length>32000?await Task.Run(()=>SqlCompletionContext.Read(sql,caret,kind),ct):SqlCompletionContext.Read(sql,caret,kind);
            ct.ThrowIfCancellationRequested();
            if(context is null)return;
            bool contextual=context.Prefix.Length==0 && (context.TablePosition||context.ColumnPosition||context.NextKeyword!=null) &&
                caret>0 && (char.IsWhiteSpace(sql[caret-1])||sql[caret-1] is ',' or '(');
            if(automatic && !context.VariablePosition && context.Qualifier.Length==0 && !contextual &&
                (context.Prefix.Length<2 || char.IsDigit(context.Prefix[0])))return;
            var suggestions=new SqlSuggestions(context,kind);
            IReadOnlyList<SqlCompletionData> entries;
            if((suggestions.NeedsCatalog || tab?.Table!=null && !context.VariablePosition) &&
                profile!=null && !_vm.IsClosed(profile) && !string.IsNullOrWhiteSpace(profile.Database)){
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromSeconds(4));
                await using var provider=DbProviderFactory.Create(profile);
                try{
                    var key=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(profile)));
                    if(!_objectSuggestions.TryGetValue(key,out var cached)||DateTime.UtcNow-cached.Time>TimeSpan.FromSeconds(60)){
                        cached=(DateTime.UtcNow,await provider.ObjectsLiteAsync(profile.Database,deadline.Token));
                        if(_objectSuggestions.Count>20){_objectSuggestions.Clear();_columnSuggestions.Clear();}
                        _objectSuggestions[key]=cached;
                    }
                    IReadOnlyList<DbObject> catalog=cached.Objects;
                    string? defaultSchema=profile.Kind==DatabaseKind.PostgreSQL?profile.Schema:null;
                    foreach(var (table,reference) in suggestions.Tables(provider,catalog,tab?.Table,defaultSchema)){
                        string columnKey=key+"|"+table.Schema+"|"+table.Name;
                        if(!_columnSuggestions.TryGetValue(columnKey,out var columns)||DateTime.UtcNow-columns.Time>TimeSpan.FromSeconds(60)){
                            columns=(DateTime.UtcNow,await provider.ColumnsAsync(table,deadline.Token));
                            if(_columnSuggestions.Count>=256)_columnSuggestions.Clear();
                            _columnSuggestions[columnKey]=columns;
                        }
                        suggestions.AddColumns(reference,columns.Columns);
                    }
                }catch(OperationCanceledException) when(!ct.IsCancellationRequested){}
                catch(Exception ex) when(!ct.IsCancellationRequested){if(!automatic)_vm.Log("补全元数据暂不可用："+ex.Message);}
                entries=suggestions.Results(provider);
            }else entries=suggestions.Results(null);
            ct.ThrowIfCancellationRequested();
            if(_vm.Tab!=tab || (tab?.Connection??_vm.Connection)!=profile || SqlEditor.CaretOffset!=caret || _completion!=null ||
                automatic&&!SqlEditor.IsKeyboardFocusWithin)return;
            if(entries.Count==0){if(!automatic)_vm.Log("当前位置没有匹配的补全项。");return;}
            var window=new CompletionWindow(SqlEditor.TextArea){StartOffset=context.Start,Width=448,MaxWidth=448,MaxHeight=284};
            _completion=window;
            var list=window.CompletionList.ListBox;
            list.Background=Brush.Parse(_vm.Settings.Dark?"#202A3A":"#FFFFFF");
            list.BorderBrush=Brush.Parse(_vm.Settings.Dark?"#465773":"#C8D4E5");
            list.BorderThickness=new Thickness(1);
            list.CornerRadius=new CornerRadius(6);
            list.ItemTemplate=new FuncDataTemplate<ICompletionData>((item,_)=>item is SqlCompletionData data?CompletionRow(data):new Border());
            foreach(var entry in entries)window.CompletionList.CompletionData.Add(entry);
            window.Closed+=(_,_)=>{if(_completion==window)_completion=null;};
            window.Show();window.CompletionList.SelectItem(context.Prefix);
        }catch(OperationCanceledException) when(ct.IsCancellationRequested){}
        catch(Exception ex){CancelCompletion();if(!automatic)_vm.Log("补全失败："+ex.Message,"Warn");}
        finally{if(_completionRequest==request)_completionRequest=null;}
    }

    private Control CompletionRow(SqlCompletionData data)
    {
        bool dark=_vm.Settings.Dark;
        var color=data.Category switch{
            "字段" or "变量"=>dark?"#64D5C8":"#067267",
            "函数"=>dark?"#C9A8FA":"#763DAA",
            "表" or "视图" or "别名"=>dark?"#FFC47A":"#97530B",
            _=>dark?"#92BFFF":"#1D58B0"};
        var row=new Grid{ColumnDefinitions=new("48,Auto,*"),Width=400,Margin=new Thickness(5,3),MinHeight=22};
        var label=new Border{
            Background=Brush.Parse("#1A"+color[1..]),CornerRadius=new CornerRadius(4),VerticalAlignment=VerticalAlignment.Center,
            Child=new TextBlock{Text=data.Category,FontSize=11,Foreground=Brush.Parse(color),HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,2)}
        };
        var name=new TextBlock{Text=data.DisplayName,FontFamily=SqlEditor.FontFamily,FontSize=Math.Clamp(SqlEditor.FontSize-1,13,18),
            TextTrimming=TextTrimming.CharacterEllipsis,MaxWidth=195,Margin=new Thickness(9,0,8,0),VerticalAlignment=VerticalAlignment.Center};
        var detail=new TextBlock{Text=data.Detail,FontSize=12,Opacity=.76,TextAlignment=TextAlignment.Right,
            TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
        Grid.SetColumn(name,1);Grid.SetColumn(detail,2);
        if(data.Detail.Length>20 || data.Text.Length>19)ToolTip.SetTip(row,new TextBlock{
            Text=data.DisplayName+"   "+data.Detail,MaxWidth=460,TextWrapping=TextWrapping.Wrap});
        row.Children.Add(label);row.Children.Add(name);row.Children.Add(detail);
        return row;
    }
}
