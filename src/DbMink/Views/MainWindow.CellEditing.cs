using System.Data;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DbMink.Models;
using DbMink.Services;

namespace DbMink.Views;

public sealed partial class MainWindow
{
    private bool IsWritableSession(out TableEditSession? session)
    {
        session=_vm.Tab?.Edits;
        return !_vm.Busy && !Results.IsReadOnly && session is {CommitUncertain:false}
            && (_vm.Tab?.Connection is not {} connection || !_vm.IsClosed(connection));
    }

    private bool CanEditCell(ResultRow row,ResultTextColumn column,bool report)
    {
        if(!IsWritableSession(out var session) || session is null)
        {
            if(report)_vm.Log("当前结果只读：仅从对象树打开的有主键关系表可编辑。","Warn");
            return false;
        }
        if(!session.CanEditColumn(column.ColumnIndex))
        {
            if(report)
            {
                var reason=session.ColumnReadOnlyReason(column.ColumnIndex)??"当前字段只读";
                var name=column.ColumnIndex>=0&&column.ColumnIndex<session.Columns.Count?session.Columns[column.ColumnIndex].Name:column.HeaderName;
                _vm.Log($"字段 {name} 只读：{reason}。","Warn");
            }
            return false;
        }
        return true;
    }

    private void EditCurrentCell(object? sender,RoutedEventArgs e)
    {
        if(_vm.Busy || IsGridEditing() || !FlushGridEdits())return;
        if(!TryGetActiveCell(out var row,out var column))
        {
            _vm.Log("请先选择要编辑的单元格。","Warn");
            return;
        }
        BeginEditingCell(row,column);
    }

    private void BeginEditingCell(ResultRow row,ResultTextColumn column)
    {
        if(IsGridEditing())return;
        if(!CanEditCell(row,column,true))return;
        _vm.CancelPageLoad();
        ResetBatchTyping();
        if(!_cellSelectionMode || !_cellSelection.Contains((row.Row,column.ColumnIndex)))SelectSingleCell(row,column);
        Results.Focus();
        if(!Results.BeginEdit())_vm.Log("无法进入单元格编辑，请重新选择该单元格。","Warn");
    }

    private bool _batchTypingPending;
    private bool _batchTypingValueValid;
    private List<(DataRow Row,int Column)> _batchTypingCells=[];

    private void ResetBatchTyping()
    {
        _batchTypingPending=false;
        _batchTypingValueValid=false;
        _batchTypingCells=[];
    }

    // 多选单元格后直接键入时，保留选区并把输入值填充到整个选区
    private List<(DataRow Row,int Column)>? MultiCellTargets(ResultRow row,ResultTextColumn column)
    {
        if(!_cellSelectionMode || _cellSelection.Count<2)return null;
        if(!_cellSelection.Contains((row.Row,column.ColumnIndex)))return null;
        var cells=TargetCells();
        return cells.Count>1?cells:null;
    }

    private void StartEditingCell(ResultRow row,ResultTextColumn column,string initialText)
    {
        if(!CanEditCell(row,column,true))return;
        _vm.CancelPageLoad();
        var batchCells=MultiCellTargets(row,column);
        if(batchCells is null)
        {
            ResetBatchTyping();
            SelectSingleCell(row,column);
        }
        else
        {
            _batchTypingPending=true;
            _batchTypingCells=batchCells;
            SetGridCurrent(row,column);
            ApplyCellSelectionVisuals();
        }
        Results.Focus();
        if(!Results.BeginEdit()){ResetBatchTyping();_vm.Log("无法进入单元格编辑，请重新选择该单元格。","Warn");return;}
        Dispatcher.UIThread.Post(()=>{
            if(!IsGridEditing())return;
            var editor=Results.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t=>t.IsEffectivelyVisible);
            if(editor is null)return;
            editor.Text=initialText;
            editor.CaretIndex=initialText.Length;
            editor.Focus();
        },DispatcherPriority.Input);
    }

    private void GridCellEditEnding(object? sender,DataGridCellEditEndingEventArgs e)
    {
        if(!_batchTypingPending)return;
        _batchTypingValueValid=false;
        if(e.EditAction!=DataGridEditAction.Commit)return;
        if(e.Column is not ResultTextColumn column || _vm.Tab?.Edits is not {} session)return;
        if(e.EditingElement is not TextBox editor)return;
        try{
            // 先在活动列上验证输入，避免活动单元格无效时仍把旧值填到其他列
            DataValues.ForColumn(editor.Text??"",session.Columns[column.ColumnIndex],session.Kind);
            _batchTypingValueValid=true;
        }catch{_batchTypingValueValid=false;}
    }

    private DataGridCell? _paddedEditingCell;

    // 单元格默认有 7px 横向内边距；编辑时临时清零，让输入框真正铺满单元格
    private void GridPreparingCellForEdit(object? sender,DataGridPreparingCellForEditEventArgs e)
    {
        RestoreEditingCellPadding();
        if(AncestorOrSelf<DataGridCell>(e.EditingElement) is not {} cell)return;
        _paddedEditingCell=cell;
        cell.Padding=new Thickness(0);
    }

    private void RestoreEditingCellPadding()
    {
        _paddedEditingCell?.ClearValue(DataGridCell.PaddingProperty);
        _paddedEditingCell=null;
    }

    private void GridCellEditEnded(object? sender,DataGridCellEditEndedEventArgs e)
    {
        RestoreEditingCellPadding();
        if(!_batchTypingPending)return;
        var cells=_batchTypingCells;
        bool valid=_batchTypingValueValid;
        ResetBatchTyping();
        if(e.EditAction!=DataGridEditAction.Commit || !valid || cells.Count<2)return;
        if(e.Column is not ResultTextColumn column || Results.SelectedItem is not ResultRow row)return;
        if(_vm.Busy || Results.IsReadOnly || _vm.Tab?.Edits is not {} session)return;
        object? value=row[column.ColumnIndex];
        if(value is DBNull)value=null;
        var inputs=cells
            .Where(cell=>!(ReferenceEquals(cell.Row,row.Row)&&cell.Column==column.ColumnIndex))
            .Select(cell=>new CellEditInput(cell.Row,cell.Column,value)).ToArray();
        if(inputs.Length==0)return;
        int applied=0,skipped=0;
        // 按列分别转换：某一列类型不接受该值时只跳过该列，其余列照常填充
        foreach(var group in inputs.GroupBy(cell=>cell.Column))
        {
            try{
                var result=session.SetValues(group.ToArray());
                applied+=result.Applied;skipped+=result.SkippedReadOnly;
            }catch{skipped+=group.Count();}
        }
        if(applied>0)_vm.Log($"已填充选区 {applied} 个单元格"+(skipped>0?$"，跳过 {skipped} 个":"")+"；改动已暂存，按 Ctrl+S 或点击“提交变更”后写入数据库。",skipped>0?"Warn":"Info");
        else _vm.Log("未能填充选区：所选列的数据类型不接受该输入。","Warn");
        UpdateEditControls();
        UpdateSelectionUi();
    }

    private void LogBatchResult(string action,EditBatchResult result,string? extra=null)
    {
        var parts=new List<string>{$"{action} {result.Applied} 个单元格"};
        if(result.SkippedReadOnly>0)parts.Add($"跳过 {result.SkippedReadOnly} 个只读单元格");
        if(result.SkippedNotNull>0)parts.Add($"跳过 {result.SkippedNotNull} 个不允许 NULL 的单元格");
        if(result.SkippedNotNumeric>0)parts.Add($"跳过 {result.SkippedNotNumeric} 个非数字或溢出单元格");
        if(!string.IsNullOrEmpty(extra))parts.Add(extra);
        bool warn=result.SkippedReadOnly>0||result.SkippedNotNull>0||result.SkippedNotNumeric>0;
        _vm.Log(string.Join("，",parts)+"；改动已暂存，按 Ctrl+S 或点击“提交变更”后写入数据库。",warn?"Warn":"Info");
    }

    private void SetCellNull(object? sender,RoutedEventArgs e)
    {
        if(_vm.Busy || Results.IsReadOnly || !FlushGridEdits() || _vm.Tab?.Edits is not {} session)return;
        _vm.CancelPageLoad();
        var cells=TargetCells();
        if(cells.Count==0){_vm.Log("请先选择要设为 NULL 的单元格。","Warn");return;}
        try{
            var result=session.SetNullCells(cells);
            if(result.Applied==0)
            {
                if(result.SkippedReadOnly>0)_vm.Log("选中的单元格均不可编辑。","Warn");
                else if(result.SkippedNotNull>0)_vm.Log("选中的字段不允许 NULL。","Warn");
                else _vm.Log("没有可设为 NULL 的单元格。","Warn");
            }
            else LogBatchResult("已设为 NULL：",result);
            UpdateEditControls();
            UpdateSelectionUi();
        }catch(Exception ex){_vm.Log(ex.Message,"Warn");}
    }

    private void FillDown(object? sender,RoutedEventArgs e)=>FillSelection(increment:false);
    private void FillIncrementDown(object? sender,RoutedEventArgs e)=>FillSelection(increment:true);
    private void FillSelection(bool increment)
    {
        if(_vm.Busy || Results.IsReadOnly || !FlushGridEdits() || _vm.Tab?.Edits is not {} session)return;
        _vm.CancelPageLoad();
        var cells=TargetCells();
        if(cells.Count==0){_vm.Log("请先选择要填充的单元格区域。","Warn");return;}
        if(!cells.GroupBy(c=>c.Column).Any(g=>g.Select(c=>c.Row).Distinct().Count()>1))
        {
            _vm.Log((increment?"向下递增":"向下填充")+"至少需要同一列选中两行。","Warn");
            return;
        }
        try{
            var result=increment?session.FillIncrement(cells):session.FillDown(cells);
            if(increment && result.Applied==0 && result.SkippedNotNumeric>0)
                _vm.Log(result.SkippedReadOnly>0?"所选单元格均不可编辑或首行不是数字，无法向下递增。":"无法向下递增：所选列首行不是数字或递增结果超出字段范围。","Warn");
            else LogBatchResult(increment?"已向下递增：":"已向下填充：",result);
            UpdateEditControls();
            UpdateSelectionUi();
        }catch(Exception ex){_vm.Log(ex.Message,"Warn");}
    }

    private void SelectCurrentColumn(object? sender,RoutedEventArgs e)
    {
        if(_vm.Busy || !FlushGridEdits())return;
        if(!TryGetActiveCell(out _,out var column)){_vm.Log("请先选择该列中的任意单元格。","Warn");return;}
        SelectColumnCells(column);
        Results.Focus();
    }

    private async void SetCellValue(object? sender,RoutedEventArgs e)=>await ShowSetValueDialogAsync();

    private async Task ShowSetValueDialogAsync()
    {
        if(_vm.Busy || Results.IsReadOnly || !FlushGridEdits() || _vm.Tab?.Edits is not {} session)return;
        _vm.CancelPageLoad();
        var cells=TargetCells();
        if(cells.Count==0){_vm.Log("请先选择要修改的单元格。","Warn");return;}
        var selectedColumns=cells.Select(c=>c.Column).Distinct().OrderBy(c=>c).ToArray();
        var editableColumns=selectedColumns.Where(c=>session.CanEditColumn(c)).ToArray();
        if(editableColumns.Length==0)
        {
            var reasons=string.Join("；",selectedColumns.Select(c=>$"{session.Columns[c].Name}：{session.ColumnReadOnlyReason(c)}"));
            _vm.Log("选中的单元格均只读："+reasons,"Warn");
            return;
        }
        int skippedReadOnly=cells.Count(c=>!session.CanEditColumn(c.Column));
        var window=DialogUi.Dialog("设置单元格值",480);
        window.SizeToContent=SizeToContent.Height;window.CanResize=false;
        var inputs=new Dictionary<int,TextBox>();
        var checks=new Dictionary<int,CheckBox>();
        var body=new StackPanel{Margin=new Thickness(24,18),Spacing=0};
        bool single=editableColumns.Length==1;
        foreach(var columnIndex in editableColumns)
        {
            var column=session.Columns[columnIndex];
            var box=new TextBox{Watermark="输入新值，回车应用"};
            inputs[columnIndex]=box;
            if(single)
            {
                body.Children.Add(DialogUi.Field($"{column.Name} ({column.Type})",box));
            }
            else
            {
                var check=new CheckBox{Content=$"{column.Name} ({column.Type})"};
                checks[columnIndex]=check;
                var row=new Grid{ColumnDefinitions=new ColumnDefinitions("Auto,*"),Margin=new Thickness(0,0,0,10)};
                row.Children.Add(check);
                box.Margin=new Thickness(10,0,0,0);
                Grid.SetColumn(box,1);row.Children.Add(box);
                body.Children.Add(row);
            }
        }
        var summary=$"将修改选中的 {cells.Count-skippedReadOnly} 个可编辑单元格"+(skippedReadOnly>0?$"（另有 {skippedReadOnly} 个只读单元格将跳过）":"")+(single?"":"；请勾选并填写需要修改的列");
        body.Children.Add(new TextBlock{Text=summary,Classes={"hint"},TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,4)});
        var status=DialogUi.Status();
        var apply=DialogUi.Primary("应用",()=>{},88);
        var cancel=DialogUi.Secondary("取消",()=>window.Close(),88);
        void Apply()
        {
            try{
                var edits=new List<CellEditInput>();
                foreach(var columnIndex in editableColumns)
                {
                    if(!single && checks[columnIndex].IsChecked!=true)continue;
                    var raw=inputs[columnIndex].Text??"";
                    foreach(var cell in cells)
                        if(cell.Column==columnIndex)edits.Add(new CellEditInput(cell.Row,columnIndex,raw));
                }
                if(edits.Count==0){DialogUi.Error(status,"请至少填写一列的输入框。");return;}
                var result=session.SetValues(edits);
                window.Close();
                _vm.Log($"设置值完成：修改 {result.Applied} 个单元格"+(result.SkippedReadOnly+skippedReadOnly>0?$"，跳过 {result.SkippedReadOnly+skippedReadOnly} 个只读单元格":"")+"；改动已暂存，按 Ctrl+S 或点击“提交变更”后写入数据库。","Info");
                UpdateEditControls();
                UpdateSelectionUi();
            }catch(Exception ex){DialogUi.Error(status,ex.Message);}
        }
        apply.Click+=(_,_)=>Apply();
        foreach(var box in inputs.Values)
            box.KeyDown+=(_,args)=>{if(args.Key==Key.Enter){args.Handled=true;Apply();}};
        window.Content=DialogUi.Shell("设置单元格值",$"{cells.Count} 格 · 单列直接输入，多列按列填写",
            new Border{Padding=new Thickness(0),Child=new ScrollViewer{MaxHeight=420,Content=body}},DialogUi.Footer(status,cancel,apply));
        window.Opened+=(_,_)=>inputs[editableColumns[0]].Focus();
        await window.ShowDialog(this);
    }

    private async void CopySelection(object? sender,RoutedEventArgs e)=>await CopySelectionAsync();

    private async Task CopySelectionAsync()
    {
        if(_vm.Busy || !FlushGridEdits() || Clipboard is not {} clipboard)return;
        var cells=TargetCells();
        if(cells.Count==0){_vm.Log("请先选择要复制的单元格。","Warn");return;}
        var selectedRows=cells.Select(c=>c.Row).ToHashSet();
        var selectedColumns=cells.Select(c=>c.Column).ToHashSet();
        var columns=DisplayColumns().Where(c=>selectedColumns.Contains(c.ColumnIndex)).ToArray();
        var rows=_resultRows?.Where(r=>selectedRows.Contains(r.Row)).ToArray()??[];
        if(columns.Length==0||rows.Length==0)return;
        var cellSet=cells.ToHashSet();
        bool preview=false;
        var lines=new List<IReadOnlyList<string>>();
        foreach(var row in rows)
        {
            var fields=new List<string>(columns.Length);
            foreach(var column in columns)
            {
                if(cellSet.Contains((row.Row,column.ColumnIndex)))
                {
                    fields.Add(column.CellText(row.Row));
                    if(column.Previewed)preview=true;
                }
                else fields.Add("");
            }
            lines.Add(fields);
        }
        await clipboard.SetTextAsync(GridClipboard.Format(lines));
        _vm.Log($"已复制选区 {cells.Count} 个单元格"+(preview?"（大字段为预览内容）":"")+"。",preview?"Warn":"Info");
    }

    private (int TopRow,int LeftColumn)? SelectionTopLeft()
    {
        var cells=TargetCells();
        if(cells.Count==0 || _resultRows is null || _resultRows.Count==0)return null;
        var columns=DisplayColumns();
        if(columns.Length==0)return null;
        var rowIndexes=_resultRows.Select((r,i)=>(r.Row,i)).GroupBy(x=>x.Row).ToDictionary(g=>g.Key,g=>g.First().i);
        var columnIndexes=columns.Select((c,i)=>(c.ColumnIndex,i)).GroupBy(x=>x.ColumnIndex).ToDictionary(g=>g.Key,g=>g.First().i);
        int top=_resultRows.Count,left=columns.Length;
        foreach(var cell in cells)
        {
            if(rowIndexes.TryGetValue(cell.Row,out var rowIndex))top=Math.Min(top,rowIndex);
            if(columnIndexes.TryGetValue(cell.Column,out var columnIndex))left=Math.Min(left,columnIndex);
        }
        return top>=_resultRows.Count||left>=columns.Length?null:(top,left);
    }

    private async void PasteSelection(object? sender,RoutedEventArgs e)=>await PasteSelectionAsync();

    private async Task PasteSelectionAsync()
    {
        if(_vm.Busy || Results.IsReadOnly || !FlushGridEdits() || _vm.Tab?.Edits is not {} session || Clipboard is not {} clipboard)return;
        _vm.CancelPageLoad();
        string? text;
        try{text=await clipboard.GetTextAsync();}catch(Exception ex){_vm.Log("读取剪贴板失败："+ex.Message,"Warn");return;}
        if(string.IsNullOrEmpty(text)){_vm.Log("剪贴板为空，没有可粘贴的数据。","Warn");return;}
        if(_vm.Busy || !ReferenceEquals(_vm.Tab?.Edits,session) || Results.IsReadOnly){_vm.Log("编辑会话已变化，粘贴已取消。","Warn");return;}
        if(!FlushGridEdits())return;
        var grid=GridClipboard.Parse(text);
        if(grid.Count==0||grid.All(r=>r.Length==0)){_vm.Log("剪贴板为空，没有可粘贴的数据。","Warn");return;}
        var rows=_resultRows;var columns=DisplayColumns();
        if(rows is null||rows.Count==0||columns.Length==0){_vm.Log("当前没有可粘贴的行。","Warn");return;}
        var origin=SelectionTopLeft();
        if(origin is null && Results.SelectedItem is ResultRow selected && Results.CurrentColumn is ResultTextColumn current)
        {
            int rowIndex=rows.IndexOf(selected),columnIndex=DisplayIndexOfColumn(current);
            if(rowIndex>=0&&columnIndex>=0)origin=(rowIndex,columnIndex);
        }
        if(origin is not {} topLeft){_vm.Log("请先选择粘贴的目标单元格。","Warn");return;}
        int maxColumns=grid.Max(r=>r.Length);
        if(maxColumns==0){_vm.Log("剪贴板为空，没有可粘贴的数据。","Warn");return;}
        var inputs=new List<CellEditInput>();
        int ignoredRows=0,ignoredColumns=0;
        for(int r=0;r<grid.Count;r++)
        {
            int targetRow=topLeft.TopRow+r;
            if(targetRow>=rows.Count){ignoredRows++;continue;}
            var resultRow=rows[targetRow];
            for(int c=0;c<grid[r].Length;c++)
            {
                int targetColumn=topLeft.LeftColumn+c;
                if(targetColumn>=columns.Length){ignoredColumns++;continue;}
                var token=grid[r][c];
                object? value=token=="NULL"?null:token;
                inputs.Add(new CellEditInput(resultRow.Row,columns[targetColumn].ColumnIndex,value));
            }
        }
        if(inputs.Count==0){_vm.Log("选区超出当前页，未粘贴任何数据。","Warn");return;}
        try{
            var result=session.SetValues(inputs);
            int appliedRows=Math.Min(grid.Count,rows.Count-topLeft.TopRow);
            int appliedColumns=Math.Min(maxColumns,columns.Length-topLeft.LeftColumn);
            SelectCellRectangle(topLeft.TopRow,topLeft.LeftColumn,topLeft.TopRow+appliedRows-1,topLeft.LeftColumn+appliedColumns-1);
            var parts=new List<string>{$"已粘贴 {result.Applied} 个单元格"};
            if(result.SkippedReadOnly>0)parts.Add($"跳过 {result.SkippedReadOnly} 个只读单元格");
            if(ignoredRows>0)parts.Add($"{ignoredRows} 行超出当前页未粘贴");
            if(ignoredColumns>0)parts.Add($"{ignoredColumns} 列超出表格未粘贴");
            _vm.Log(string.Join("，",parts)+"；改动已暂存，按 Ctrl+S 或点击“提交变更”后写入数据库。",result.SkippedReadOnly>0||ignoredRows>0||ignoredColumns>0?"Warn":"Info");
            UpdateEditControls();
            UpdateSelectionUi();
        }catch(Exception ex){_vm.Log("粘贴失败，未修改任何单元格："+ex.Message,"Warn");}
    }

    private void UpdateCellMenuState()
    {
        if(Results?.ContextMenu is null)return;
        bool editable=IsWritableSession(out var session) && session is not null;
        bool hasCells=HasTargetCells();
        var cells=hasCells?TargetCells():[];
        bool hasEditableCell=editable && cells.Any(c=>session!.CanEditColumn(c.Column));
        bool hasActive=TryGetActiveCell(out _,out var active);
        bool tableTab=_vm.Tab?.IsTableTab==true;
        bool browse=!_vm.Busy && _vm.Tab is {IsTableTab:true} tab && tab.Connection is {} profile && !_vm.IsClosed(profile);
        var rows=hasCells?SelectedRows():[];
        RefreshResultMenu.IsVisible=tableTab;
        RefreshResultMenu.IsEnabled=browse;
        EditCellMenu.IsEnabled=editable && hasActive && session!.CanEditColumn(active.ColumnIndex);
        SetCellValueMenu.IsEnabled=editable && hasEditableCell;
        NullCellMenu.IsEnabled=editable && hasEditableCell;
        bool canFill=editable && hasEditableCell && cells.GroupBy(c=>c.Column).Any(g=>g.Select(c=>c.Row).Distinct().Count()>1);
        FillDownMenu.IsEnabled=canFill;
        FillIncrementMenu.IsEnabled=canFill;
        DeleteRowMenu.IsEnabled=editable && rows.Length>0 && rows.Any(row=>row.Row.RowState!=DataRowState.Deleted);
        SelectColumnMenu.IsEnabled=!_vm.Busy && hasActive && _resultRows is {Count:>0};
        CopyCellMenu.IsEnabled=!_vm.Busy && hasActive;
        CopySelectionMenu.IsEnabled=!_vm.Busy && hasCells;
        CopyRowMenu.IsEnabled=CopyWithHeadersMenu.IsEnabled=CopyInsertMenu.IsEnabled=!_vm.Busy && rows.Length>0;
        CopyUpdateMenu.IsEnabled=!_vm.Busy && editable && rows.Any(r=>r.Row.RowState!=DataRowState.Added)
            && session!.Columns.Any(c=>c.PrimaryKey) && session.Columns.Any(c=>!c.PrimaryKey && !c.IsGenerated);
        PasteSelectionMenu.IsEnabled=editable && hasActive && _resultRows is {Count:>0};
        ViewCellMenu.IsEnabled=!_vm.Busy && hasActive;
        SizeColumnsMenu.IsEnabled=!_vm.Busy && _resultData is not null;
        AddCellFilterMenu.IsEnabled=!_vm.Busy && hasActive;
        FilterResultByCellMenu.IsEnabled=!_vm.Busy && hasActive && _resultData is not null;
        ClearResultSearchMenu.IsVisible=_resultFilter.Length>0;
        ClearResultSearchMenu.IsEnabled=!_vm.Busy && _resultFilter.Length>0;
        bool canSort=!_vm.Busy && _resultData is not null && Results.Columns.Count>0;
        bool hasSort=tableTab ? _vm.Tab!.Sort is not null : _sortMember is not null;
        SortColumnMenu.IsEnabled=canSort;
        SortColumnAscMenu.IsEnabled=SortColumnDescMenu.IsEnabled=canSort;
        SortColumnResetMenu.IsEnabled=canSort && hasSort;
        SortColumnResetMenu.Header=tableTab?"恢复默认排序（主键）":"还原排序";
    }

    private void UpdateSelectionActionStates()
    {
        var session=_vm.Tab?.Edits;
        bool writable=session is {CommitUncertain:false} && !_vm.Busy
            && (_vm.Tab?.Connection is not {} connection || !_vm.IsClosed(connection));
        AddRowButton.IsEnabled=writable;
        DeleteRowButton.IsEnabled=writable && (HasTargetCells() || Results.SelectedItem is not null);
        CommitEditsButton.IsEnabled=writable && session is {PendingCount:>0};
        RevertEditsButton.IsEnabled=session is not null && !_vm.Busy;
        UpdateEditStatus();
        UpdateSortMenuState();
    }

    private void UpdateEditStatus()
    {
        if(EditStatus is null)return;
        var session=_vm.Tab?.Edits;
        if(_vm.Tab?.Connection is {} closed && _vm.IsClosed(closed))
        {
            EditStatus.Text="连接已关闭 · 本地改动已保留，重新连接后可继续";
            return;
        }
        if(session is null)
        {
            EditStatus.Text=_vm.Tab?.IsTableTab==true?"只读 · 从对象树打开有主键的关系表可编辑":"只读结果";
            return;
        }
        if(session.CommitUncertain)
        {
            EditStatus.Text="提交结果未知 · 请核对数据库后重新加载";
            return;
        }
        var parts=new List<string>{$"待提交 {session.PendingCount} 行"};
        if(_cellSelectionMode && _cellSelection.Count>0)
        {
            int rows=_cellSelection.Select(c=>c.Row).Distinct().Count();
            int columns=_cellSelection.Select(c=>c.Column).Distinct().Count();
            parts.Add(columns==1?$"已选 {_cellSelection.Count} 格":$"已选 {_cellSelection.Count} 格（{columns} 列 × {rows} 行）");
        }
        if(TryGetActiveCell(out _,out var column))
        {
            if(!session.CanEditColumn(column.ColumnIndex) && session.ColumnReadOnlyReason(column.ColumnIndex) is {} reason)parts.Add($"当前列只读：{reason}");
            else if(_cellSelectionMode && _cellSelection.Count>1)parts.Add("键入将填充选区");
            else parts.Add("双击或键入编辑");
        }
        else parts.Add("双击单元格编辑");
        EditStatus.Text=string.Join(" · ",parts);
    }
}
