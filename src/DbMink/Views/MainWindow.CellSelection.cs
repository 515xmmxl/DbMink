using System.Data;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DbMink.Models;
using DbMink.Services;

namespace DbMink.Views;

public sealed partial class MainWindow
{
    private readonly HashSet<(DataRow Row,int Column)> _cellSelection=[];
    private (DataRow Row,int Column)? _cellAnchor;
    private (DataRow Row,int Column)? _cellFocus;
    private bool _cellSelectionMode;
    private bool _cellDragActive;
    private (DataRow Row,int Column) _cellDragStart;
    private bool _suppressGridSelection;

    private void InitializeCellEditing()
    {
        Results.AddHandler(PointerPressedEvent,GridPointerPressed,RoutingStrategies.Tunnel,handledEventsToo:true);
        Results.AddHandler(PointerMovedEvent,GridPointerMoved,RoutingStrategies.Tunnel,handledEventsToo:true);
        Results.AddHandler(PointerReleasedEvent,GridPointerReleased,RoutingStrategies.Tunnel,handledEventsToo:true);
        Results.AddHandler(KeyDownEvent,GridKeyDown,RoutingStrategies.Tunnel,handledEventsToo:true);
        Results.AddHandler(InputElement.TextInputEvent,GridTextInput,RoutingStrategies.Tunnel,handledEventsToo:true);
        Results.AddHandler(ScrollViewer.ScrollChangedEvent,(_,_)=>ApplyCellSelectionVisuals(),RoutingStrategies.Bubble,handledEventsToo:true);
        Results.AddHandler(ContextRequestedEvent,GridContextRequested,RoutingStrategies.Tunnel,handledEventsToo:true);
        Results.PreparingCellForEdit+=GridPreparingCellForEdit;
        Results.CellEditEnding+=GridCellEditEnding;
        Results.CellEditEnded+=GridCellEditEnded;
        Results.ContextMenu!.Opening+=(_,_)=>UpdateCellMenuState();
        Results.LoadingRow+=(_,_)=>Dispatcher.UIThread.Post(ApplyCellSelectionVisuals);
    }

    private static T? AncestorOrSelf<T>(object? source) where T:class
    {
        if(source is not Visual visual)return null;
        if(visual is T match)return match;
        return visual.GetVisualAncestors().OfType<T>().FirstOrDefault();
    }

    private static DataGridCell? CellOf(object? source)=>AncestorOrSelf<DataGridCell>(source);

    private DataGridCell? CellAtPoint(Point point)
    {
        var hit=Results.InputHitTest(point) as Visual;
        return hit is null?null:CellOf(hit);
    }

    private bool IsGridEditing()=>Results is not null && Results.GetVisualDescendants().OfType<TextBox>().Any(t=>t.IsEffectivelyVisible);

    private ResultTextColumn[] DisplayColumns()
        =>Results?.Columns.OfType<ResultTextColumn>().OrderBy(c=>c.DisplayIndex).ToArray()??[];

    private ResultTextColumn? ColumnAtDisplayIndex(int displayIndex)
    {
        var columns=DisplayColumns();
        return displayIndex>=0&&displayIndex<columns.Length?columns[displayIndex]:null;
    }

    private int DisplayIndexOfColumn(ResultTextColumn column)
    {
        var columns=DisplayColumns();
        for(int i=0;i<columns.Length;i++)if(ReferenceEquals(columns[i],column))return i;
        return -1;
    }

    private ResultRow? FindResultRow(DataRow row)=>_resultRows?.FirstOrDefault(r=>ReferenceEquals(r.Row,row));

    private bool TryGetActiveCell(out ResultRow row,out ResultTextColumn column)
    {
        row=null!;column=null!;
        if(_cellSelectionMode && (_cellAnchor??_cellFocus) is {} active)
        {
            var found=FindResultRow(active.Row);
            var col=DisplayColumns().FirstOrDefault(c=>c.ColumnIndex==active.Column);
            if(found is null||col is null)return false;
            row=found;column=col;return true;
        }
        if(Results.SelectedItem is ResultRow selected && Results.CurrentColumn is ResultTextColumn current)
        {
            row=selected;column=current;return true;
        }
        return false;
    }

    private bool HasTargetCells()
    {
        if(_cellSelectionMode && _cellSelection.Count>0)return true;
        return Results.CurrentColumn is ResultTextColumn && (Results.SelectedItem is ResultRow || Results.SelectedItems.Count>0);
    }

    private List<(DataRow Row,int Column)> OrderedSelectionCells()
    {
        var result=new List<(DataRow Row,int Column)>();
        if(_resultRows is null || _cellSelection.Count==0)return result;
        var columns=DisplayColumns();
        var byRow=_cellSelection.GroupBy(c=>c.Row).ToDictionary(g=>g.Key,g=>g.Select(c=>c.Column).ToHashSet());
        foreach(var row in _resultRows)
        {
            if(!byRow.TryGetValue(row.Row,out var selectedColumns))continue;
            foreach(var column in columns)
                if(selectedColumns.Contains(column.ColumnIndex))result.Add((row.Row,column.ColumnIndex));
        }
        return result;
    }

    private List<(DataRow Row,int Column)> TargetCells()
    {
        if(_cellSelectionMode && _cellSelection.Count>0)return OrderedSelectionCells();
        var rows=new HashSet<ResultRow>(Results.SelectedItems.OfType<ResultRow>());
        if(rows.Count==0 && Results.SelectedItem is ResultRow single)rows.Add(single);
        if(rows.Count==0 || Results.CurrentColumn is not ResultTextColumn column)return [];
        var result=new List<(DataRow Row,int Column)>();
        if(_resultRows is not null)
        {
            foreach(var item in _resultRows)
                if(rows.Contains(item))result.Add((item.Row,column.ColumnIndex));
        }
        else
        {
            foreach(var item in rows)result.Add((item.Row,column.ColumnIndex));
        }
        return result;
    }

    private void SetGridCurrent(ResultRow row,ResultTextColumn column)
    {
        _suppressGridSelection=true;
        try
        {
            if(Results.SelectedItems.Count>0)Results.SelectedItems.Clear();
            Results.SelectedItem=row;
            Results.CurrentColumn=column;
        }
        finally{_suppressGridSelection=false;}
    }

    private void SelectSingleCell(ResultRow row,ResultTextColumn column)
    {
        var key=(row.Row,column.ColumnIndex);
        _cellSelection.Clear();
        _cellSelectionMode=true;
        _cellSelection.Add(key);
        _cellAnchor=key;_cellFocus=key;
        SetGridCurrent(row,column);
        ApplyCellSelectionVisuals();
        UpdateSelectionUi();
    }

    private void RebuildCellRange(ResultRow anchorRow,ResultTextColumn anchorColumn,ResultRow focusRow,ResultTextColumn focusColumn)
    {
        if(_resultRows is null)return;
        int anchorRowIndex=_resultRows.IndexOf(anchorRow);
        int focusRowIndex=_resultRows.IndexOf(focusRow);
        int anchorColumnIndex=DisplayIndexOfColumn(anchorColumn);
        int focusColumnIndex=DisplayIndexOfColumn(focusColumn);
        if(anchorRowIndex<0||focusRowIndex<0||anchorColumnIndex<0||focusColumnIndex<0)return;
        int top=Math.Min(anchorRowIndex,focusRowIndex),bottom=Math.Max(anchorRowIndex,focusRowIndex);
        int left=Math.Min(anchorColumnIndex,focusColumnIndex),right=Math.Max(anchorColumnIndex,focusColumnIndex);
        var columns=DisplayColumns();
        _cellSelection.Clear();
        _cellSelectionMode=true;
        for(int r=top;r<=bottom;r++)
        {
            var resultRow=_resultRows[r];
            for(int c=left;c<=right;c++)
                _cellSelection.Add((resultRow.Row,columns[c].ColumnIndex));
        }
        _cellAnchor=(anchorRow.Row,anchorColumn.ColumnIndex);
        _cellFocus=(focusRow.Row,focusColumn.ColumnIndex);
        SetGridCurrent(anchorRow,anchorColumn);
        ApplyCellSelectionVisuals();
        UpdateSelectionUi();
    }

    private void ExtendCellSelectionTo(ResultRow row,ResultTextColumn column)
    {
        if(_cellAnchor is not {} anchor || FindResultRow(anchor.Row) is not {} anchorRow || DisplayColumns().FirstOrDefault(c=>c.ColumnIndex==anchor.Column) is not {} anchorColumn)
        {
            SelectSingleCell(row,column);
            return;
        }
        RebuildCellRange(anchorRow,anchorColumn,row,column);
    }

    private void ToggleCellSelection(ResultRow row,ResultTextColumn column)
    {
        var key=(row.Row,column.ColumnIndex);
        _cellSelectionMode=true;
        if(!_cellSelection.Remove(key))
        {
            _cellSelection.Add(key);
            if(_cellAnchor is null)_cellAnchor=key;
            _cellFocus=key;
        }
        else if(_cellSelection.Count==0)
        {
            _cellSelectionMode=false;_cellAnchor=null;_cellFocus=null;
        }
        else
        {
            if(_cellAnchor==key)_cellAnchor=_cellSelection.First();
            if(_cellFocus==key)_cellFocus=_cellAnchor;
        }
        SetGridCurrent(row,column);
        ApplyCellSelectionVisuals();
        UpdateSelectionUi();
    }

    private void SelectColumnCells(ResultTextColumn column)
    {
        if(_resultRows is null || _resultRows.Count==0)return;
        _cellSelection.Clear();
        _cellSelectionMode=true;
        foreach(var row in _resultRows)
            if(row.Row.RowState is not (DataRowState.Deleted or DataRowState.Detached))
                _cellSelection.Add((row.Row,column.ColumnIndex));
        if(_cellSelection.Count==0)
        {
            _cellSelectionMode=false;_cellAnchor=null;_cellFocus=null;
            ApplyCellSelectionVisuals();
            UpdateSelectionUi();
            return;
        }
        var first=_resultRows[0];
        _cellAnchor=(first.Row,column.ColumnIndex);
        _cellFocus=_cellAnchor;
        SetGridCurrent(first,column);
        ApplyCellSelectionVisuals();
        UpdateSelectionUi();
    }

    private void SelectCellRectangle(int topRow,int leftColumn,int bottomRow,int rightColumn)
    {
        if(_resultRows is null || _resultRows.Count==0)return;
        var columns=DisplayColumns();
        if(columns.Length==0)return;
        topRow=Math.Clamp(topRow,0,_resultRows.Count-1);bottomRow=Math.Clamp(bottomRow,0,_resultRows.Count-1);
        leftColumn=Math.Clamp(leftColumn,0,columns.Length-1);rightColumn=Math.Clamp(rightColumn,0,columns.Length-1);
        if(topRow>bottomRow)(topRow,bottomRow)=(bottomRow,topRow);
        if(leftColumn>rightColumn)(leftColumn,rightColumn)=(rightColumn,leftColumn);
        _cellSelection.Clear();
        _cellSelectionMode=true;
        for(int r=topRow;r<=bottomRow;r++)
            for(int c=leftColumn;c<=rightColumn;c++)
                _cellSelection.Add((_resultRows[r].Row,columns[c].ColumnIndex));
        var firstRow=_resultRows[topRow];
        _cellAnchor=(firstRow.Row,columns[leftColumn].ColumnIndex);
        _cellFocus=(_resultRows[bottomRow].Row,columns[rightColumn].ColumnIndex);
        SetGridCurrent(firstRow,columns[leftColumn]);
        ApplyCellSelectionVisuals();
        UpdateSelectionUi();
    }

    private void ResetCellSelection()
    {
        ResetBatchTyping();
        _cellSelection.Clear();
        _cellAnchor=null;_cellFocus=null;_cellSelectionMode=false;_cellDragActive=false;
        if(Results is not null)ApplyCellSelectionVisuals();
    }

    private void ClearCellSelectionMode()
    {
        if(!_cellSelectionMode && _cellSelection.Count==0)return;
        ResetBatchTyping();
        _cellSelection.Clear();_cellAnchor=null;_cellFocus=null;_cellSelectionMode=false;ApplyCellSelectionVisuals();
    }

    private void ApplyCellSelectionVisuals()
    {
        if(Results is null)return;
        bool activeSelection=_cellSelectionMode && _cellSelection.Count>0;
        foreach(var cell in Results.GetVisualDescendants().OfType<DataGridCell>())
        {
            if(cell.DataContext is not ResultRow row || cell.Tag is not ResultTextColumn column)continue;
            var key=(row.Row,column.ColumnIndex);
            bool selected=activeSelection && _cellSelection.Contains(key);
            bool active=selected && _cellAnchor==key;
            SetClass(cell,"cell-selected",selected);
            SetClass(cell,"cell-active",active);
        }
    }

    private static void SetClass(Control control,string name,bool enabled)
    {
        bool has=control.Classes.Contains(name);
        if(enabled&&!has)control.Classes.Add(name);
        else if(!enabled&&has)control.Classes.Remove(name);
    }

    private void UpdateSelectionUi()
    {
        ApplyCellSelectionVisuals();
        UpdateResultCount();
        UpdateSelectionActionStates();
        UpdateCellMenuState();
    }

    private void ResultSelectionChanged()
    {
        if(!_suppressGridSelection && _cellSelectionMode && _cellSelection.Count>0)
        {
            ClearCellSelectionMode();
        }
        UpdateResultCount();
        UpdateSelectionActionStates();
        UpdateCellMenuState();
    }

    private void GridPointerPressed(object? sender,PointerPressedEventArgs e)
    {
        var point=e.GetCurrentPoint(Results);
        if(!point.Properties.IsLeftButtonPressed)return;
        if(AncestorOrSelf<DataGridRowHeader>(e.Source) is not null)
        {
            ClearCellSelectionMode();
            UpdateSelectionUi();
            return;
        }
        if(AncestorOrSelf<DataGridColumnHeader>(e.Source) is not null)return;
        if(AncestorOrSelf<TextBox>(e.Source) is not null)return;
        var cell=CellOf(e.Source);
        if(cell is not {DataContext:ResultRow row,Tag:ResultTextColumn column})return;
        if(IsGridEditing() && !FlushGridEdits()){e.Handled=true;return;}
        e.Handled=true;
        bool shift=(e.KeyModifiers&KeyModifiers.Shift)!=0;
        bool ctrl=(e.KeyModifiers&(KeyModifiers.Control|KeyModifiers.Meta))!=0;
        if(e.ClickCount>=2 && !shift && !ctrl)
        {
            SelectSingleCell(row,column);
            BeginEditingCell(row,column);
            return;
        }
        if(ctrl)
        {
            ToggleCellSelection(row,column);
        }
        else if(shift && _cellAnchor is not null)
        {
            ExtendCellSelectionTo(row,column);
        }
        else
        {
            SelectSingleCell(row,column);
            _cellDragActive=true;
            _cellDragStart=(row.Row,column.ColumnIndex);
            e.Pointer.Capture(Results);
        }
        Results.Focus();
    }

    private void GridPointerMoved(object? sender,PointerEventArgs e)
    {
        if(!_cellDragActive)return;
        if(!e.GetCurrentPoint(Results).Properties.IsLeftButtonPressed)
        {
            _cellDragActive=false;
            return;
        }
        var cell=CellAtPoint(e.GetPosition(Results));
        if(cell is not {DataContext:ResultRow row,Tag:ResultTextColumn column})return;
        if(_cellFocus is {} focus && focus.Row==row.Row && focus.Column==column.ColumnIndex)return;
        var anchorRow=FindResultRow(_cellDragStart.Row);
        var anchorColumn=DisplayColumns().FirstOrDefault(c=>c.ColumnIndex==_cellDragStart.Column);
        if(anchorRow is null||anchorColumn is null)return;
        RebuildCellRange(anchorRow,anchorColumn,row,column);
        e.Handled=true;
    }

    private void GridPointerReleased(object? sender,PointerReleasedEventArgs e)
    {
        if(!_cellDragActive)return;
        _cellDragActive=false;
        e.Pointer.Capture(null);
    }

    private void GridContextRequested(object? sender,ContextRequestedEventArgs e)
    {
        var header=AncestorOrSelf<DataGridColumnHeader>(e.Source);
        if(header?.Content is not ResultColumnHeader headerContent)return;
        var column=Results.Columns.OfType<ResultTextColumn>().FirstOrDefault(c=>string.Equals(c.HeaderName,headerContent.Name,StringComparison.Ordinal));
        if(column is null)return;
        if(_vm.Busy || !FlushGridEdits())return;
        SelectColumnCells(column);
        e.Handled=true;
        var menu=Results.ContextMenu!;
        menu.PlacementMode=PlacementMode.Pointer;
        menu.Open(Results);
    }

    private void GridKeyDown(object? sender,KeyEventArgs e)
    {
        if(e.Handled)return;
        if(_vm.Busy)return;
        if(AncestorOrSelf<TextBox>(e.Source) is not null)
        {
            if(!IsGridEditing())return;
            if(e.Key==Key.Enter && e.KeyModifiers==KeyModifiers.None)
            {
                e.Handled=true;
                if(FlushGridEdits())MoveActiveCell(1,0,false);
                return;
            }
            if(e.Key==Key.Tab)
            {
                e.Handled=true;
                if(FlushGridEdits())MoveActiveCell(0,(e.KeyModifiers&KeyModifiers.Shift)!=0?-1:1,true);
                return;
            }
            if(e.Key==Key.Escape)
            {
                e.Handled=true;
                Results.CancelEdit(DataGridEditingUnit.Cell);
                Results.CancelEdit(DataGridEditingUnit.Row);
                UpdateSelectionUi();
            }
            return;
        }
        if(IsGridEditing())return;
        bool shift=(e.KeyModifiers&KeyModifiers.Shift)!=0;
        bool ctrl=(e.KeyModifiers&(KeyModifiers.Control|KeyModifiers.Meta))!=0;
        switch(e.Key)
        {
            case Key.Up: e.Handled=true;MoveActiveCell(-1,0,shift);break;
            case Key.Down: e.Handled=true;MoveActiveCell(1,0,shift);break;
            case Key.Left: e.Handled=true;MoveActiveCell(0,-1,shift);break;
            case Key.Right: e.Handled=true;MoveActiveCell(0,1,shift);break;
            case Key.Enter: e.Handled=true;MoveActiveCell(1,0,shift);break;
            case Key.Tab: e.Handled=true;MoveActiveCell(0,shift?-1:1,true);break;
            case Key.F2: e.Handled=true;break;
            case Key.Escape:
                if(_cellSelectionMode && _cellSelection.Count>0){e.Handled=true;ClearCellSelectionMode();UpdateSelectionUi();}
                break;
            case Key.A when ctrl:
                e.Handled=true;
                SelectCellRectangle(0,0,int.MaxValue,int.MaxValue);
                break;
            case Key.C when ctrl:
                if(_cellSelectionMode && _cellSelection.Count>0){e.Handled=true;_=CopySelectionAsync();}
                break;
            case Key.V when ctrl:
                if(!Results.IsReadOnly){e.Handled=true;_=PasteSelectionAsync();}
                break;
        }
    }

    private void GridTextInput(object? sender,TextInputEventArgs e)
    {
        if(e.Handled || _vm.Busy)return;
        if(string.IsNullOrEmpty(e.Text) || e.Text.Any(char.IsControl))return;
        if(IsGridEditing())return;
        if(!TryGetActiveCell(out var row,out var column))return;
        e.Handled=true;
        if(!CanEditCell(row,column,true))return;
        StartEditingCell(row,column,e.Text);
    }

    private void MoveActiveCell(int rowDelta,int columnDelta,bool extend)
    {
        if(_resultRows is null || _resultRows.Count==0)return;
        var columns=DisplayColumns();
        if(columns.Length==0)return;
        if(!TryGetActiveCell(out var row,out var column))
        {
            SelectSingleCell(_resultRows[0],columns[0]);
            return;
        }
        int rowIndex=_resultRows.IndexOf(row);
        int columnIndex=DisplayIndexOfColumn(column);
        if(rowIndex<0||columnIndex<0)return;
        int nextRow=rowIndex+rowDelta,nextColumn=columnIndex+columnDelta;
        if((rowDelta!=0||columnDelta!=0) && (TryWrapColumnMove(columnIndex,columnDelta,columns.Length) is {} wrapped))
        {
            nextRow=rowIndex+wrapped.RowDelta;nextColumn=wrapped.Column;
        }
        if(nextRow<0||nextRow>=_resultRows.Count)return;
        nextColumn=Math.Clamp(nextColumn,0,columns.Length-1);
        var targetRow=_resultRows[nextRow];var targetColumn=columns[nextColumn];
        if(extend && _cellAnchor is not null)
        {
            if(FindResultRow(_cellAnchor.Value.Row) is not {} anchorRow || DisplayColumns().FirstOrDefault(c=>c.ColumnIndex==_cellAnchor.Value.Column) is not {} anchorColumn)
            {
                RebuildCellRange(targetRow,targetColumn,targetRow,targetColumn);
            }
            else RebuildCellRange(anchorRow,anchorColumn,targetRow,targetColumn);
        }
        else
        {
            SelectSingleCell(targetRow,targetColumn);
        }
        Results.ScrollIntoView(targetRow,targetColumn);
    }

    private static (int RowDelta,int Column)? TryWrapColumnMove(int columnIndex,int columnDelta,int columnCount)
    {
        if(columnDelta==0)return null;
        if(columnDelta>0 && columnIndex+columnDelta>=columnCount)return (1,0);
        if(columnDelta<0 && columnIndex+columnDelta<0)return (-1,columnCount-1);
        return null;
    }
}
