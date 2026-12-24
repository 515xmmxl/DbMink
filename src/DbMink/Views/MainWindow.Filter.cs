using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using DbMink.Models;
using DbMink.Providers;
using DbMink.Services;

namespace DbMink.Views;

public sealed partial class MainWindow
{
    private sealed record FilterDraft(TableFilter Conditions,bool SqlMode,string Sql,string? LastGenerated);
    private readonly ConditionalWeakTable<QueryTab,FilterDraft> _filterDrafts=new();
    private QueryTab? _filterOwner;
    private ResultRow? _filterSource;
    private bool _loadingFilter;
    private string? _lastGenerated;
    private bool _filterExpanded;

    private void ToggleFilterFromToolbar(object? sender,RoutedEventArgs e)
    {
        if(_vm.Tab?.IsTableTab!=true)return;
        if(_filterExpanded)SetFilterExpanded(false);
        else FocusWhereFilter();
    }
    private void SetFilterExpanded(bool expanded)
    {
        _filterExpanded=expanded;
        FilterEditor.IsVisible=expanded;
        FilterTableButton.Classes.Set("active",expanded);
        ToolTip.SetTip(FilterTableButton,ShortcutTip(expanded?"收起整表筛选":"展开 / 收起整表筛选","data.filter"));
        UpdateFilterSummary();
    }
    private TableFilter ReadConditions()=>new(FilterLogic.SelectedIndex==1,FilterRows.Children.OfType<FilterRow>().Select(r=>r.Clause).ToArray());

    private void SyncTableFilter(QueryTab? tab)
    {
        if(tab?.Table is null)tab=null;
        if(tab is null)AddCellFilterMenu.IsVisible=false;
        if(ReferenceEquals(tab,_filterOwner)){
            if(tab is not null)UpdateFilterSummary();
            return;
        }
        // Page, sort and refresh use only the applied predicate. Keep unfinished input per tab.
        if(_filterOwner is {IsTableTab:true} old)
            _filterDrafts.AddOrUpdate(old,new(ReadConditions(),WhereFilter.IsVisible,WhereFilter.Text??"",_lastGenerated));
        _filterOwner=tab;
        if(tab is null){FilterRows.Children.Clear();return;}
        _filterDrafts.TryGetValue(tab,out var draft);
        LoadFilterDraft(tab,draft);
    }
    private void LoadFilterDraft(QueryTab tab,FilterDraft? draft)
    {
        _loadingFilter=true;
        try{
            FilterRows.Children.Clear();
            var conditions=draft?.Conditions??tab.AppliedFilter;
            FilterLogic.SelectedIndex=conditions?.MatchAny==true?1:0;
            if(conditions is {Clauses.Count:>0}){
                foreach(var clause in conditions.Clauses)CreateFilterRow(clause);
            }else if(tab.TableColumns is {Count:>0})CreateFilterRow();
            _lastGenerated=draft?.LastGenerated;
            WhereFilter.Text=draft?.Sql??(tab.AppliedFilter is null?tab.Filter:"");
            SetSqlMode(FilterRows.Children.Count==0 || (draft?.SqlMode??(tab.AppliedFilter is null && tab.Filter.Length>0)));
        }finally{_loadingFilter=false;}
        UpdateFilterSummary();
    }
    private FilterRow CreateFilterRow(FilterClause? clause=null)
    {
        var row=new FilterRow();
        row.Configure(_filterOwner!.TableColumns!,_filterOwner.Connection!.Kind,clause);
        row.Changed+=UpdateFilterSummary;
        row.Remove+=RemoveCondition;
        FilterRows.Children.Add(row);
        return row;
    }
    private void AddCondition(object? sender,RoutedEventArgs e)
    {
        ShowNewCondition(CreateFilterRow());
    }
    private void AddCellCondition(object? sender,RoutedEventArgs e)
    {
        if(_vm.Busy || !FlushGridEdits() || _filterOwner is not {Result:{} result,TableColumns:{} columns} tab
            || Results.CurrentColumn is not ResultTextColumn column || (_filterSource??Results.SelectedItem) is not ResultRow selected)return;
        int i=column.ColumnIndex;
        if(i>=result.Columns.Count || !columns.Any(c=>c.Name==result.Columns[i]))return;
        var value=selected[i];
        if(PreviewedRawValue(tab,selected,i) is Array || (tab.PreviewColumns?.Contains(i)==true && value is string {Length:>=LargeColumns.PreviewLength})){
            _vm.Log("无法直接按数组或截断的预览值筛选，请手动填写条件。","Warn");
            return;
        }
        var operation=value switch{null or DBNull=>FilterOp.IsNull,""=>FilterOp.Empty,_=>FilterOp.Equal};
        var text=value switch{
            null or DBNull=>"",
            DateTime d=>d.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF",System.Globalization.CultureInfo.InvariantCulture),
            DateTimeOffset d=>d.ToString("O",System.Globalization.CultureInfo.InvariantCulture),
            DateOnly d=>d.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture),
            _=>Convert.ToString(value,System.Globalization.CultureInfo.InvariantCulture)??""
        };
        if(FilterRows.Children.LastOrDefault() is FilterRow {Clause:{Column:"",Value:"",End:""}} blank)
            FilterRows.Children.Remove(blank);
        SetFilterExpanded(true);
        ShowNewCondition(CreateFilterRow(new(result.Columns[i],operation,text)));
    }
    private void ShowNewCondition(FilterRow row)
    {
        UpdateFilterSummary();
        ConditionScroll.UpdateLayout();
        ConditionScroll.ScrollToEnd();
        row.FocusInput();
    }
    private void RemoveCondition(FilterRow row)
    {
        if(FilterRows.Children.Count<=1)return;
        FilterRows.Children.Remove(row);
        UpdateFilterSummary();
    }
    private void FilterLogicChanged(object? sender,SelectionChangedEventArgs e)=>UpdateFilterSummary();
    private void SetSqlMode(bool sql)
    {
        WhereFilter.IsVisible=sql;
        ConditionScroll.IsVisible=AddFilterButton.IsVisible=AddCellFilterMenu.IsVisible=!sql;
        FilterModeButton.IsVisible=FilterRows.Children.Count>0;
        FilterModeButton.Content=sql?"切回条件":"SQL";
        UpdateFilterSummary();
    }
    private async void SwitchFilterMode(object? sender,RoutedEventArgs e)
    {
        if(_filterOwner is not {Connection:{} profile,TableColumns:{} columns})return;
        if(!WhereFilter.IsVisible && (string.IsNullOrEmpty(WhereFilter.Text) || WhereFilter.Text==_lastGenerated)){
            await using var provider=DbProviderFactory.CreateDirect(profile);
            try{_lastGenerated=ReadConditions().Build(provider,profile.Kind,columns);}
            catch(ArgumentException){_lastGenerated=null;}
            catch(FormatException){_lastGenerated=null;}
            WhereFilter.Text=_lastGenerated??"";
        }
        SetSqlMode(!WhereFilter.IsVisible);
        FocusWhereFilter();
    }
    private void UpdateFilterSummary()
    {
        if(_loadingFilter||FilterLogic is null||FilterRows is null||FilterSummary is null||ToolbarFilterSummary is null)return;
        ToolbarFilterSummary.IsVisible=!_filterExpanded&&_filterOwner is not null&&!ConnectionBar.Classes.Contains("toolbarNarrow");
        if(_filterOwner is {} summaryTab)
        {
            bool hasFilter=summaryTab.AppliedFilter is {Clauses.Count:>0}||summaryTab.Filter.Length>0;
            FilterTableButton.Classes.Set("active",_filterExpanded||hasFilter);
            ToolbarFilterSummary.Text=summaryTab.AppliedFilter is {Clauses.Count:>0} f?$"{f.Clauses.Count} 条条件":summaryTab.Filter.Length>0?"SQL 条件":"";
            ToolbarFilterSummary.Classes.Set("filtered",hasFilter);
            ToolTip.SetTip(ToolbarFilterSummary,summaryTab.Filter.Length>0?$"当前整表筛选（{summaryTab.Filter}）":"当前未启用整表筛选");
        }
        if(_filterOwner is not {} tab)return;
        bool many=FilterRows.Children.Count>1;
        FilterLogic.IsVisible=many && !WhereFilter.IsVisible;
        foreach(var row in FilterRows.Children.OfType<FilterRow>())row.ShowRemove(many);
        var conditions=ReadConditions();
        bool changed=WhereFilter.IsVisible ? (WhereFilter.Text??"").Trim()!=tab.Filter
            : tab.AppliedFilter is {} applied ? !applied.Clauses.SequenceEqual(conditions.Clauses) || (many && applied.MatchAny!=conditions.MatchAny)
            : tab.Filter.Length>0 || many || conditions.Clauses.Any(c=>c.Column.Length>0 || c.Value.Length>0);
        var status=tab.AppliedFilter is {} filter?$"已应用 {filter.Clauses.Count} 条条件":tab.Filter.Length>0?"已应用 SQL 条件":"未筛选";
        FilterSummary.Classes.Remove("error");
        FilterSummary.Text=changed?"待应用 · "+status:status;
        ToolTip.SetTip(FilterSummary,tab.Filter.Length>0?tab.Filter:"应用后在数据库中筛选整张表");
    }
    private async void FilterKeyDown(object? sender,KeyEventArgs e)
    {
        if(e.Key==Key.Escape){e.Handled=true;await ApplyTableFilter(true);}
        else if(e.Key==Key.Enter && e.Source is TextBox){e.Handled=true;await ApplyTableFilter(false);}
    }
    private async void ApplyFilter(object? sender,RoutedEventArgs e)=>await ApplyTableFilter(false);
    private async void ClearFilter(object? sender,RoutedEventArgs e)=>await ApplyTableFilter(true);
    private async Task ApplyTableFilter(bool clear)
    {
        if(_vm.Busy || _vm.Tab is not {IsTableTab:true} tab || !FlushGridEdits())return;
        if(clear && tab.Filter.Length==0){LoadFilterDraft(tab,null);return;}
        var previous=tab.Result;
        if(clear || WhereFilter.IsVisible)await _vm.BrowseAsync(clear?"":WhereFilter.Text?.Trim()??"",0,Size);
        else await _vm.ApplyTableFilterAsync(ReadConditions());
        if(tab!=_vm.Tab)return;
        if(ReferenceEquals(previous,tab.Result)){
            FilterSummary.Text=_vm.Status;
            FilterSummary.Classes.Add("error");
            ToolTip.SetTip(FilterSummary,_vm.Status);
            return;
        }
        if(clear)LoadFilterDraft(tab,null);
        else UpdateFilterSummary();
    }
}
