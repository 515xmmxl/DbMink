using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DbMink.Models;

namespace DbMink.Views;
public sealed partial class MainWindow
{
    private const double ScrollLoadThreshold=48;
    private void TreeScrolled(object? sender,ScrollChangedEventArgs e)
    {
        var scroll=e.Source as ScrollViewer??ObjectTree.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if(scroll is null||scroll.Extent.Height<=0)return;
        if(scroll.Extent.Height-(scroll.Offset.Y+scroll.Viewport.Height)>ScrollLoadThreshold)return;
        if(LastExpandedLazyCategory(_vm.Nodes) is {} category)_=LoadMoreCategoryAsync(category);
    }
    private async Task LoadMoreCategoryAsync(ObjectNode category)
    {
        try{await _vm.LoadMoreObjectPageAsync(category);}
        catch(Exception ex){_vm.Log("加载更多子表失败："+ex.Message,"Warn");}
    }
    private static ObjectNode? LastExpandedLazyCategory(IEnumerable<ObjectNode> nodes)
    {
        ObjectNode? found=null;
        foreach(var node in nodes)
        {
            if(node.IsLazyCategory&&node.IsExpanded&&node.HasMore&&!node.IsLoading)found=node;
            if(LastExpandedLazyCategory(node.Children) is {} child)found=child;
        }
        return found;
    }
    private async void SearchSubtables(object? sender,RoutedEventArgs e)
    {
        if(ObjectTree.SelectedItem is not ObjectNode{IsLazyCategory:true,ParentStable:not null} category)return;
        try
        {
            var target=await new SubtableSearchWindow(category.Profile,category.Database!,category.ParentStable).ShowDialog<DbObject?>(this);
            if(target is null)return;
            var located=await _vm.LocateSubtableAsync(category,target);
            if(located is null){_vm.Log($"未能定位子表 {target.Name}，请重新搜索。","Warn");return;}
            await ExpandAndSelectAsync(located);
        }
        catch(Exception ex){_vm.Log("搜索子表失败："+ex.Message,"Error");}
    }
    private async void ReloadSubtables(object? sender,RoutedEventArgs e)
    {
        if(ObjectTree.SelectedItem is not ObjectNode{IsLazyCategory:true} category)return;
        try{await _vm.ReloadLazyCategoryAsync(category);}
        catch(Exception ex){_vm.Log("重新加载子表失败："+ex.Message,"Error");}
    }
    // 在左侧对象树中定位当前打开的表数据标签对应的表节点
    private async void LocateCurrentTable(object? sender,RoutedEventArgs e)
    {
        if(_vm.Busy){_vm.Log("请等待当前任务完成后再定位。","Warn");return;}
        if(_vm.Tab is not {IsTableTab:true,Table:{} table,Connection:{} connection})
        {
            _vm.Log("当前没有打开的表数据标签，无法定位。","Warn");
            return;
        }
        if(!SidebarPanel.IsVisible)SetSidebarVisible(true);
        if(!string.IsNullOrEmpty(ObjectFilter.Text))ObjectFilter.Text="";
        try
        {
            var node=await _vm.LocateTableNodeAsync(connection,table);
            if(node is null)
            {
                _vm.Log($"未在左侧连接树中找到表 {table.Name}，请确认连接已打开并刷新对象树。","Warn");
                return;
            }
            await ExpandAndSelectAsync(node);
        }
        catch(Exception ex){_vm.Log("定位当前表失败："+ex.Message,"Warn");}
    }
    private async Task ExpandAndSelectAsync(ObjectNode target)
    {
        var path=PathTo(_vm.Nodes,target,[]);
        if(path is null)return;
        foreach(var node in path)
        {
            if(ReferenceEquals(node,target))break;
            if(!node.Loaded&&!_vm.Busy)
            {
                if(node.IsLazyCategory)await _vm.EnsureLazyCategoryAsync(node);
                else await _vm.ExpandAsync(node);
            }
            await ExpandTreeNodeAsync(node);
        }
        ObjectTree.SelectedItem=target;
        await ExpandTreeNodeAsync(target);
        ObjectTree.UpdateLayout();
        FindTreeItem(target)?.BringIntoView();
    }
    private static List<ObjectNode>? PathTo(IEnumerable<ObjectNode> nodes,ObjectNode target,List<ObjectNode> path)
    {
        foreach(var node in nodes)
        {
            path.Add(node);
            if(ReferenceEquals(node,target))return path;
            if(PathTo(node.Children,target,path) is not null)return path;
            path.RemoveAt(path.Count-1);
        }
        return null;
    }
    private async Task ExpandTreeNodeAsync(ObjectNode node)
    {
        await Task.Yield();
        ObjectTree.UpdateLayout();
        if(FindTreeItem(node) is {} item)item.IsExpanded=true;
    }
    private TreeViewItem? FindTreeItem(ObjectNode node)
        =>ObjectTree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(item=>ReferenceEquals(item.DataContext,node));
}
