using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DbMink.Models;

namespace DbMink.Views;

public sealed partial class MainWindow
{
    private sealed record ObjectMatch(ObjectNode Node,string Path)
    {
        public string Name=>Node.Label;
        public string PathText=>Path.Length==0?"":Path.Replace(" / "," › ");
        public string KindText=>Node.IsConnection?Node.Profile.Kind.DisplayName()
            :Node.IsDatabase?"数据库":Node.IsTable?"表":Node.IsView?"视图"
            :Node.IsColumn?"字段":Node.IsSavedQuery?"查询":Node.IsOtherObject?"对象":"";
        public string BadgeText=>Node.IsConnection?Node.Profile.Kind.BadgeLetter()
            :Node.IsDatabase?"D":Node.IsTable?"T":Node.IsView?"V"
            :Node.IsColumn?"C":Node.IsSavedQuery?"Q":"O";
        public string BadgeColor=>Node.IsConnection?Node.IconColor
            :Node.IsDatabase?"#3E7FBF":Node.IsTable?"#2A8F5F":Node.IsView?"#7C5CD6"
            :Node.IsColumn?"#8A94A6":Node.IsSavedQuery?"#BF6618":"#7C5CD6";
    }

    private void FindObject(object? sender,RoutedEventArgs e)
    {
        ClearFocusState();
        if(!SidebarPanel.IsVisible)SetSidebarVisible(true);
        ObjectFilter.Focus();
        ObjectFilter.SelectAll();
    }
    private void FilterObjects(object? sender,TextChangedEventArgs e)=>UpdateObjectMatches();
    private void UpdateObjectMatches()
    {
        var text=ObjectFilter.Text?.Trim()??"";
        bool searching=text.Length>0;
        ObjectSearchPanel.IsVisible=ClearObjectSearch.IsVisible=searching;
        ObjectTree.IsVisible=!searching;
        if(!searching){ObjectMatches.ItemsSource=null;return;}
        var terms=text.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        var matches=new List<ObjectMatch>();
        void Visit(IEnumerable<ObjectNode> nodes,string path)
        {
            foreach(var node in nodes){
                if(matches.Count>100)return;
                if(node.IsHint)continue;
                var fullPath=path.Length==0?node.Label:path+" / "+node.Label;
                if(!node.IsCategory && !node.IsQueryFolder && terms.Any(t=>node.Label.Contains(t,StringComparison.OrdinalIgnoreCase))
                    && terms.All(t=>fullPath.Contains(t,StringComparison.OrdinalIgnoreCase))){
                    matches.Add(new(node,node.IsConnection?$"{node.Profile.Host}:{node.Profile.Port}":path));
                }
                Visit(node.Children,fullPath);
            }
        }
        Visit(_vm.Nodes,"");
        ObjectMatches.ItemsSource=matches.Take(100).ToArray();
        ObjectMatches.SelectedIndex=matches.Count==0?-1:0;
        ObjectMatchCount.Text=matches.Count switch{
            0=>"已加载的对象中没有匹配项。请先展开数据库，或换个关键词。",
            >100=>"仅显示前 100 项，请缩小范围",
            _=>$"{matches.Count} 个匹配项 · Enter 打开"
        };
    }

    private void ResetObjectSearch(object? sender,RoutedEventArgs e)
    {
        ObjectFilter.Text="";
        ObjectFilter.Focus();
    }
    private async void ObjectSearchKeys(object? sender,KeyEventArgs e)
    {
        if(e.Key==Key.Escape){e.Handled=true;ResetObjectSearch(sender,e);return;}
        if(ObjectMatches.SelectedItem is not ObjectMatch match)return;
        if(e.Key==Key.Enter){e.Handled=true;await OpenObjectMatch(match);}
        else if(sender==ObjectFilter && e.Key is Key.Up or Key.Down){
            e.Handled=true;
            ObjectMatches.SelectedIndex=Math.Clamp(ObjectMatches.SelectedIndex+(e.Key==Key.Up?-1:1),0,ObjectMatches.ItemCount-1);
            ObjectMatches.ScrollIntoView(ObjectMatches.SelectedIndex);
        }
    }
    private async void ChooseObjectMatch(object? sender,TappedEventArgs e)
    {
        if(ItemAt<ObjectMatch>(e.Source) is {} match)await OpenObjectMatch(match);
    }
    private async Task OpenObjectMatch(ObjectMatch match)
    {
        if(_vm.Busy || !FlushGridEdits())return;
        var path=PathTo(_vm.Nodes,match.Node,[]);
        if(path is null){UpdateObjectMatches();return;}
        ObjectFilter.Text="";
        UpdateObjectMatches();
        // Expand only already loaded ancestors. Searching never fetches metadata.
        foreach(var parent in path.SkipLast(1))await ExpandTreeNodeAsync(parent);
        ObjectTree.SelectedItem=match.Node;
        ObjectTree.UpdateLayout();
        FindTreeItem(match.Node)?.BringIntoView();
        if(match.Node.IsColumn || match.Node.IsOtherObject){FindTreeItem(match.Node)?.Focus();return;}
        await OpenSelected();
        if(match.Node.IsConnection || match.Node.IsDatabase)await ExpandTreeNodeAsync(match.Node);
    }
    private async void ObjectTreeKeys(object? sender,KeyEventArgs e)
    {
        if(e.Key!=Key.Enter || e.KeyModifiers!=KeyModifiers.None || ObjectTree.SelectedItem is not ObjectNode node)return;
        e.Handled=true;
        if(node.IsLoadMoreHint && node.LoadMoreOf is {} category)await _vm.LoadMoreObjectPageAsync(category);
        else if((node.IsCategory || node.IsQueryFolder) && FindTreeItem(node) is {} item)item.IsExpanded=!item.IsExpanded;
        else if(node.IsSavedQuery)await OpenSelected();
        else if(node.IsTable || node.IsView || node.IsConnection || node.IsDatabase){
            await OpenSelected();
            if(node.IsConnection || node.IsDatabase)await ExpandTreeNodeAsync(node);
        }
    }
}