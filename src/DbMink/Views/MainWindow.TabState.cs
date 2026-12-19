using System.Runtime.CompilerServices;
using Avalonia.Controls;
using AvaloniaEdit.Document;
using DbMink.Models;

namespace DbMink.Views;

public sealed partial class MainWindow
{
    private sealed record EditorState(TextDocument Document,int Start,int Length,int Caret,double Horizontal,double Vertical);
    private sealed record GridState(string Search,string Filter,string? SortMember,bool Ascending,int Row,int Column);
    private readonly ConditionalWeakTable<QueryTab,EditorState> _editors=new();
    private readonly ConditionalWeakTable<QueryResult,GridState> _grids=new();
    private readonly ConditionalWeakTable<QueryTab,Dictionary<string,DataGridLength>> _widths=new();
    private QueryResult? _shownResult;
    private QueryTab? _gridOwner;

    private void CaptureTabState()
    {
        if(_displayedTab is not {} tab)return;
        _editors.AddOrUpdate(tab,new(SqlEditor.Document,SqlEditor.SelectionStart,SqlEditor.SelectionLength,
            SqlEditor.CaretOffset,SqlEditor.HorizontalOffset,SqlEditor.VerticalOffset));
    }

    private void LoadEditor(QueryTab? tab)
    {
        _loading=true;
        try{
            if(tab is not null && _editors.TryGetValue(tab,out var state) && state.Document.Text==tab.Sql){
                SqlEditor.Document=state.Document;
                SqlEditor.Select(state.Start,state.Length);
                SqlEditor.CaretOffset=state.Caret;
                SqlEditor.ScrollToHorizontalOffset(state.Horizontal);
                SqlEditor.ScrollToVerticalOffset(state.Vertical);
            }else{
                SqlEditor.Document=new TextDocument(tab?.Sql??"");
                SqlEditor.CaretOffset=0;
                SqlEditor.ScrollToHome();
            }
        }finally{_loading=false;}
    }

    private void CaptureGridState()
    {
        if(_shownResult is not {} result || _gridOwner is not {} tab)return;
        _grids.AddOrUpdate(result,new(ResultSearch.Text??"",_resultFilter,_sortMember,_sortAscending,
            Results.SelectedIndex,Results.CurrentColumn is {} column?Results.Columns.IndexOf(column):-1));
        var widths=_widths.GetOrCreateValue(tab);
        widths.Clear();
        for(int i=0;i<Results.Columns.Count && i<result.Columns.Count;i++)
            widths[result.Columns[i]]=Results.Columns[i].Width;
    }

    private void RestoreGridState(QueryResult result)
    {
        if(_resultData is null)return;
        if(_gridOwner is {} tab && _widths.TryGetValue(tab,out var widths)){
            for(int i=0;i<Results.Columns.Count;i++)
                if(widths.TryGetValue(result.Columns[i],out var width))Results.Columns[i].Width=width;
        }
        if(!_grids.TryGetValue(result,out var state))return;
        _sortAscending=state.Ascending;
        _sortMember=state.SortMember;
        if(_sortMember is not null)_resultData.DefaultView.Sort=_sortMember+(_sortAscending?" ASC":" DESC");
        _loadingSearch=true;
        ResultSearch.Text=state.Search;
        _loadingSearch=false;
        ApplyResultFilter(state.Filter);
        if(state.Row>=0 && state.Row<_resultRows!.Count){
            Results.SelectedIndex=state.Row;
            if(state.Column>=0 && state.Column<Results.Columns.Count)Results.CurrentColumn=Results.Columns[state.Column];
            Results.ScrollIntoView(Results.SelectedItem,Results.CurrentColumn);
        }
    }
}
