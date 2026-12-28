using System.Diagnostics;
using DbMink.Models;
using DbMink.Providers;

namespace DbMink.ViewModels;

public sealed partial class MainViewModel
{
    private static readonly TimeSpan ColumnLoadTimeout=TimeSpan.FromSeconds(15);

    // “字段”子层级只在展开时读取列，避免双击打开表时一次性铺满对象树
    public async Task EnsureColumnCategoryAsync(ObjectNode category)
    {
        if(category is not {IsColumnCategory:true,ColumnTable:{} table} || category.Loaded || category.IsLoading)return;
        if(IsClosed(category.Profile)){Log("连接已关闭，请先打开连接再查看字段。","Warn");return;}
        category.IsLoading=true;
        category.Children.Clear();
        category.Children.Add(new(){Label="正在加载…",Profile=category.Profile,Database=category.Database,Kind=ObjectNodeKind.Hint,Loaded=true});
        var watch=Stopwatch.StartNew();
        try
        {
            var profile=CloneForDatabase(category.Profile,category.Database);
            await using var provider=_createProvider(profile);
            using var timeout=new CancellationTokenSource(ColumnLoadTimeout);
            var columns=await provider.ColumnsAsync(table,timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            category.Children.Clear();
            foreach(var column in columns)
                category.Children.Add(new(){Label=$"{(column.IsTag?"标签":column.PrimaryKey?"主键":"字段")}  {column.Name} : {column.Type}",Profile=category.Profile,Database=category.Database,Kind=ObjectNodeKind.Column,Loaded=true});
            category.Loaded=true;
            category.Label=$"字段 ({columns.Count})";
            Log($"已加载 {table.Name} 字段 · {columns.Count} 个 · {watch.ElapsedMilliseconds} ms");
        }
        catch(OperationCanceledException)
        {
            ShowColumnFailure(category,"加载超时，请重新展开");
            Log($"字段加载超时：{table.Name}","Warn");
        }
        catch(Exception ex)
        {
            ShowColumnFailure(category,"加载失败，请重新展开");
            Log($"字段加载失败：{ex.Message}","Warn");
        }
        finally{category.IsLoading=false;}
    }

    public async Task ReloadColumnCategoryAsync(ObjectNode category)
    {
        if(category is not {IsColumnCategory:true})return;
        category.Loaded=false;
        category.Label=category.BaseLabel.Length>0?category.BaseLabel:"字段";
        await EnsureColumnCategoryAsync(category);
    }

    private static void ShowColumnFailure(ObjectNode category,string label)
    {
        category.Children.Clear();
        category.Children.Add(new(){Label=label,Profile=category.Profile,Database=category.Database,Kind=ObjectNodeKind.Hint,Loaded=true});
    }
}
