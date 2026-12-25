using Avalonia.Controls;
using Avalonia.Interactivity;

namespace DbMink.Views;
public sealed partial class MainWindow
{
    private double _sidebarWidthBeforeCollapse=220;
    private double _editorRatioBeforeCollapse=2.0/3;
    private GridLength _expandedEditorHeight=new(2,GridUnitType.Star);
    private GridLength _expandedResultsHeight=new(3,GridUnitType.Star);
    private (bool Sidebar,bool Logs)? _focusLayout;
    private bool ShouldShowEditor=>_focusLayout is null && _vm.Tab is {} tab && !tab.IsCatalogTab && !tab.IsStructureTab && !tab.IsRedisBrowserTab && !tab.IsRedisConsoleTab && (tab.EditorVisible??tab.IsQueryTab);
    private void SetSidebarVisible(bool visible)
    {
        if(!visible && SidebarPanel.IsVisible && WorkspaceGrid.ColumnDefinitions[0].ActualWidth>0)
            _sidebarWidthBeforeCollapse=WorkspaceGrid.ColumnDefinitions[0].ActualWidth;
        SidebarPanel.IsVisible=visible;SidebarSplitter.IsVisible=visible;
        WorkspaceGrid.ColumnDefinitions[0].Width=new GridLength(visible?_sidebarWidthBeforeCollapse:0);
        WorkspaceGrid.ColumnDefinitions[1].Width=new GridLength(visible?4:0);
    }
    private void SetEditorVisible(bool visible,bool remember=true)
    {
        if(remember && _vm.Tab is {} tab)tab.EditorVisible=visible;
        bool effective=visible&&_vm.HasTab;
        if(!effective && EditorPane.IsVisible){
            _expandedEditorHeight=EditorWorkspaceGrid.RowDefinitions[2].Height;
            _expandedResultsHeight=EditorWorkspaceGrid.RowDefinitions[4].Height;
            _editorRatioBeforeCollapse=EditorWorkspaceGrid.RowDefinitions[2].ActualHeight/Math.Max(1,EditorWorkspaceGrid.RowDefinitions[4].ActualHeight);
        }
        EditorPane.IsVisible=effective;EditorSplitter.IsVisible=effective;
        EditorWorkspaceGrid.RowDefinitions[2].Height=effective?_expandedEditorHeight:new GridLength(0);
        EditorWorkspaceGrid.RowDefinitions[3].Height=new GridLength(effective?4:0);
        EditorWorkspaceGrid.RowDefinitions[4].Height=effective?_expandedResultsHeight:new GridLength(1,GridUnitType.Star);
        UpdatePageActions();
        EditorToggleLabel.Text=effective?"收起 SQL":"展开 SQL";
    }
    private void UpdateWorkspaceState()
    {
        bool hasTab=_vm.HasTab;
        bool catalog=_vm.Tab?.IsCatalogTab==true;
        bool structure=_vm.Tab?.IsStructureTab==true;
        bool redisBrowser=_vm.Tab?.IsRedisBrowserTab==true;
        bool redisConsole=_vm.Tab?.IsRedisConsoleTab==true;
        ConnectionBar.IsVisible=hasTab&&!catalog&&!structure;
        QueryBar.IsVisible=hasTab;
        ResultsPane.IsVisible=hasTab&&!catalog&&!structure&&!redisBrowser&&!redisConsole;
        TableCatalogPanel.IsVisible=catalog;
        TableStructurePanel.IsVisible=structure;
        RedisBrowserPanel.IsVisible=redisBrowser;
        RedisConsolePanel.IsVisible=redisConsole;
        StartPanel.IsVisible=!hasTab;
        TaskLogPanel.IsVisible=_focusLayout is null && (hasTab||TaskLogPanel.IsExpanded);
        SetEditorVisible(ShouldShowEditor,remember:false);
        UpdateTableDrawerVisibility();
        if(catalog)ApplyCatalogTabToPanel(_vm.Tab!);
        if(structure)ApplyStructureTabToPanel(_vm.Tab!);
        if(redisBrowser)ShowRedisBrowserTab(_vm.Tab!);
        if(redisConsole)ShowRedisConsoleTab(_vm.Tab!);
        UpdatePageActions();
        UpdateEditControls();
        UpdateConnectionControls();
    }
    private void ClearFocusState()
    {
        if(_focusLayout is not {} previous)return;
        _focusLayout=null;
        FocusModeButton.IsVisible=false;
        FocusModeLabel.Text="专注";
        SetSidebarVisible(previous.Sidebar);
        SetEditorVisible(ShouldShowEditor,remember:false);
        TaskLogPanel.IsVisible=_vm.HasTab||previous.Logs;
        TaskLogPanel.IsExpanded=previous.Logs;
    }
    private void ToggleSidebar(object? sender,RoutedEventArgs e)
    {
        bool show=!SidebarPanel.IsVisible;
        ClearFocusState();
        SetSidebarVisible(show);
    }
    private void ToggleEditor(object? sender,RoutedEventArgs e)
    {
        bool show=!EditorPane.IsVisible;
        ClearFocusState();
        SetEditorVisible(show);
        if(EditorPane.IsVisible)SqlEditor.Focus();
    }
    private void ToggleLogs(object? sender,RoutedEventArgs e){TaskLogPanel.IsVisible=true;TaskLogPanel.IsExpanded=!TaskLogPanel.IsExpanded;}
    private void ToggleFocusMode(object? sender,RoutedEventArgs e)
    {
        if(_focusLayout is not null)ClearFocusState();
        else{
            _focusLayout=(SidebarPanel.IsVisible,TaskLogPanel.IsExpanded);
            SetSidebarVisible(false);
            SetEditorVisible(false,remember:false);
            TaskLogPanel.IsExpanded=false;
            TaskLogPanel.IsVisible=false;
            FocusModeButton.IsVisible=true;
            FocusModeLabel.Text="退出专注";
        }
    }
    private void CaptureWorkspaceLayout()
    {
        _vm.Settings.SidebarWidth=SidebarPanel.IsVisible?WorkspaceGrid.ColumnDefinitions[0].ActualWidth:_sidebarWidthBeforeCollapse;
        _vm.Settings.EditorRatio=EditorPane.IsVisible?EditorWorkspaceGrid.RowDefinitions[2].ActualHeight/Math.Max(1,EditorWorkspaceGrid.RowDefinitions[4].ActualHeight):_editorRatioBeforeCollapse;
        CaptureTableDrawerWidth();
    }
}
