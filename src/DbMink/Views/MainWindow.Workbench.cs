using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using DbMink.Models;
using DbMink.Services;

namespace DbMink.Views;

public sealed partial class MainWindow
{
    private void InitWorkbench()
    {
        TableCatalogGrid.SelectionChanged+=(_,_)=>UpdateMenuState();
        _vm.Tabs.CollectionChanged+=(_,_)=>UpdateMenuState();
        SqlEditor.TextChanged+=(_,_)=>UpdateMenuState();
        WhereFilter.TextChanging+=(_,_)=>UpdateFilterSummary();
        WorkspaceGrid.ColumnDefinitions[0].MaxWidth=500;
        EditorWorkspaceGrid.SizeChanged+=(_,e)=>
        {
            EditorWorkspaceGrid.Classes.Set("compact",e.NewSize.Width<680);
            ApplyConnectionBarDensity(e.NewSize.Width);
        };
        _vm.Nodes.CollectionChanged+=(_,_)=>{if(ObjectSearchPanel.IsVisible)UpdateObjectMatches();};
        _vm.PropertyChanged+=(_,e)=>{
            if(e.PropertyName==nameof(_vm.Busy) && !_vm.Busy && ObjectSearchPanel.IsVisible)UpdateObjectMatches();
        };
        SqlEditor.TextArea.SelectionChanged+=(_,_)=>UpdateMenuState();
        SqlEditor.TextArea.Caret.PositionChanged+=(_,_)=>UpdatePosition();
        Results.CurrentCellChanged+=(_,_)=>UpdatePosition();
        Results.GotFocus+=(_,_)=>UpdatePosition();
        SqlEditor.GotFocus+=(_,_)=>UpdatePosition();
        QueryTabs.AddHandler(PointerPressedEvent,(_,e)=>{
            if(e.GetCurrentPoint(QueryTabs).Properties.IsRightButtonPressed && ItemAt<QueryTab>(e.Source) is {} tab)
                QueryTabs.SelectedItem=tab;
        },RoutingStrategies.Tunnel);
    }

    private bool? _connectionBarNarrow;

    // 宽屏单排承载全部动作；工作区过窄时折成两行，保证连接、库与结果搜索不被挤压
    private void ApplyConnectionBarDensity(double workspaceWidth)
    {
        ConnectionBar.Classes.Set("toolbarCompact",workspaceWidth<1040);
        bool narrow=workspaceWidth<820;
        ConnectionBar.Classes.Set("toolbarNarrow",narrow);
        if(_connectionBarNarrow==narrow)return;
        _connectionBarNarrow=narrow;
        if(narrow)
        {
            ConnectionBarGrid.RowDefinitions=new RowDefinitions("Auto,Auto");
            ConnectionBarGrid.ColumnDefinitions=new ColumnDefinitions("Auto,Auto,*,Auto");
            Grid.SetRow(ContextPanel,0);Grid.SetColumn(ContextPanel,0);
            Grid.SetRow(ActionsPanel,0);Grid.SetColumn(ActionsPanel,1);
            Grid.SetRow(ResultToolsPanel,0);Grid.SetColumn(ResultToolsPanel,3);
            Grid.SetRow(EditToolbar,1);Grid.SetColumn(EditToolbar,0);Grid.SetColumnSpan(EditToolbar,4);
            EditToolbar.Margin=new Avalonia.Thickness(0,4,0,0);
            EditToolbarDivider.IsVisible=false;
            UpdateFilterSummary();
            return;
        }
        ConnectionBarGrid.RowDefinitions=new RowDefinitions("Auto");
        ConnectionBarGrid.ColumnDefinitions=new ColumnDefinitions("Auto,Auto,Auto,*,Auto");
        Grid.SetRow(ContextPanel,0);Grid.SetColumn(ContextPanel,0);
        Grid.SetRow(ActionsPanel,0);Grid.SetColumn(ActionsPanel,1);
        Grid.SetRow(EditToolbar,0);Grid.SetColumn(EditToolbar,2);Grid.SetColumnSpan(EditToolbar,1);
        Grid.SetRow(ResultToolsPanel,0);Grid.SetColumn(ResultToolsPanel,4);
        EditToolbar.Margin=new Avalonia.Thickness(4,0,0,0);
        EditToolbarDivider.IsVisible=true;
        UpdateFilterSummary();
    }

    private void UpdatePageActions()
    {
        bool catalog=_vm.Tab?.IsCatalogTab==true;
        bool structure=_vm.Tab?.IsStructureTab==true;
        bool redisSpecial=_vm.Tab is {IsRedisBrowserTab:true} or {IsRedisConsoleTab:true};
        bool aux=catalog||structure||redisSpecial;
        bool table=_vm.Tab?.IsTableTab==true && !EditorPane.IsVisible && !aux;
        QueryActions.IsVisible=!aux && !table;
        TableActions.IsVisible=table;
        ResultToolsPanel.IsVisible=!redisSpecial;
        StructureButton.IsEnabled=FilterTableButton.IsEnabled=RefreshPageButton.IsEnabled;TableInfoButton.IsEnabled=RefreshPageButton.IsEnabled;TableInfoButton.IsVisible=table;
        ToolTip.SetTip(RefreshPageButton,RefreshActionTip());
        AllTabsButton.IsEnabled=NewQueryTabButton.IsEnabled=NewQueryButton.IsEnabled=!_vm.Busy;
        ChartButton.IsEnabled=ExportResultButton.IsEnabled=ResultExportButton.IsEnabled=!aux && !_vm.Busy && _vm.Tab?.Result is {Columns.Count:>0};
        ColumnSizeButton.IsEnabled=!_vm.Busy && Results.Columns.Count>0;
        UpdatePosition();
        UpdateMenuState();
        RefreshTableDrawerActionState();
    }

    private void UpdatePosition()
    {
        if(!_vm.HasTab || _vm.Tab?.IsCatalogTab==true || _vm.Tab?.IsStructureTab==true){PositionStatus.Text="";return;}
        if(EditorPane.IsVisible && !Results.IsKeyboardFocusWithin){
            var caret=SqlEditor.TextArea.Caret;
            PositionStatus.Text=$"行 {caret.Line}　列 {caret.Column}";
        }else if(Results.SelectedIndex>=0 && Results.CurrentColumn is {} column){
            var offset=_vm.Tab is {IsTableTab:true} tab?(long)tab.Page*tab.PageSize:0;
            PositionStatus.Text=$"行 {offset+Results.SelectedIndex+1}　列 {column.DisplayIndex+1}";
        }else PositionStatus.Text="";
    }

    private async void ActiveTableStructure(object? sender,RoutedEventArgs e)
    {
        if(_vm.Tab is {Table:{} table, Connection:{} profile} && !_vm.IsClosed(profile) && FlushGridEdits())
            await OpenStructureTabAsync(profile,table);
    }

    private void SizeColumns(object? sender,RoutedEventArgs e)
    {
        if(_resultRows is null || !FlushGridEdits())return;
        var typeface=new Typeface(Results.FontFamily);
        double Measure(string text,double size=12)=>new FormattedText(text,System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,typeface,size,Brushes.Black).WidthIncludingTrailingWhitespace;
        for(int i=0;i<Results.Columns.Count;i++){
            if(Results.Columns[i] is not ResultTextColumn column)continue;
            // Allow for the header's sort indicator and the cell template's horizontal padding.
            double headerWidth=Math.Max(Measure(column.HeaderName),Measure(column.HeaderType,10));
            double width=headerWidth+60;
            var seen=new HashSet<string>();
            int samples=Math.Min(_resultRows.Count,500);
            for(int j=0;j<samples && width<360;j++){
                int index=(int)((long)j*(_resultRows.Count-1)/Math.Max(1,samples-1));
                var text=column.CellText(_resultRows[index].Row);
                if(seen.Add(text))width=Math.Max(width,text.Length>70?360:Measure(text)+50);
            }
            column.Width=new DataGridLength(Math.Clamp(Math.Ceiling(width),108,360));
        }
    }

    private void TabListOpened(object? sender,EventArgs e)
    {
        TabSearch.Text="";
        PopulateTabList();
        TabSearch.Focus();
    }
    private void FilterTabList(object? sender,TextChangedEventArgs e)=>PopulateTabList();
    private void PopulateTabList()
    {
        var filter=TabSearch.Text?.Trim()??"";
        var matches=_vm.Tabs.Where(t=>t.Title.Contains(filter,StringComparison.OrdinalIgnoreCase)
            || t.ContextLabel.Contains(filter,StringComparison.OrdinalIgnoreCase)
            || t.TypeLabel.Contains(filter,StringComparison.OrdinalIgnoreCase)).ToArray();
        OpenTabsList.ItemsSource=matches;
        OpenTabsList.SelectedItem=matches.FirstOrDefault(t=>t==_vm.Tab)??matches.FirstOrDefault();
        NoTabMatches.IsVisible=matches.Length==0;
    }
    private void TabListKeys(object? sender,KeyEventArgs e)
    {
        if(e.Key==Key.Escape){AllTabsButton.Flyout?.Hide();e.Handled=true;}
        else if(e.Key==Key.Enter){ActivateTab(OpenTabsList.SelectedItem as QueryTab);e.Handled=true;}
        else if(TabSearch.IsKeyboardFocusWithin && e.Key is Key.Up or Key.Down && OpenTabsList.ItemCount>0){
            OpenTabsList.SelectedIndex=Math.Clamp(OpenTabsList.SelectedIndex+(e.Key==Key.Up?-1:1),0,OpenTabsList.ItemCount-1);
            OpenTabsList.ScrollIntoView(OpenTabsList.SelectedIndex);
            e.Handled=true;
        }
    }
    private void ActivateListedTab(object? sender,TappedEventArgs e)=>ActivateTab(ItemAt<QueryTab>(e.Source));
    private void ActivateTab(QueryTab? tab)
    {
        if(tab is null || _vm.Busy || !_vm.Tabs.Contains(tab) || !FlushGridEdits())return;
        AllTabsButton.Flyout?.Hide();
        _vm.Tab=tab;
        UpdateWorkspaceState();
        if(EditorPane.IsVisible)SqlEditor.Focus();else Results.Focus();
    }
}
