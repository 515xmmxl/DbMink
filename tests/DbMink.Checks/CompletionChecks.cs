using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using DbMink.Models;
using DbMink.Services;
using DbMink.ViewModels;
using DbMink.Views;

namespace DbMink.Checks;
internal static class CompletionChecks
{
    public static void Run(MainWindow window,MainViewModel vm,Action<bool,string> check)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var editor=window.FindControl<TextEditor>("SqlEditor")!;var profile=new ConnectionProfile{Kind=DatabaseKind.PostgreSQL,Database="completion_test"};
        var original=vm.Tab!.Connection;string originalText=editor.Text;vm.Tab.Connection=profile;
        string key=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(profile)));
        var objects=(Dictionary<string,(DateTime,IReadOnlyList<DbObject>)>)typeof(MainWindow).GetField("_objectSuggestions",flags)!.GetValue(window)!;
        var columns=(Dictionary<string,(DateTime,IReadOnlyList<ColumnInfo>)>)typeof(MainWindow).GetField("_columnSuggestions",flags)!.GetValue(window)!;
        objects[key]=(DateTime.UtcNow,[new("completion_test","public","users","表"),new("completion_test","public","orders","表")]);
        var databases=(Dictionary<Guid,IReadOnlyList<string>>)typeof(MainWindow).GetField("_databaseLists",flags)!.GetValue(window)!;databases[profile.Id]=[profile.Database];
        columns[key+"|public|users"]=(DateTime.UtcNow,[new("id","bigint",false,true,"","用户编号"),new("name","text",true,false,"","用户名称"),new("Display Name","text",true,false,"","")]);
        columns[key+"|public|orders"]=(DateTime.UtcNow,[new("id","bigint",false,true,"","订单编号"),new("total","numeric",true,false,"","订单金额"),
            new("created_at","timestamp",false,false,"","创建时间"),new("user_id","bigint",false,false,"","用户编号"),new("status","varchar(24)",true,false,"","订单状态")]);
        CompletionWindow Open(string sql,int caret){editor.Text=sql;editor.CaretOffset=caret;((Task)typeof(MainWindow).GetMethod("ShowCompletion",flags)!.Invoke(window,[false])!).GetAwaiter().GetResult();return (CompletionWindow)typeof(MainWindow).GetField("_completion",flags)!.GetValue(window)!;}
        try{
            var popup=Open("SELECT u. FROM public.users u JOIN public.orders o ON true",9);
            var names=popup.CompletionList.CompletionData.Select(d=>d.Text).ToArray();
            check(names.Contains("name")&&names.Contains("Display Name")&&!names.Contains("total")&&!names.Contains("SELECT"),"real completion popup scopes columns to selected alias");
            var item=popup.CompletionList.CompletionData.Single(d=>d.Text=="Display Name");item.Complete(editor.TextArea,new AvaloniaEdit.Document.SimpleSegment(9,0),EventArgs.Empty);
            check(editor.Text.StartsWith("SELECT u.\"Display Name\" FROM"),"completion inserts quoted field while preserving qualifier and remaining SQL");popup.Close();
            popup=Open("SELECT * FROM public.us",23);check(popup.CompletionList.CompletionData.Single().Text=="users","schema dot completion suggests matching table");popup.Close();
            popup=Open("SELECT * FROM public.users WHERE na",34);check(popup.CompletionList.CompletionData.Any(d=>d.Text=="name")&&!popup.CompletionList.CompletionData.Any(d=>d.Text=="users"),"WHERE completion suggests fields rather than table names");popup.Close();
            popup=Open("SELECT * FROM us",16);check(popup.CompletionList.CompletionData.Single().Text=="users","FROM completion suggests table rather than columns or keywords");popup.Close();
            popup=Open("SEL",3);check(popup.CompletionList.CompletionData.Any(d=>d.Text=="SELECT"),"manual completion suggests SQL keyword");Dispatcher.UIThread.RunJobs();
            check(popup.CompletionList.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text=="SELECT"&&t.Bounds.Width>0&&t.Bounds.Height>0),"completion candidate text is actually rendered");
            popup.Close();
            string sample="-- 按用户汇总金额超过 100 的已完成订单\nSELECT u.name, COUNT(o.id) AS orders_count, SUM(o.total) AS revenue\nFROM public.users AS u\nJOIN public.orders AS o ON o.user_id = u.id\nWHERE o.status = '已完成' AND o.total > 100\nGROUP BY u.name\nORDER BY revenue DESC;";
            editor.Text=sample;editor.CaretOffset=sample.IndexOf("o.status",StringComparison.Ordinal)+2;editor.Focus();
            void Capture(string variable){
                if(Environment.GetEnvironmentVariable(variable) is not {} path)return;
                Dispatcher.UIThread.RunJobs();window.UpdateLayout();AvaloniaHeadlessPlatform.ForceRenderTimerTick();Dispatcher.UIThread.RunJobs();
                using var frame=window.CaptureRenderedFrame();frame!.Save(path);
            }
            Capture("DBMINK_EDITOR_PREVIEW");
            popup=Open(sample,editor.CaretOffset);
            Capture("DBMINK_COMPLETION_PREVIEW");
            check(popup.CompletionList.CompletionData.OfType<SqlCompletionData>().Any(i=>i.Category=="字段" && i.Detail.Contains("订单金额") && i.Detail.Contains("numeric")),
                "completion shows the column type and metadata inline");
            popup.Close();
            if(Environment.GetEnvironmentVariable("DBMINK_EDITOR_DARK") is not null){
                void Toggle()=>typeof(MainWindow).GetMethod("ToggleTheme",flags)!.Invoke(window,[null,new Avalonia.Interactivity.RoutedEventArgs()]);
                Toggle();
                popup=Open(sample,sample.IndexOf("o.status",StringComparison.Ordinal)+2);
                Capture("DBMINK_EDITOR_DARK");popup.Close();Toggle();
            }
            const string order="SELECT SUM(o.total) AS revenue FROM orders o ORDER BY rev";
            popup=Open(order,order.Length);
            check(popup.CompletionList.CompletionData.First().Text=="revenue","ORDER BY prioritizes SELECT output aliases");
            popup.Close();
            const string join="SELECT * FROM users u LEFT ";
            popup=Open(join,join.Length);
            check(popup.CompletionList.CompletionData.First().Text=="JOIN","context suggests JOIN after LEFT");
            popup.Close();
            popup=Open("SELECT id FROM public.users u JOIN public.orders o ON u.id=o.user_id",9);
            var ids=popup.CompletionList.CompletionData.OfType<SqlCompletionData>().Where(i=>i.Text=="id").ToArray();
            check(ids.Length==2,"columns with identical names from different tables remain selectable");
            ids.Single(d=>d.Detail.Contains("orders")).Complete(editor.TextArea,new AvaloniaEdit.Document.SimpleSegment(7,2),EventArgs.Empty);
            check(editor.Text.StartsWith("SELECT o.id FROM"),"ambiguous columns insert the correct table alias");
            popup.Close();
            popup=Open("SELECT \"My Orders\".to FROM public.orders AS \"My Orders\"",21);
            check(popup.CompletionList.CompletionData.Single().Text=="total","quoted aliases resolve to the intended table");
            popup.Close();
            popup=Open("SELECT cou",10);editor.Focus();
            window.KeyPressQwerty(PhysicalKey.Tab,RawInputModifiers.None);window.KeyReleaseQwerty(PhysicalKey.Tab,RawInputModifiers.None);Dispatcher.UIThread.RunJobs();
            check(editor.Text=="SELECT COUNT()" && editor.CaretOffset==13,"function completion adds parentheses and positions the caret inside");
            popup=Open("SELECT counT(*)",10);
            popup.CompletionList.CompletionData.Single().Complete(editor.TextArea,new AvaloniaEdit.Document.SimpleSegment(7,3),EventArgs.Empty);
            check(editor.Text=="SELECT COUNT(*)","completing in the middle of a token preserves existing arguments");popup.Close();
            popup=Open("SELECT na FROM public.users u",9);
            window.KeyTextInput(",");Dispatcher.UIThread.RunJobs();
            check(editor.Text=="SELECT na, FROM public.users u","punctuation no longer inserts a candidate implicitly");
            string variables="SET @ddl = '@ignored'; # @fake\nPREPARE stmt FROM @d";
            var vars=SqlCompletionContext.Read(variables,variables.Length,DatabaseKind.MySQL)!;
            check(vars.Variables.SequenceEqual(["@ddl"]) && vars.Prefix=="@d","MySQL variable completion ignores comments and strings");
            check(SqlCompletionContext.Read("SELECT 1 # no",13,DatabaseKind.MySQL)==null,"MySQL hash comment suppresses completion");
            check(SqlCompletionContext.Read("DELIMITER $$\nBEGIN\nSELECT co",28,DatabaseKind.MySQL)?.Prefix=="co","MySQL DELIMITER does not start a PostgreSQL dollar literal");
            editor.Text="";editor.CaretOffset=0;editor.Focus();window.KeyTextInput("se");
            var timer=System.Diagnostics.Stopwatch.StartNew();
            while(typeof(MainWindow).GetField("_completion",flags)!.GetValue(window) is null&&timer.ElapsedMilliseconds<2000){Dispatcher.UIThread.RunJobs();Thread.Sleep(10);}
            popup=(CompletionWindow)typeof(MainWindow).GetField("_completion",flags)!.GetValue(window)!;
            check(popup is not null&&popup.CompletionList.CompletionData.Any(d=>d.Text=="SELECT"),"typing opens automatic keyword completion through real editor input");
            window.KeyPressQwerty(PhysicalKey.Tab,RawInputModifiers.None);window.KeyReleaseQwerty(PhysicalKey.Tab,RawInputModifiers.None);Dispatcher.UIThread.RunJobs();
            check(editor.Text=="SELECT","Tab accepts suggestion and replaces typed prefix");
            popup=Open("SE",2);window.KeyPressQwerty(PhysicalKey.ArrowDown,RawInputModifiers.None);window.KeyReleaseQwerty(PhysicalKey.ArrowDown,RawInputModifiers.None);window.KeyPressQwerty(PhysicalKey.Enter,RawInputModifiers.None);window.KeyReleaseQwerty(PhysicalKey.Enter,RawInputModifiers.None);Dispatcher.UIThread.RunJobs();
            check(editor.Text=="SERIAL","arrow and Enter choose and accept another suggestion");
            popup=Open("SE",2);window.KeyPressQwerty(PhysicalKey.Escape,RawInputModifiers.None);window.KeyReleaseQwerty(PhysicalKey.Escape,RawInputModifiers.None);Dispatcher.UIThread.RunJobs();
            check(editor.Text=="SE"&&typeof(MainWindow).GetField("_completion",flags)!.GetValue(window) is null,"Escape closes completion without modifying SQL");
            editor.Text="SELECT * FROM";editor.CaretOffset=editor.Text.Length;editor.Focus();window.KeyTextInput(" ");timer.Restart();
            while(typeof(MainWindow).GetField("_completion",flags)!.GetValue(window) is null&&timer.ElapsedMilliseconds<2000){Dispatcher.UIThread.RunJobs();Thread.Sleep(10);}
            popup=(CompletionWindow)typeof(MainWindow).GetField("_completion",flags)!.GetValue(window)!;
            check(popup is not null&&popup.CompletionList.CompletionData.Any(d=>d.Text=="users")&&!popup.CompletionList.CompletionData.Any(d=>d.Text=="SELECT"),"space after FROM automatically opens table suggestions");popup!.Close();
            editor.Text="SELECT u FROM users u";editor.CaretOffset=8;editor.Focus();window.KeyTextInput(".");timer.Restart();
            while(typeof(MainWindow).GetField("_completion",flags)!.GetValue(window) is null&&timer.ElapsedMilliseconds<1200){Dispatcher.UIThread.RunJobs();Thread.Sleep(10);}
            popup=(CompletionWindow)typeof(MainWindow).GetField("_completion",flags)!.GetValue(window)!;
            check(popup is not null && popup.CompletionList.CompletionData.Any(d=>d.Text=="name"),"typing an alias and dot opens field completion");
            popup!.Close();
            vm.Settings.AutoCompletion=false;
            editor.Text="";editor.CaretOffset=0;editor.Focus();window.KeyTextInput("se");Dispatcher.UIThread.RunJobs();
            check(typeof(MainWindow).GetField("_completionRequest",flags)!.GetValue(window)==null,"automatic completion can be turned off");
            popup=Open("SEL",3);
            check(popup.CompletionList.CompletionData.Any(d=>d.Text=="SELECT"),"manual completion remains available when automatic completion is off");
            popup.Close();vm.Settings.AutoCompletion=true;
        }finally{vm.Tab.Connection=original;editor.Text=originalText;objects.Clear();columns.Clear();}
    }
}
