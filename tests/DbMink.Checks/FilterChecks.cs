using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DbMink.Models;
using DbMink.Providers;
using DbMink.Services;
using DbMink.ViewModels;
using DbMink.Views;

namespace DbMink.Checks;
internal static class FilterChecks
{
    public static void CheckDialect(IDbProvider provider,DatabaseKind kind,Action<bool,string> check)
    {
        ColumnInfo[] columns=[new("order","int",false,true,"",""),new("客户","varchar(64)",true,false,"","")];
        string Sql(bool any,params FilterClause[] clauses)=>new TableFilter(clauses.Select((c,i)=>i==0||!any?c:c with{Join=FilterJoin.Or}).ToArray()).Build(provider,kind,columns);
        var id=provider.Quote("order");
        var name=provider.Quote("客户");
        var value="O'Brien; -- /* 你好";
        check(Sql(false,new("order",FilterOp.Between,"1","7"),new("客户",FilterOp.Equal,value))
            ==$"{id} BETWEEN 1 AND 7 AND {name} = {DataValues.String(value,kind)}",kind+" quotes identifiers and user text independently");
        check(Sql(true,new("order",FilterOp.In,"1, 2，3"),new("客户",FilterOp.IsNull))
            ==$"{id} IN (1, 2, 3) OR {name} IS NULL",kind+" list membership and null use OR");
        string pattern=kind==DatabaseKind.TDengine?@"%a\%\_%":"%a!%!_%";
        check(Sql(false,new FilterClause("客户",FilterOp.Contains,"a%_"))==$"{name} LIKE {DataValues.String(pattern,kind)}"+(kind==DatabaseKind.TDengine?"":" ESCAPE '!'"),
            kind+" contains escapes literal percent and underscore");
        check(Sql(false,new("客户",FilterOp.Empty),new("客户",FilterOp.IsNotNull))==$"{name} = '' AND {name} IS NOT NULL",
            kind+" empty strings remain distinct from SQL NULL");
        foreach(var invalid in new[]{new FilterClause("missing",FilterOp.IsNull),new("order",FilterOp.Equal,"1 OR 1=1"),new("order",FilterOp.Between,"2"),new("order",FilterOp.In,"1,,2")}){
            bool rejected=false;
            try{Sql(false,invalid);}catch(Exception ex) when(ex is ArgumentException or FormatException){rejected=true;}
            check(rejected,kind+" refuses invalid condition "+invalid.Operation);
        }
    }

    public static void RunUi(MainWindow window,MainViewModel vm,QueryTab other,Action<bool,string> check,Action<string> click,Action pump)
    {
        var tab=vm.Tab!;
        var panel=window.FindControl<StackPanel>("FilterRows")!;
        FilterRow Row(int i)=>(FilterRow)panel.Children[i];
        ComboBox Field(int i)=>Row(i).FindControl<ComboBox>("FilterField")!;
        ComboBox Op(int i)=>Row(i).FindControl<ComboBox>("FilterOperator")!;
        TextBox Value(int i)=>Row(i).FindControl<TextBox>("FilterValue")!;
        TextBox End(int i)=>Row(i).FindControl<TextBox>("FilterEnd")!;
        void Choose(int i,string label)=>Op(i).SelectedItem=Op(i).Items.Cast<object>().Single(o=>o.ToString()==label);
        var raw=window.FindControl<TextBox>("WhereFilter")!;
        var filterEditor=window.FindControl<Grid>("FilterEditor")!;
        check(!filterEditor.IsVisible && window.FindControl<Border>("PaginationBar")!.IsVisible,"filter panel starts collapsed above the grid while pagination stays visible below");
        check(!raw.IsVisible && Field(0).ItemCount==4 && Field(0).SelectedIndex==-1,"table opens with a field picker populated from its metadata");
        click("FilterTableButton");
        window.UpdateLayout();
        var barTop=window.FindControl<Grid>("BrowseBar")!.TranslatePoint(new Avalonia.Point(0,0),window)!.Value.Y;
        var gridTop=window.FindControl<DataGrid>("Results")!.TranslatePoint(new Avalonia.Point(0,0),window)!.Value.Y;
        check(filterEditor.IsVisible && barTop<gridTop,"toolbar expands the table filter bar above the result grid");
        check(Field(0).IsKeyboardFocusWithin,"toolbar focuses the field picker");
        Field(0).SelectedItem="name";
        Choose(0,"包含");Value(0).Text="row";
        click("AddFilterButton");
        Field(1).SelectedItem="id";
        Choose(1,"介于");Value(1).Text="0";End(1).Text="49";pump();
        check(Row(1).FindControl<ComboBox>("JoinSelector")!.IsVisible && !Row(0).FindControl<ComboBox>("JoinSelector")!.IsVisible
                && End(1).IsVisible && !Op(1).Items.Cast<object>().Any(o=>o.ToString()=="包含"),
            "multiple rows show the per-row conjunction and a numeric range uses two inputs");
        End(1).Focus();window.KeyPress(Key.Enter,RawInputModifiers.None,PhysicalKey.None,null);pump();
        check(tab.Filter=="\"name\" LIKE E'%row%' ESCAPE '!' AND \"id\" BETWEEN 0 AND 49" && tab.Sql.Contains(" WHERE "+tab.Filter+" ORDER BY ") && tab.Page==0,
            "Enter applies all conditions on the server before sorting and pagination");
        if(Environment.GetEnvironmentVariable("DBMINK_FILTER_PREVIEW") is {Length:>0} path){
            window.UpdateLayout();AvaloniaHeadlessPlatform.ForceRenderTimerTick();pump();
            using var frame=window.CaptureRenderedFrame();frame!.Save(path);
        }
        var workspace=window.FindControl<Grid>("WorkspaceGrid")!;
        var sidebar=workspace.ColumnDefinitions[0];
        var originalSide=sidebar.Width;
        var originalWidth=window.Width;
        window.Width=window.MinWidth;sidebar.Width=new GridLength(500);
        pump();window.UpdateLayout();AvaloniaHeadlessPlatform.ForceRenderTimerTick();pump();
        if(Environment.GetEnvironmentVariable("DBMINK_FILTER_COMPACT") is {Length:>0} compact){
            using var frame=window.CaptureRenderedFrame();frame!.Save(compact);
        }
        check(Value(1).Bounds.Width>=55 && End(1).Bounds.Width>=55 && Field(1).Bounds.Width>=85 && Row(1).FindControl<ComboBox>("JoinSelector")!.Bounds.Width>=40,
            "range filter stays usable alongside pagination in compact mode");
        sidebar.Width=originalSide;window.Width=originalWidth;pump();
        Row(1).FindControl<ComboBox>("JoinSelector")!.SelectedIndex=1;
        Choose(1,"IS NULL");
        Value(0).Text="O'Brien;--";
        click("ApplyFilterButton");
        check(!Value(1).IsVisible && !End(1).IsVisible && tab.Filter=="\"name\" LIKE E'%O''Brien;--%' ESCAPE '!' OR \"id\" IS NULL",
            "null test ignores previous values and generated text containing separators stays literal");
        var applied=tab.Filter;
        Value(0).Text="draft";
        click("NextPageButton");
        check(tab.Page==1 && tab.Filter==applied && Value(0).Text=="draft","page change reuses the applied filter without destroying the draft");
        vm.Tab=other;pump();vm.Tab=tab;pump();
        check(panel.Children.Count==2 && Value(0).Text=="draft" && Row(1).FindControl<ComboBox>("JoinSelector")!.SelectedIndex==1 && !Value(1).IsVisible,
            "switching tabs restores unapplied filter rows and their operators");
        var previous=tab.Result;
        Choose(1,"介于");End(1).Text="";
        click("ApplyFilterButton");
        check(tab.Result==previous && tab.Filter==applied && tab.Page==1 && End(1).Text=="" && vm.Status.Contains("筛选值"),
            "invalid range keeps the last result and allows correction");
        Row(1).FindControl<Button>("RemoveCondition")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));pump();
        check(panel.Children.Count==1 && !Row(0).FindControl<ComboBox>("JoinSelector")!.IsVisible,"removing a condition returns to a single-row filter");
        click("FilterModeButton");
        check(raw.IsVisible && raw.Text=="\"name\" LIKE E'%draft%' ESCAPE '!'","SQL mode previews the current structured conditions");
        raw.Text="tenant = 3";click("ApplyFilterButton");
        check(tab.Filter=="tenant = 3" && tab.AppliedFilter is null && tab.Page==0,"manual predicate is applied separately");
        raw.Text="tenant = 3; SELECT 2";click("ApplyFilterButton");
        check(tab.Filter=="tenant = 3" && vm.Status.Contains("单个 WHERE"),"manual mode retains the single predicate guard");
        raw.Focus();window.KeyPress(Key.Escape,RawInputModifiers.None,PhysicalKey.None,null);pump();
        check(tab.Filter=="" && !raw.IsVisible && Field(0).SelectedIndex==-1 && tab.AppliedFilter is null,"escape clears filtering and resets the picker");
        click("FilterTableButton");window.UpdateLayout();pump();
        check(!filterEditor.IsVisible && window.FindControl<Grid>("BrowseBar")!.Bounds.Height<1 && window.FindControl<Border>("PaginationBar")!.IsVisible && window.FindControl<TextBlock>("ToolbarFilterSummary")!.IsVisible,
            "toolbar filter button collapses filter to zero height while keeping summary in toolbar and pagination below");
        if(Environment.GetEnvironmentVariable("DBMINK_FILTER_COLLAPSED_PREVIEW") is {Length:>0} collapsedPath){
            window.UpdateLayout();AvaloniaHeadlessPlatform.ForceRenderTimerTick();pump();
            using var frame=window.CaptureRenderedFrame();frame!.Save(collapsedPath);
        }
        click("FilterTableButton");window.UpdateLayout();pump();
        check(filterEditor.IsVisible && window.FindControl<Button>("FilterTableButton")!.Classes.Contains("active"),"single toolbar filter button expands panel and shows active state");
        click("FilterTableButton");window.UpdateLayout();pump();
    }
}
