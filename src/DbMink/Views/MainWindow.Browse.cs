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
        _sortAscending=_sortMember!=e.Column.SortMemberPath || !_sortAscending;
        _sortMember=e.Column.SortMemberPath;
        _resultData.DefaultView.Sort=_sortMember+(_sortAscending?" ASC":" DESC");
        UpdateSortHeaders(result);
    }
    private void UpdateSortHeaders(QueryResult result)
    {
        var sort=_vm.Tab?.Sort;
        for(int i=0;i<Results.Columns.Count;i++){
            var name=result.Columns[i];
            bool sorted=sort is null ? Results.Columns[i].SortMemberPath==_sortMember : sort.Column==name;
            bool ascending=sort is null ? _sortAscending : !sort.Descending;
            Results.Columns[i].Header=name+(sorted?(ascending?" ↑":" ↓"):"");
        }
    }
}
