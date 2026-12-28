using System.Data;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DbMink.Models;
using DbMink.Services;
using DbMink.ViewModels;
using DbMink.Views;

namespace DbMink.Checks;

internal static class GridEditChecks
{
    public static void RunUi(MainWindow window,MainViewModel vm,QueryTab restore,Action<bool,string> check)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var profile=new ConnectionProfile{Kind=DatabaseKind.MySQL,Database="sandbox"};
        ColumnInfo[] schema=[
            new("id","bigint",false,true,"","",IsGenerated:true,IsIdentity:true),
            new("name","varchar(80)",true,false,"",""),
            new("qty","integer",false,false,"",""),
            new("body","longtext",true,false,"","")
        ];
        var result=new QueryResult(["id","name","qty","body"],[
            new object?[]{1,"Alpha",10,"first-body"},
            new object?[]{2,"Beta",20,"second-body"},
            new object?[]{3,"Gamma",30,"third-body"}
        ],0,false,[typeof(long),typeof(string),typeof(int),typeof(string)],new[]{3});
        var tab=new QueryTab{Title="单元格批量检查",Table=new DbObject("sandbox","public","items","表"),Connection=profile,TableColumns=schema,PreviewColumns=[3],Result=result,ResultSets=[result]};
        tab.Edits=new TableEditSession(result,schema,profile.Kind);
        var previousTab=vm.Tab;var previousConnection=vm.Connection;
        vm.Tabs.Add(tab);vm.SelectTab(tab);
        Dispatcher.UIThread.RunJobs();window.UpdateLayout();AvaloniaHeadlessPlatform.ForceRenderTimerTick();Dispatcher.UIThread.RunJobs();
        var grid=window.FindControl<DataGrid>("Results")!;
        var status=window.FindControl<TextBlock>("EditStatus")!;
        var selectionField=typeof(MainWindow).GetField("_cellSelection",flags)!;
        var selection=()=>(HashSet<(DataRow Row,int Column)>)selectionField.GetValue(window)!;
        void Pump()=>Dispatcher.UIThread.RunJobs();
        bool WaitFor(Func<bool> predicate,int timeout=3000)
        {
            var start=Environment.TickCount64;
            while(Environment.TickCount64-start<timeout){Pump();if(predicate())return true;Thread.Sleep(5);}
            Pump();return predicate();
        }
        void RenderNow(){Pump();window.UpdateLayout();AvaloniaHeadlessPlatform.ForceRenderTimerTick();Pump();}
        static int ColumnIndexOf(DataGridCell cell)=>cell.Tag is null?-1:(int)cell.Tag.GetType().GetProperty("ColumnIndex")!.GetValue(cell.Tag)!;
        DataGridCell Cell(ResultRows rows,int row,int column)
        {
            RenderNow();
            return grid.GetVisualDescendants().OfType<DataGridCell>().First(c=>c.DataContext is ResultRow r&&ReferenceEquals(r,rows[row])&&ColumnIndexOf(c)==column);
        }
        Point Center(Control control)=>control.TranslatePoint(new Point(control.Bounds.Width/2,control.Bounds.Height/2),window)!.Value;
        void ClickCell(ResultRows rows,int row,int column,RawInputModifiers modifiers=RawInputModifiers.None)
        {
            var point=Center(Cell(rows,row,column));
            window.MouseMove(point,modifiers);window.MouseDown(point,MouseButton.Left,modifiers);window.MouseUp(point,MouseButton.Left,modifiers);Pump();
        }
        void ClickButton(string name)
        {
            window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
        }
        void ClickMenu(string name)
        {
            window.FindControl<MenuItem>(name)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump();
        }
        Window? Dialog()=>window.OwnedWindows.LastOrDefault(w=>w.IsVisible&&w.Title=="设置单元格值");
        bool ApplyDialog(string value,out Window? dialog)
        {
            dialog=Dialog();
            if(dialog is null)return false;
            dialog.GetVisualDescendants().OfType<TextBox>().First().Text=value;
            dialog.GetVisualDescendants().OfType<Button>().First(b=>b.Content?.ToString()=="应用").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            return true;
        }
        try
        {
            var rows=(ResultRows)grid.ItemsSource!;
            ClickCell(rows,0,1);
            RenderNow();
            var firstCell=Cell(rows,0,1);
            check(selection().Count==1&&firstCell.Classes.Contains("cell-selected")&&firstCell.Classes.Contains("cell-active"),"left click selects a cell with visual range classes");
            check(status.Text.Contains("已选 1 格"),"edit status reports the cell selection count");
            ClickCell(rows,1,2,RawInputModifiers.Control);
            RenderNow();
            check(selection().Count==2&&selection().Any(c=>c.Column==1)&&selection().Any(c=>c.Column==2),"Ctrl+click adds a non-contiguous cell to the selection");
            ClickCell(rows,1,2,RawInputModifiers.Control);
            RenderNow();
            check(selection().Count==1&&selection().Single().Column==1,"Ctrl+click toggles an already selected cell off");

            ClickCell(rows,2,1,RawInputModifiers.Shift);
            RenderNow();
            check(selection().Count==3&&selection().All(c=>c.Column==1),"shift click selects a rectangular column range");
            check(status.Text.Contains("已选 3 格"),"status updates after extending the cell range");

            var start=Center(Cell(rows,0,1));
            var end=Center(Cell(rows,2,2));
            window.MouseMove(start,RawInputModifiers.None);window.MouseDown(start,MouseButton.Left,RawInputModifiers.None);Pump();
            window.MouseMove(end,RawInputModifiers.LeftMouseButton);Pump();
            window.MouseUp(end,MouseButton.Left,RawInputModifiers.None);Pump();
            RenderNow();
            check(selection().Count==6&&selection().Select(c=>c.Column).Distinct().Count()==2&&selection().Select(c=>c.Row).Distinct().Count()==3,"dragging across cells selects a rectangular block");
            if(Environment.GetEnvironmentVariable("DBMINK_CELL_PREVIEW") is {Length:>0} cellPreview)
            {
                RenderNow();
                using var frame=window.CaptureRenderedFrame();
                frame?.Save(cellPreview);
            }
            tab.Edits.Revert();RenderNow();

            ClickCell(rows,0,1);
            ClickCell(rows,2,1,RawInputModifiers.Shift);
            ClickMenu("SetCellValueMenu");
            check(WaitFor(()=>Dialog() is not null),"set value context menu opens the value dialog");
            check(ApplyDialog("Batch",out var valueDialog)&&WaitFor(()=>valueDialog?.IsVisible==false),"applying a single column value closes the dialog");
            RenderNow();
            check(rows[0].Row[1].Equals("Batch")&&rows[1].Row[1].Equals("Batch")&&rows[2].Row[1].Equals("Batch")&&tab.Edits.PendingCount==3,
                "set value applies one typed value to every selected cell in the column");
            RenderNow();
            check(grid.GetVisualDescendants().OfType<TextBlock>().Count(t=>t.Text=="Batch")==3,"batch set value refreshes the visible cell text");

            ClickCell(rows,0,2);
            ClickCell(rows,2,2,RawInputModifiers.Shift);
            ClickMenu("SetCellValueMenu");
            check(WaitFor(()=>Dialog() is not null),"set value dialog opens for a numeric column");
            check(ApplyDialog("not-an-int",out var invalidDialog)&&invalidDialog is {IsVisible:true},"invalid input keeps the set value dialog open");
            check(invalidDialog!.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Classes.Contains("error")&&!string.IsNullOrWhiteSpace(t.Text))&&(int)rows[0].Row[2]==10&&(int)rows[1].Row[2]==20,
                "invalid typed value is rejected without modifying any cell");
            invalidDialog.Close();Pump();
            tab.Edits.Revert();RenderNow();

            ClickCell(rows,0,2);
            ClickCell(rows,2,2,RawInputModifiers.Shift);
            ClickMenu("FillDownMenu");
            RenderNow();
            check((int)rows[1].Row[2]==10&&(int)rows[2].Row[2]==10&&tab.Edits.PendingCount==2,"fill down copies the first selected row down the column");
            tab.Edits.Revert();RenderNow();

            ClickCell(rows,0,0);
            ClickCell(rows,2,1,RawInputModifiers.Shift);
            vm.Logs.Clear();
            ClickMenu("NullCellMenu");
            RenderNow();
            check(rows[0].Row.IsNull(1)&&rows[1].Row.IsNull(1)&&rows[2].Row.IsNull(1),"batch set NULL applies to every nullable selected cell");
            check((long)rows[0].Row[0]==1&&(long)rows[1].Row[0]==2&&vm.Logs.Any(l=>l.Contains("跳过 3 个只读单元格")),"batch set NULL skips read-only columns and reports the skipped count");
            tab.Edits.Revert();RenderNow();

            var header=grid.GetVisualDescendants().OfType<DataGridColumnHeader>().First(h=>h.Content?.ToString()=="name");
            var headerPoint=Center(header);
            window.MouseMove(headerPoint,RawInputModifiers.None);window.MouseDown(headerPoint,MouseButton.Right,RawInputModifiers.None);window.MouseUp(headerPoint,MouseButton.Right,RawInputModifiers.None);Pump();
            RenderNow();
            check(selection().Count==3&&selection().All(c=>c.Column==1),"right clicking a column header selects the entire visible column");
            grid.ContextMenu?.Close();Pump();

            if(window.Clipboard is {} clipboard)
            {
                clipboard.SetTextAsync("P1\t100\nP2\t200").GetAwaiter().GetResult();
                ClickCell(rows,0,1);
                check(grid.IsKeyboardFocusWithin,"clicking a cell focuses the result grid for keyboard actions");
                window.KeyPress(Key.V,RawInputModifiers.Control);Pump();
                check(WaitFor(()=>rows[0].Row[1]?.ToString()=="P1"&&rows[1].Row[1]?.ToString()=="P2"&&(int)rows[0].Row[2]==100&&(int)rows[1].Row[2]==200),
                    "Ctrl+V pastes a multi-row multi-column TSV block from the active cell");
                check(tab.Edits.PendingCount==2,"pasted cells are staged as pending row edits");
                tab.Edits.Revert();RenderNow();

                vm.Logs.Clear();
                clipboard.SetTextAsync("X\tbad-number").GetAwaiter().GetResult();
                ClickCell(rows,2,2);
                ClickCell(rows,0,1);
                window.KeyPress(Key.V,RawInputModifiers.Control);Pump();
                check(WaitFor(()=>vm.Logs.Any(l=>l.Contains("粘贴失败"))),"invalid paste reports an error");
                check(rows[0].Row[1].Equals("Alpha")&&(int)rows[0].Row[2]==10&&tab.Edits.PendingCount==0,"invalid paste leaves every cell unchanged");
                clipboard.SetTextAsync("NULL\t55").GetAwaiter().GetResult();
                window.KeyPress(Key.V,RawInputModifiers.Control);Pump();
                check(WaitFor(()=>rows[0].Row.IsNull(1)&&(int)rows[0].Row[2]==55),"paste treats NULL as a database null value");
                tab.Edits.Revert();RenderNow();

                ClickCell(rows,0,1);
                ClickCell(rows,1,2,RawInputModifiers.Shift);
                window.KeyPress(Key.C,RawInputModifiers.Control);Pump();
                string? copied=null;
                WaitFor(()=>{copied=clipboard.GetTextAsync().GetAwaiter().GetResult();return copied==string.Join(Environment.NewLine,"Alpha\t10","Beta\t20");});
                check(copied==string.Join(Environment.NewLine,"Alpha\t10","Beta\t20"),"Ctrl+C copies the selected cell block as TSV");
            }

            ClickCell(rows,0,1);
            window.KeyTextInput("Typed");Pump();
            check(WaitFor(()=>grid.GetVisualDescendants().OfType<TextBox>().Any(t=>t.IsEffectivelyVisible&&t.Text=="Typed")),"typing on a selected cell enters edit mode with the typed text");
            RenderNow();
            var editingCell=Cell(rows,0,1);
            var editingBox=grid.GetVisualDescendants().OfType<TextBox>().First(t=>t.IsEffectivelyVisible);
            check(editingBox.Bounds.Height>=editingCell.Bounds.Height-2&&editingBox.Bounds.Width>=editingCell.Bounds.Width-3,
                $"cell editor fills the cell (editor={editingBox.Bounds.Width:0}x{editingBox.Bounds.Height:0}, cell={editingCell.Bounds.Width:0}x{editingCell.Bounds.Height:0})");
            window.KeyPress(Key.Enter,RawInputModifiers.None);Pump();
            check(WaitFor(()=>rows[0].Row[1].Equals("Typed")),"Enter commits typed cell input and moves down");
            check(selection().Count==1&&selection().Single().Column==1,"Enter moves the active cell down after committing");
            tab.Edits.Revert();RenderNow();

            ClickCell(rows,0,1);
            ClickCell(rows,1,2,RawInputModifiers.Shift);
            window.KeyTextInput("42");Pump();
            check(WaitFor(()=>grid.GetVisualDescendants().OfType<TextBox>().Any(t=>t.IsEffectivelyVisible&&t.Text=="42")),"typing on a multi-cell selection keeps the range and enters edit mode");
            window.KeyPress(Key.Enter,RawInputModifiers.None);Pump();
            check(WaitFor(()=>rows[0].Row[1]?.ToString()=="42"&&rows[1].Row[1]?.ToString()=="42"&&(int)rows[0].Row[2]==42&&(int)rows[1].Row[2]==42),
                "committing a typed value fills the entire multi-cell selection");
            tab.Edits.Revert();RenderNow();

            ClickCell(rows,0,1);
            check(window.FindControl<MenuItem>("DeleteRowMenu") is {IsEnabled:true},"result context menu offers delete selected rows for an editable selection");
            window.KeyTextInput("S");Pump();
            window.KeyPress(Key.S,RawInputModifiers.Control);Pump();
            check(WaitFor(()=>window.OwnedWindows.Any(w=>w.IsVisible&&w.Title=="确认操作")),"Ctrl+S in the result grid asks to commit staged edits");
            if(window.OwnedWindows.LastOrDefault(w=>w.IsVisible) is { } commitDialog)commitDialog.Close();
            Pump();
            tab.Edits.Revert();RenderNow();

            ClickCell(rows,0,0);
            vm.Logs.Clear();
            window.KeyPress(Key.F2,RawInputModifiers.None);Pump();
            check(WaitFor(()=>vm.Logs.Any(l=>l.Contains("只读"))),"F2 explains why a generated column cannot be edited");
            check(!grid.GetVisualDescendants().OfType<TextBox>().Any(t=>t.IsEffectivelyVisible),"read-only cells do not open an in-cell editor");
        }
        finally
        {
            if(tab.Edits.PendingCount>0)tab.Edits.Revert();
            vm.Tabs.Remove(tab);
            if(previousTab is not null)vm.SelectTab(previousTab);
            vm.Connection=previousConnection;
            RenderNow();
        }
    }
}
