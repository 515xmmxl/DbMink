using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DbMink.Models;

namespace DbMink.Views;

public sealed partial class MainWindow
{
    private bool _syncingPage;

    private void SyncPageControls()
    {
        var tab=_vm.Tab;
        BrowseBar.IsVisible=tab?.IsTableTab==true;
        PaginationControls.IsVisible=BrowseBar.IsVisible;
        SyncTableFilter(tab);
        if(tab?.Table is null)return;
        _syncingPage=true;
        try{
            PageLabel.Text=$"第 {tab.Page+1} 页";
            PageSize.SelectedIndex=tab.PageSize switch{20=>0,50=>1,500=>3,_=>2};
            if(ReferenceEquals(tab,_displayedTab) && SqlEditor.Text!=tab.Sql)LoadEditor(tab);
        }finally{_syncingPage=false;}
    }

    private async void RefreshPage(object? sender,RoutedEventArgs e)=>await RefreshCurrent();
    private async void RefreshResultMenuClick(object? sender,RoutedEventArgs e)=>await RefreshCurrent();
    private async void FirstPage(object? sender,RoutedEventArgs e)=>await Browse(0,_vm.Tab?.Filter);
    private async void PreviousPage(object? sender,RoutedEventArgs e)
    {
        if(_vm.Busy){_vm.Log("已有任务运行，请等待或终止当前任务。");return;}
        if(PreviousPageButton.IsEnabled)await Browse(Math.Max(0,(_vm.Tab?.Page??0)-1),_vm.Tab?.Filter);
    }
    private async void NextPage(object? sender,RoutedEventArgs e)
    {
        if(_vm.Busy){_vm.Log("已有任务运行，请等待或终止当前任务。");return;}
        if(NextPageButton.IsEnabled)await Browse((_vm.Tab?.Page??0)+1,_vm.Tab?.Filter);
    }
    private async void ChangePageSize(object? sender,SelectionChangedEventArgs e)
    {
        if(_syncingPage || _vm.Tab is not {IsTableTab:true} tab || Size==tab.PageSize)return;
        await Browse(0,tab.Filter);
    }
    private async Task Browse(int page,string? filter=null)
    {
        var tab=_vm.Tab;
        if(FlushGridEdits())await _vm.BrowseAsync(filter??tab?.Filter??"",page,Size);
        if(ReferenceEquals(tab,_vm.Tab))SyncPageControls();
    }

    private async void SortResults(object? sender,DataGridColumnEventArgs e)
    {
        e.Handled=true;
        if(!FlushGridEdits() || _resultData is null || _vm.Tab?.Result is not {} result)return;
        if(_vm.Tab.IsTableTab){
            int index=Results.Columns.IndexOf(e.Column);
            if(index<0 || index>=result.Columns.Count)return;
            var name=result.Columns[index];
            var current=_vm.Tab.Sort;
            BrowseSort? sort=current?.Column!=name ? new(name,false) : current.Descending ? null : new(name,true);
            await _vm.SortTableAsync(sort);
            return;
        }
        if(e.Column is not ResultTextColumn column)return;
        // 查询结果依次切换升序、降序和还原（恢复 SQL 返回顺序）
        if(_sortMember!=column.SortMemberPath)ApplyLocalSort(column,true);
        else if(_sortAscending)ApplyLocalSort(column,false);
        else ApplyLocalSort(column,null);
    }
    private void ApplyLocalSort(ResultTextColumn column,bool? ascending)
    {
        if(_resultData is null)return;
        if(ascending is {} asc){
            _sortMember=column.SortMemberPath;
            _sortAscending=asc;
            _resultData.DefaultView.Sort=_sortMember+(asc?" ASC":" DESC");
        }else{
            _sortMember=null;
            _sortAscending=true;
            _resultData.DefaultView.Sort="";
        }
        if(_vm.Tab?.Result is {} result)UpdateSortHeaders(result);
    }
    private async void SortMenuAscending(object? sender,RoutedEventArgs e)=>await SortByTargetColumn(true,preferActive:false);
    private async void SortMenuDescending(object? sender,RoutedEventArgs e)=>await SortByTargetColumn(false,preferActive:false);
    private async void SortMenuReset(object? sender,RoutedEventArgs e)=>await SortByTargetColumn(null,preferActive:false);
    private async void SortColumnAscending(object? sender,RoutedEventArgs e)=>await SortByTargetColumn(true,preferActive:true);
    private async void SortColumnDescending(object? sender,RoutedEventArgs e)=>await SortByTargetColumn(false,preferActive:true);
    private async void SortColumnReset(object? sender,RoutedEventArgs e)=>await SortByTargetColumn(null,preferActive:true);
    private async Task SortByTargetColumn(bool? ascending,bool preferActive)
    {
        if(_vm.Busy || !FlushGridEdits() || _vm.Tab is not {Result:{ } result} tab)return;
        var column=SortTargetColumn(preferActive);
        if(column is null || column.ColumnIndex<0 || column.ColumnIndex>=result.Columns.Count)return;
        if(tab.IsTableTab){
            BrowseSort? sort=ascending is null ? null : new(result.Columns[column.ColumnIndex],!ascending.Value);
            await _vm.SortTableAsync(sort);
            return;
        }
        ApplyLocalSort(column,ascending);
    }
    private ResultTextColumn? SortedColumn()
    {
        if(_vm.Tab?.IsTableTab==true){
            if(_vm.Tab.Sort is not {} sort || _vm.Tab.Result is not {} result)return null;
            for(int i=0;i<result.Columns.Count;i++)
                if(result.Columns[i]==sort.Column)return Results.Columns.OfType<ResultTextColumn>().FirstOrDefault(c=>c.ColumnIndex==i);
            return null;
        }
        return _sortMember is null ? null : Results.Columns.OfType<ResultTextColumn>().FirstOrDefault(c=>c.SortMemberPath==_sortMember);
    }
    private ResultTextColumn? SortTargetColumn(bool preferActive)
    {
        if(preferActive && TryGetActiveCell(out _,out var active))return active;
        return SortedColumn()
            ?? (TryGetActiveCell(out _,out var activeCell) ? activeCell : null)
            ?? Results.CurrentColumn as ResultTextColumn
            ?? DisplayColumns().FirstOrDefault();
    }
    private void UpdateSortMenuState()
    {
        if(SortMenuButton is null || SortStateLabel is null)return;
        bool table=_vm.Tab?.IsTableTab==true;
        bool hasSort=table ? _vm.Tab!.Sort is not null : _sortMember is not null;
        bool? ascending=table ? (_vm.Tab!.Sort is {} sort ? !sort.Descending : null) : (hasSort ? _sortAscending : null);
        var target=SortTargetColumn(preferActive:false);
        var result=_vm.Tab?.Result;
        string? name=target is not null && result is not null && target.ColumnIndex>=0 && target.ColumnIndex<result.Columns.Count
            ? result.Columns[target.ColumnIndex] : null;
        bool canSort=!_vm.Busy && _resultData is not null && name is not null && Results.Columns.Count>0;
        SortMenuButton.IsEnabled=canSort;
        SortStateLabel.Text=hasSort && name is not null && ascending is {} asc ? $"{name} {(asc ? "↑" : "↓")}" : "排序";
        SortFlyoutAscMenu.Header=name is null ? "升序" : $"升序（{name}）";
        SortFlyoutDescMenu.Header=name is null ? "降序" : $"降序（{name}）";
        SortFlyoutAscMenu.IsEnabled=SortFlyoutDescMenu.IsEnabled=canSort;
        SortFlyoutResetMenu.IsEnabled=canSort && hasSort;
        SortFlyoutResetMenu.Header=table ? "恢复默认排序（主键）" : "还原排序";
        ToolTip.SetTip(SortMenuButton,name is null ? "排序" : hasSort && ascending is {} dir
            ? $"当前按 {name} {(dir ? "升序" : "降序")} 排序；可改方向或还原"
            : $"按当前列 {name} 排序；也可直接点击表头切换");
    }
    private void UpdateSortHeaders(QueryResult result)
    {
        var sort=_vm.Tab?.Sort;
        for(int i=0;i<Results.Columns.Count;i++){
            var existing=Results.Columns[i].Header as ResultColumnHeader;
            var name=existing?.Name??result.Columns[i];
            var type=existing?.Type??"";
            bool sorted=sort is null ? Results.Columns[i].SortMemberPath==_sortMember : sort.Column==name;
            bool ascending=sort is null ? _sortAscending : !sort.Descending;
            Results.Columns[i].Header=new ResultColumnHeader(name,type,sorted,ascending);
        }
        UpdateSortMenuState();
    }
}
