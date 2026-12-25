using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using DbMink.Models;
using DbMink.Services;

namespace DbMink.Views;
public sealed partial class MainWindow
{
    private void UpdateConnectionPickerDisplay()
    {
        if(ConnectionPickerBadge is null||ConnectionPickerLabel is null)return;
        var p=_vm.Connection;
        if(p is null)
        {
            ConnectionPickerBadge.IsVisible=false;
            ConnectionPickerLabel.Text="选择连接";
            ToolTip.SetTip(ConnectionPicker,"选择连接");
            return;
        }
        ConnectionPickerBadge.IsVisible=true;
        ConnectionPickerBadge.Background=Avalonia.Media.Brush.Parse(string.IsNullOrWhiteSpace(p.Color)?p.Kind.DefaultColor():p.Color);
        ConnectionPickerBadgeText.Text=p.Kind.BadgeLetter();
        ConnectionPickerLabel.Text=p.Name;
        ToolTip.SetTip(ConnectionPicker,$"{p.Kind.DisplayName()} 连接 · {p.Host}:{p.Port}"+(string.IsNullOrWhiteSpace(p.Group)?"":" · "+p.Group));
    }
    private void ConnectionPickerOpened(object? sender,EventArgs e)
    {
        if(ConnectionPickerItems is null)return;
        ConnectionPickerItems.Children.Clear();
        var ordered=DbMink.ViewModels.MainViewModel.SortConnections(_vm.Connections);
        if(ordered.Count==0)
        {
            var empty=new TextBlock{Text="还没有连接，请先新建连接"};
            empty.Classes.Add("connectionGroupHeader");
            ConnectionPickerItems.Children.Add(empty);
            return;
        }
        foreach(var group in ordered.GroupBy(p=>p.Kind))
        {
            var header=new TextBlock{Text=$"{group.Key.DisplayName()} ({group.Count()})"};
            header.Classes.Add("connectionGroupHeader");
            ConnectionPickerItems.Children.Add(header);
            foreach(var profile in group)
            {
                var item=profile;
                var button=new Button{Tag=item};
                button.Classes.Add("connectionOption");
                if(_vm.Connection?.Id==item.Id)button.Classes.Add("current");
                var content=new Grid{ColumnDefinitions=new ColumnDefinitions("Auto,*,Auto")};
                var badge=new Border
                {
                    Width=20,Height=20,CornerRadius=new CornerRadius(5),Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center,
                    Background=Avalonia.Media.Brush.Parse(string.IsNullOrWhiteSpace(item.Color)?item.Kind.DefaultColor():item.Color)
                };
                badge.Child=new TextBlock{Text=item.Kind.BadgeLetter(),Foreground=Avalonia.Media.Brushes.White,FontSize=11,FontWeight=Avalonia.Media.FontWeight.Bold,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
                content.Children.Add(badge);
                var name=new TextBlock{Text=item.Name,VerticalAlignment=VerticalAlignment.Center,TextTrimming=Avalonia.Media.TextTrimming.CharacterEllipsis};
                Grid.SetColumn(name,1);content.Children.Add(name);
                var status=new Avalonia.Controls.Shapes.Ellipse
                {
                    Width=6,Height=6,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,0,0),
                    Fill=Avalonia.Media.Brush.Parse(_vm.IsClosed(item)?"#D86B55":_vm.IsOpen(item)?"#24A36B":"#8C99AA")
                };
                ToolTip.SetTip(status,_vm.IsClosed(item)?"已断开":_vm.IsOpen(item)?"已连接":"尚未连接");
                Grid.SetColumn(status,2);content.Children.Add(status);
                button.Content=content;
                ToolTip.SetTip(button,$"{item.Kind.DisplayName()} · {item.Host}:{item.Port}"+(string.IsNullOrWhiteSpace(item.Group)?"":" · "+item.Group));
                button.Click+=async(_,_)=>
                {
                    ConnectionPicker.Flyout?.Hide();
                    await SelectConnectionFromPickerAsync(item);
                };
                ConnectionPickerItems.Children.Add(button);
            }
        }
    }
    private int CurrentRedisDbIndex()
    {
        var p=_vm.Connection;
        if(p is null)return 0;
        if(_vm.Tab is {} tab&&(tab.IsRedisBrowserTab||tab.IsRedisConsoleTab)&&tab.Connection?.Id==p.Id)return tab.RedisDbIndex;
        return int.TryParse(p.Database,out int db)&&db>=0?db:0;
    }
    private async Task SelectConnectionFromPickerAsync(ConnectionProfile profile)
    {
        if(_vm.Busy){_vm.Log("请等待当前任务结束后再切换连接。");return;}
        if(_vm.Connection?.Id==profile.Id&&_vm.Tab?.Connection?.Id==profile.Id)
        {
            UpdateConnectionControls();
            return;
        }
        if(profile.Kind==DatabaseKind.Redis)await SwitchToRedisConnectionAsync(profile);
        else await SwitchToRelationalConnectionAsync(profile);
    }
    private async Task SwitchToRedisConnectionAsync(ConnectionProfile profile)
    {
        var baseProfile=_vm.Connections.FirstOrDefault(c=>c.Id==profile.Id)??profile;
        if(_vm.Tab is {IsRedisBrowserTab:true} browser&&browser.Connection?.Id!=baseProfile.Id)
        {
            if(!await HandleRedisDraftBeforeLeaveAsync(browser,browser.Title)){UpdateConnectionControls();return;}
        }
        if(!FlushGridEdits()){UpdateConnectionControls();return;}
        var existing=_vm.Tabs.LastOrDefault(t=>t.Connection?.Id==baseProfile.Id&&(t.IsRedisBrowserTab||t.IsRedisConsoleTab));
        if(existing is null)
        {
            if(_vm.IsClosed(baseProfile)){_vm.Log("该连接已断开，请先打开连接。","Warn");UpdateConnectionControls();return;}
            var previous=_vm.Connection;
            if(!_vm.IsOpen(baseProfile)&&!await _vm.ConnectRedisAsync(baseProfile))
            {
                _vm.Connection=previous;
                UpdateConnectionControls();
                return;
            }
            var initial=int.TryParse(baseProfile.Database,out int db)&&db>=0?db:0;
            _vm.OpenRedisConsole(baseProfile,initial);
        }
        else
        {
            _vm.Connection=baseProfile;
            _vm.SelectTab(existing);
        }
        SqlEditor.SyntaxHighlighting=SqlHighlighting.Create(baseProfile.Kind,_vm.Settings.Dark);
        CancelCompletion();_objectSuggestions.Clear();_columnSuggestions.Clear();
        UpdateWorkspaceState();
        UpdateConnectionControls();
        _=RefreshDatabasePicker();
    }
    private async Task SwitchToRelationalConnectionAsync(ConnectionProfile profile)
    {
        var baseProfile=_vm.Connections.FirstOrDefault(c=>c.Id==profile.Id)??profile;
        if(_vm.Tab is {IsRedisBrowserTab:true} browser)
        {
            if(!await HandleRedisDraftBeforeLeaveAsync(browser,browser.Title)){UpdateConnectionControls();return;}
        }
        if(!FlushGridEdits()){UpdateConnectionControls();return;}
        if(_vm.Tab is {IsRedisBrowserTab:true} or {IsRedisConsoleTab:true})
        {
            _vm.Connection=baseProfile;
            SqlEditor.SyntaxHighlighting=SqlHighlighting.Create(baseProfile.Kind,_vm.Settings.Dark);
            var sqlTab=_vm.Tabs.LastOrDefault(t=>t.IsQueryTab&&t.Connection?.Id==baseProfile.Id);
            if(sqlTab is null)_vm.NewQuery(profile:_vm.DefaultProfile(baseProfile));else _vm.SelectTab(sqlTab);
            CancelCompletion();_objectSuggestions.Clear();_columnSuggestions.Clear();
            UpdateWorkspaceState();UpdateConnectionControls();_=RefreshDatabasePicker();
            return;
        }
        if(_displayedTab is not null&&_displayedTab.Connection?.Id!=baseProfile.Id&&_displayedTab.Edits is {} edits&&(edits.PendingCount>0||edits.CommitUncertain))
        {
            _vm.Log("请先提交或撤销当前页的数据改动，再切换连接。");
            UpdateConnectionControls();
            return;
        }
        _vm.Connection=baseProfile;
        SqlEditor.SyntaxHighlighting=SqlHighlighting.Create(baseProfile.Kind,_vm.Settings.Dark);
        if(_displayedTab is not null&&_displayedTab.Connection?.Id!=baseProfile.Id)
        {
            var target=_vm.DefaultProfile(baseProfile);
            if(_displayedTab.IsTableTab)_vm.NewQuery(profile:target);
            else
            {
                _displayedTab.Connection=target;
                _displayedTab.Schema=target.Schema;
                _displayedTab.Result=null;_displayedTab.ResultSets=[];_displayedTab.ResultIndex=0;
                ShowResult(null);
            }
        }
        CancelCompletion();_objectSuggestions.Clear();_columnSuggestions.Clear();
        UpdateConnectionControls();
        _=RefreshDatabasePicker();
    }
}
