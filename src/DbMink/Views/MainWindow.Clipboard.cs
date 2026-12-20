using System.Data;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.VisualTree;
using DbMink.Models;
using DbMink.Providers;
using DbMink.Services;

namespace DbMink.Views;

public sealed partial class MainWindow
{
    private void ResultPointerPressed(object? sender,PointerPressedEventArgs e)
    {
        if(!e.GetCurrentPoint(Results).Properties.IsRightButtonPressed || e.Source is not Control source)return;
        var cell=source as DataGridCell??source.FindAncestorOfType<DataGridCell>();
        if(cell is not {DataContext:ResultRow row,Tag:ResultTextColumn column})return;
        if(!FlushGridEdits()){e.Handled=true;return;}
        var key=(row.Row,column.ColumnIndex);
        if(_cellSelectionMode && _cellSelection.Contains(key))
        {
            // Keep the multi-cell selection; only move the active target to the clicked cell.
            SetGridCurrent(row,column);
            UpdateSelectionUi();
            return;
        }
        SelectSingleCell(row,column);
        UpdateSelectionUi();
    }

    private ResultRow[] SelectedRows()
    {
        if(_cellSelectionMode && _cellSelection.Count>0)
        {
            var selectedRows=_cellSelection.Select(c=>c.Row).ToHashSet();
            return _resultRows?.Where(r=>selectedRows.Contains(r.Row)).ToArray()??[];
        }
        var selected=Results.SelectedItems.OfType<ResultRow>().ToHashSet();
        return _resultRows?.Where(selected.Contains).ToArray()??[];
    }

    private async void CopyRow(object? sender,RoutedEventArgs e)=>await CopyRowsAsync();
    private async void CopyWithHeaders(object? sender,RoutedEventArgs e)=>await CopyRowsAsync(headers:true);
    private async void CopyRowAsInsert(object? sender,RoutedEventArgs e)=>await CopyRowsAsync(update:false);
    private async void CopyRowAsUpdate(object? sender,RoutedEventArgs e)=>await CopyRowsAsync(update:true);

    private async Task CopyRowsAsync(bool headers=false,bool? update=null)
    {
        if(_vm.Busy || !FlushGridEdits() || Clipboard is not {} clipboard || _vm.Tab is not {Result:{} result} tab)return;
        var rows=SelectedRows();
        if(rows.Length==0)return;
        await _vm.Guard(async ct=>{
            await using var provider=update.HasValue?DbProviderFactory.Create(tab.Connection??new()):null;
            var lines=new List<string>();
            if(headers)lines.Add(string.Join("\t",result.Columns.Select(Tsv)));
            bool previewOnly=false;
            var reason="连接已关闭。";
            await using var reader=tab.Connection is {} connection && _vm.IsClosed(connection)
                ? null : LargeValueReader.Create(tab,result,out reason);
            foreach(var row in rows){
                ct.ThrowIfCancellationRequested();
                int index=row.Row.Table.Rows.IndexOf(row.Row);
                // Binary cells are shortened for display. Read the original typed values by row identity.
                var original=row.Row.RowState!=DataRowState.Added && index>=0 && index<result.Rows.Count ? result.Rows[index] : null;
                var values=row.Row.ItemArray;
                if(original is not null){
                    for(int i=0;i<values.Length;i++)
                        if(original[i] is Array || tab.PreviewColumns?.Contains(i)==true)values[i]=original[i];
                    if(tab.PreviewColumns is {Count:>0} && (reader is null || !reader.IsComplete(original))){
                        try{
                            if(reader is null)throw new InvalidOperationException(reason);
                            var full=await reader.ReadAsync(original,ct);
                            for(int i=0;i<reader.ResultIndexes.Count;i++)values[reader.ResultIndexes[i]]=full[i];
                        }catch(Exception ex) when(ex is not OperationCanceledException){
                            if(update.HasValue)throw new InvalidOperationException("无法读取完整字段，未复制 SQL。"+ex.Message);
                            previewOnly=true;
                        }
                    }
                }
                lines.Add(update is {} isUpdate ? RowSql.Create(provider!,tab,values,original,isUpdate)
                    : string.Join("\t",values.Select(v=>Tsv(CopyText(v)))));
            }
            ct.ThrowIfCancellationRequested();
            await clipboard.SetTextAsync(string.Join(Environment.NewLine,lines));
            _vm.Log($"已复制 {rows.Length} 行"+(previewOnly?"，部分大字段仅有预览内容。":"。"),previewOnly?"Warn":"Info");
        });
    }

    private static string Tsv(string text)=>text.IndexOfAny(['\t','\r','\n','"'])<0
        ? text : "\""+text.Replace("\"","\"\"")+"\"";
}
