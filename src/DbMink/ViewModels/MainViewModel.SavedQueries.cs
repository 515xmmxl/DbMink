using System.Collections.ObjectModel;
using DbMink.Models;

namespace DbMink.ViewModels;
public sealed partial class MainViewModel
{
    public ObservableCollection<SavedQuery> SavedQueries { get; } = [];

    public IEnumerable<SavedQuery> SavedQueriesFor(Guid connectionId,string? database)
        => SavedQueries.Where(q=>q.ConnectionId==connectionId && string.Equals(q.Database,database??"",StringComparison.Ordinal))
            .OrderBy(q=>q.Name,StringComparer.CurrentCultureIgnoreCase).ThenBy(q=>q.Name,StringComparer.Ordinal);

    public async Task<SavedQuery> CreateSavedQueryAsync(ConnectionProfile profile,string database)
    {
        var taken=SavedQueries.Where(q=>q.ConnectionId==profile.Id && q.Database==database).Select(q=>q.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        int number=1;
        while(taken.Contains($"查询 {number}"))number++;
        var query=new SavedQuery(Guid.NewGuid(),profile.Id,database,$"查询 {number}",QueryTab.DefaultSql,DateTimeOffset.Now);
        SavedQueries.Add(query);
        await PersistSavedQueriesAsync();
        RefreshSavedQueryNodes();
        return query;
    }
    public async Task<bool> UpdateSavedQueryAsync(SavedQuery updated)
    {
        int index=-1;
        for(int i=0;i<SavedQueries.Count;i++)if(SavedQueries[i].Id==updated.Id){index=i;break;}
        if(index<0)return false;
        SavedQueries[index]=updated;
        bool persisted=await PersistSavedQueriesAsync();
        RefreshSavedQueryNodes();
        return persisted;
    }
    public async Task<bool> DeleteSavedQueryAsync(SavedQuery query)
    {
        var existing=SavedQueries.FirstOrDefault(q=>q.Id==query.Id);
        if(existing is null)return false;
        SavedQueries.Remove(existing);
        await PersistSavedQueriesAsync();
        RefreshSavedQueryNodes();
        return true;
    }
    private async Task<bool> PersistSavedQueriesAsync()
    {
        try{await Store.SaveSavedQueriesAsync(SavedQueries);return true;}
        catch(Exception ex){Log("保存查询文件夹失败："+ex.Message,"Error");return false;}
    }
    private ObjectNode CreateSavedQueryFolderNode(ObjectNode databaseNode)
    {
        var folder=new ObjectNode{Label="查询",Profile=databaseNode.Profile,Database=databaseNode.Database,Kind=ObjectNodeKind.QueryFolder,Loaded=true};
        PopulateSavedQueryFolder(folder);
        return folder;
    }
    public void RefreshSavedQueryNodes()
    {
        foreach(var node in Nodes)Refresh(node);
        void Refresh(ObjectNode node)
        {
            if(node.IsQueryFolder)PopulateSavedQueryFolder(node);
            foreach(var child in node.Children)Refresh(child);
        }
    }
    private void PopulateSavedQueryFolder(ObjectNode folder)
    {
        folder.Children.Clear();
        var queries=SavedQueriesFor(folder.Profile.Id,folder.Database).ToArray();
        foreach(var query in queries)
            folder.Children.Add(new ObjectNode{Label=query.Name,Profile=folder.Profile,Database=folder.Database,Kind=ObjectNodeKind.SavedQuery,SavedQuery=query,Loaded=true});
        if(queries.Length==0)
            folder.Children.Add(new ObjectNode{Label="右键新建查询",Profile=folder.Profile,Database=folder.Database,Kind=ObjectNodeKind.Hint,IsQueryHint=true,Loaded=true});
    }
}
