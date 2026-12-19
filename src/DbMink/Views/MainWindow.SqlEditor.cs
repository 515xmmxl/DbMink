using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DbMink.Models;
using DbMink.Services;

namespace DbMink.Views;
public sealed partial class MainWindow
{
    private (int Start,int Length)? _sqlMenuSelection;
    private void InitializeSqlContextMenu()
    {
        SqlEditor.AddHandler(PointerWheelChangedEvent,(_,e)=>{
            if(e.KeyModifiers!=(OperatingSystem.IsMacOS()?KeyModifiers.Meta:KeyModifiers.Control) || e.Delta.Y==0)return;
            e.Handled=true;
            SetSqlSize(SqlEditor.FontSize+Math.Sign(e.Delta.Y));
        },RoutingStrategies.Tunnel);
        SqlEditor.AddHandler(PointerPressedEvent,(_,e)=>{
            if(e.GetCurrentPoint(SqlEditor).Properties.IsRightButtonPressed)
                _sqlMenuSelection=(SqlEditor.SelectionStart,SqlEditor.SelectionLength);
        },RoutingStrategies.Tunnel,handledEventsToo:true);
        SqlEditor.AddHandler(ContextRequestedEvent,(sender,e)=>{
            if(e.TryGetPosition(SqlEditor,out _)&&_sqlMenuSelection is {} selected)
                SqlEditor.Select(selected.Start,selected.Length);
            _sqlMenuSelection=null;
            e.Handled=true;
            UpdateSqlContextMenu();
            SqlEditor.ContextMenu!.Open(SqlEditor);
        },RoutingStrategies.Tunnel,handledEventsToo:true);
        SqlEditor.ContextMenu!.Opening+=(_,_)=>UpdateSqlContextMenu();
    }
    private void SetSqlSize(double size)
    {
        CancelCompletion();
        _vm.Settings.FontSize=SqlEditor.FontSize=Math.Clamp(size,10,30);
        EditorFontButton.Content=$"Aa  {SqlEditor.FontSize:0.#}";
        EditorSizeLabel.Text=SqlEditor.FontSize.ToString("0.#");
        FontSmaller.IsEnabled=SqlEditor.FontSize>10;
        FontLarger.IsEnabled=SqlEditor.FontSize<30;
    }
    private void ChangeSqlSize(object? sender,RoutedEventArgs e)=>
        SetSqlSize(sender==FontSmaller?SqlEditor.FontSize-1:sender==FontLarger?SqlEditor.FontSize+1:AppSettings.DefaultEditorSize);
    private async void EditorPreferences(object? sender,RoutedEventArgs e)
    {
        EditorFontButton.Flyout?.Hide();
        await OpenSettings(false);
    }
    private void UpdateSqlContextMenu()
    {
        bool hasText=!string.IsNullOrWhiteSpace(SqlEditor.Text);
        bool hasSelection=!string.IsNullOrWhiteSpace(SqlEditor.SelectedText);
        bool ready=!_vm.Busy&&hasText&&_vm.CurrentProfile is {} p&&!_vm.IsClosed(p);
        ExecuteEditorSqlMenu.IsEnabled=ready;
        ExecuteCurrentEditorSqlMenu.IsEnabled=ready;
        ExecuteSelectionEditorSqlMenu.IsEnabled=ready&&hasSelection;
        FormatEditorSqlMenu.IsEnabled=hasText;
        ExecuteEditorSqlMenu.InputGesture=ShortcutGesture("query.execute");
        ExecuteSelectionEditorSqlMenu.InputGesture=ShortcutGesture("query.executeSelection");
        FormatEditorSqlMenu.InputGesture=ShortcutGesture("query.format");
    }
    private void ReportSqlProblem(string message)
    {
        _vm.Log(message,"Warn");TaskLogPanel.IsVisible=true;TaskLogPanel.IsExpanded=true;
    }
    private void FormatSql(object? sender,RoutedEventArgs e)
    {
        bool selected=SqlEditor.SelectionLength>0;
        int start=selected?SqlEditor.SelectionStart:0;
        int length=selected?SqlEditor.SelectionLength:SqlEditor.Document.TextLength;
        var formatted=SqlTools.Format(SqlEditor.Document.GetText(start,length));
        SqlEditor.Document.Replace(start,length,formatted);
        if(selected)SqlEditor.Select(start,formatted.Length);
    }
}
