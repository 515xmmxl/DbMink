using System.Data;
using DbMink.Models;

namespace DbMink.Services;

public sealed record CellEditInput(DataRow Row,int Column,object? Value);
public sealed record EditBatchResult(int Applied,int SkippedReadOnly,int SkippedNotNull=0,int SkippedNotNumeric=0);

// One session per table tab. DataRow state belongs to the session, never to a sorted row index.
public sealed class TableEditSession
{
    private readonly QueryResult _original;
    private readonly Dictionary<DataRow,object?[]> _snapshots = [];
    private readonly HashSet<(DataRow Row,int Column)> _explicitNulls = [];
    public DataTable Data { get; }
    public IReadOnlyList<ColumnInfo> Columns { get; }
    public DatabaseKind Kind { get; }
    public bool CommitUncertain { get; set; }
    public event Action? Changed;
    // 批量暂存改值后显式通知受影响的行，避免界面只依赖 DataView.ListChanged 的索引映射
    public event Action<IReadOnlyList<DataRow>>? RowsChanged;
    private readonly bool[] _editable;
    private bool _batching;
    private void NotifyChange(){if(!_batching)Changed?.Invoke();}
    public int PendingCount
    {
        get{
            int count=0;
            foreach(DataRow row in Data.Rows){
                if(row.RowState is DataRowState.Added or DataRowState.Deleted){count++;continue;}
                if(row.RowState!=DataRowState.Modified)continue;
                for(int i=0;i<Columns.Count;i++)
                    if(CanEditColumn(i) && !Equals(row[i,DataRowVersion.Original],row[i,DataRowVersion.Current])){count++;break;}
            }
            return count;
        }
    }
    public TableEditSession(QueryResult result,IReadOnlyList<ColumnInfo> columns,DatabaseKind kind=DatabaseKind.MySQL)
    {
        if(!columns.Any(c=>c.PrimaryKey))throw new InvalidOperationException("该表没有主键，结果保持只读。");
        if(result.Columns.Count!=columns.Count || result.Columns.Distinct(StringComparer.Ordinal).Count()!=result.Columns.Count || !result.Columns.ToHashSet(StringComparer.Ordinal).SetEquals(columns.Select(c=>c.Name)))
            throw new InvalidOperationException("查询列与表结构不一致，结果保持只读。");
        _original=result;Columns=result.Columns.Select(n=>columns.Single(c=>c.Name==n)).ToArray();Kind=kind;
        Data=ResultTable.Create(result);
        _editable=Enumerable.Range(0,Columns.Count).Select(i=>!Columns[i].IsGenerated &&
            !(Kind==DatabaseKind.SqlServer && Columns[i].IsIdentity) &&
            !(result.Types is {} types && i<types.Count && types[i].IsArray) &&
            !(result.PreviewColumns?.Contains(i)??false) && !result.Rows.Any(row=>row[i] is Array)).ToArray();
        for(int i=0;i<Data.Rows.Count;i++)_snapshots[Data.Rows[i]]=result.Rows[i].Select(CloneValue).ToArray();
        for(int i=0;i<Columns.Count;i++)Data.Columns[i].ReadOnly=!CanEditColumn(i);
        Data.ColumnChanged+=(_,e)=>{if(e.ProposedValue is null or DBNull)_explicitNulls.Add((e.Row,e.Column!.Ordinal));else _explicitNulls.Remove((e.Row,e.Column!.Ordinal));NotifyChange();};
        Data.RowChanged+=(_,_)=>NotifyChange();Data.RowDeleted+=(_,_)=>NotifyChange();
    }
    private static object? CloneValue(object? value)=>value is byte[] b ? b.ToArray() : value;
    public bool CanEditColumn(int index)=>_editable[index];
    public string? ColumnReadOnlyReason(int index)
    {
        if(index<0||index>=Columns.Count)return "字段不存在。";
        if(_editable[index])return null;
        var column=Columns[index];
        if(column.IsGenerated)return "自动生成字段只读";
        if(Kind==DatabaseKind.SqlServer&&column.IsIdentity)return "SQL Server 自增字段只读";
        if(_original.PreviewColumns?.Contains(index)==true)return "大字段预览列只读";
        if(_original.Types is {} types && index<types.Count && types[index].IsArray)return "数组字段只读";
        if(_original.Rows.Any(row=>row[index] is Array))return "二进制或数组字段只读";
        return "当前字段只读";
    }
    private void EnsureRowEditable(DataRow row)
    {
        if(!ReferenceEquals(row.Table,Data)||row.RowState is DataRowState.Deleted or DataRowState.Detached)
            throw new InvalidOperationException("选中的行已变化，请重新选择。");
    }
    private object? ConvertRawValue(int column,object? raw)
    {
        if(raw is DBNull)raw=null;
        if(raw is null){
            if(!Columns[column].Nullable)throw new FormatException($"字段 {Columns[column].Name} 不允许 NULL。");
            return null;
        }
        return DataValues.ForColumn(raw,Columns[column],Kind);
    }
    private void ApplyPlanned(IReadOnlyList<(DataRow Row,int Column,object? Value)> planned)
    {
        if(planned.Count==0)return;
        _batching=true;
        Data.BeginLoadData();
        try{
            foreach(var (row,column,value) in planned){
                if(value is null){_explicitNulls.Add((row,column));row[column]=DBNull.Value;}
                else{_explicitNulls.Remove((row,column));row[column]=value;}
            }
        }finally{_batching=false;Data.EndLoadData();NotifyChange();}
        RowsChanged?.Invoke(planned.Select(p=>p.Row).Distinct().ToArray());
    }
    public EditBatchResult SetValues(IReadOnlyList<CellEditInput> cells)
    {
        EnsureWritable();
        var planned=new List<(DataRow Row,int Column,object? Value)>();
        var seen=new HashSet<(DataRow Row,int Column)>();
        int skippedReadOnly=0;
        foreach(var cell in cells){
            EnsureRowEditable(cell.Row);
            if(cell.Column<0||cell.Column>=Columns.Count)throw new ArgumentOutOfRangeException(nameof(cells));
            if(!CanEditColumn(cell.Column)){skippedReadOnly++;continue;}
            if(!seen.Add((cell.Row,cell.Column)))continue;
            var value=ConvertRawValue(cell.Column,cell.Value);
            planned.Add((cell.Row,cell.Column,value));
        }
        ApplyPlanned(planned);
        return new(planned.Count,skippedReadOnly);
    }
    public EditBatchResult SetNullCells(IReadOnlyList<(DataRow Row,int Column)> cells)
    {
        EnsureWritable();
        var planned=new List<(DataRow Row,int Column,object? Value)>();
        var seen=new HashSet<(DataRow Row,int Column)>();
        int skippedReadOnly=0,skippedNotNull=0;
        foreach(var cell in cells){
            EnsureRowEditable(cell.Row);
            if(cell.Column<0||cell.Column>=Columns.Count)throw new ArgumentOutOfRangeException(nameof(cells));
            if(!CanEditColumn(cell.Column)){skippedReadOnly++;continue;}
            if(!Columns[cell.Column].Nullable){skippedNotNull++;continue;}
            if(!seen.Add((cell.Row,cell.Column)))continue;
            planned.Add((cell.Row,cell.Column,null));
        }
        ApplyPlanned(planned);
        return new(planned.Count,skippedReadOnly,skippedNotNull);
    }
    public EditBatchResult FillDown(IReadOnlyList<(DataRow Row,int Column)> cells)=>FillCells(cells,increment:false);
    public EditBatchResult FillIncrement(IReadOnlyList<(DataRow Row,int Column)> cells)=>FillCells(cells,increment:true);
    private EditBatchResult FillCells(IReadOnlyList<(DataRow Row,int Column)> cells,bool increment)
    {
        EnsureWritable();
        var order=new List<int>();
        var byColumn=new Dictionary<int,List<DataRow>>();
        var seen=new HashSet<(DataRow Row,int Column)>();
        int skippedReadOnly=0,skippedNotNull=0,skippedNotNumeric=0;
        foreach(var cell in cells){
            EnsureRowEditable(cell.Row);
            if(cell.Column<0||cell.Column>=Columns.Count)throw new ArgumentOutOfRangeException(nameof(cells));
            if(!CanEditColumn(cell.Column)){skippedReadOnly++;continue;}
            if(!seen.Add((cell.Row,cell.Column)))continue;
            if(!byColumn.TryGetValue(cell.Column,out var rows)){rows=[];byColumn[cell.Column]=rows;order.Add(cell.Column);}
            rows.Add(cell.Row);
        }
        var planned=new List<(DataRow Row,int Column,object? Value)>();
        foreach(var column in order){
            var rows=byColumn[column];
            if(rows.Count<2)continue;
            var source=rows[0][column] is DBNull?null:rows[0][column];
            if(increment){
                var steps=new List<(DataRow Row,int Column,object? Value)>();
                bool ok=true;
                for(int i=1;i<rows.Count;i++){
                    if(!TryAddNumber(source,i,out var next)){ok=false;break;}
                    steps.Add((rows[i],column,next));
                }
                if(!ok){skippedNotNumeric+=rows.Count-1;continue;}
                planned.AddRange(steps);
                continue;
            }
            if(source is null && !Columns[column].Nullable){skippedNotNull+=rows.Count-1;continue;}
            for(int i=1;i<rows.Count;i++)planned.Add((rows[i],column,CloneValue(source)));
        }
        ApplyPlanned(planned);
        return new(planned.Count,skippedReadOnly,skippedNotNull,skippedNotNumeric);
    }
    private static bool TryAddNumber(object? value,int step,out object? result)
    {
        result=null;
        if(value is null or DBNull)return false;
        try{
            switch(value){
                case sbyte v:result=checked((sbyte)(v+step));return true;
                case byte v:result=checked((byte)(v+step));return true;
                case short v:result=checked((short)(v+step));return true;
                case ushort v:result=checked((ushort)(v+step));return true;
                case int v:result=checked(v+step);return true;
                case uint v:result=checked(v+(uint)step);return true;
                case long v:result=checked(v+step);return true;
                case ulong v:result=checked(v+(ulong)step);return true;
                case float v:result=v+step;return true;
                case double v:result=v+step;return true;
                case decimal v:result=v+step;return true;
                default:return false;
            }
        }catch(OverflowException){return false;}
    }
    public DataRow AddRow()
    {
        EnsureWritable();var row=Data.NewRow();Data.Rows.Add(row);return row;
    }
    public void DeleteRow(DataRow row){EnsureWritable();row.Delete();}
    public void DeleteRows(IReadOnlyList<DataRow> rows)
    {
        EnsureWritable();
        if(rows.Any(r=>r.Table!=Data || r.RowState is DataRowState.Deleted or DataRowState.Detached))
            throw new InvalidOperationException("选中的行已变化，请重新选择。");
        _batching=true;
        Data.BeginLoadData();
        try{foreach(var row in rows)row.Delete();}
        finally{
            _batching=false;
            Data.EndLoadData();
            NotifyChange();
        }
    }
    public void SetNull(DataRow row,int column)
    {
        EnsureWritable();if(!CanEditColumn(column))throw new InvalidOperationException("自动生成或二进制字段不可编辑。");
        if(!Columns[column].Nullable)throw new InvalidOperationException("该字段不允许 NULL。");
        _explicitNulls.Add((row,column));row[column]=DBNull.Value;
        RowsChanged?.Invoke([row]);
    }
    public void Revert()
    {
        EnsureWritable();foreach(DataRow row in Data.Rows)row.CancelEdit();Data.RejectChanges();_explicitNulls.Clear();Changed?.Invoke();
    }
    private void EnsureWritable(){if(CommitUncertain)throw new InvalidOperationException("上次提交结果未知，请核对数据库后重新加载，暂不能再次提交。");}
    public IReadOnlyList<RowChange> GetChanges(bool validate=true)
    {
        if(validate)EnsureWritable();var changes=new List<RowChange>();
        var previews=_original.PreviewColumns is {Count:>0} indexes ? indexes.Where(i=>i>=0&&i<Columns.Count).Select(i=>Columns[i].Name).ToHashSet(StringComparer.Ordinal) : null;
        foreach(DataRow row in Data.Rows){
            if(row.RowState is DataRowState.Unchanged or DataRowState.Detached)continue;
            var original=new Dictionary<string,object?>(StringComparer.Ordinal);var values=new Dictionary<string,object?>(StringComparer.Ordinal);
            if(_snapshots.TryGetValue(row,out var snapshot))for(int i=0;i<Columns.Count;i++)original[Columns[i].Name]=CloneValue(snapshot[i]);
            if(row.RowState!=DataRowState.Deleted) for(int i=0;i<Columns.Count;i++){
                if(!CanEditColumn(i))continue;
                var value=row[i] is DBNull ? null : row[i];
                bool include=row.RowState==DataRowState.Added ? value is not null || _explicitNulls.Contains((row,i)) : !Equals(row[i,DataRowVersion.Original],row[i,DataRowVersion.Current]);
                if(include){if(validate && value is null && !Columns[i].Nullable)throw new InvalidOperationException($"字段 {Columns[i].Name} 不允许 NULL。");values[Columns[i].Name]=value;}
                if(validate && row.RowState==DataRowState.Added && !include && !Columns[i].Nullable && !Columns[i].HasDefault && string.IsNullOrEmpty(Columns[i].Default) && !Columns[i].IsIdentity)throw new InvalidOperationException($"新行缺少必填字段：{Columns[i].Name}");
            }
            if(row.RowState==DataRowState.Modified && values.Count==0)continue;
            changes.Add(new(row.RowState switch{DataRowState.Added=>RowChangeKind.Insert,DataRowState.Deleted=>RowChangeKind.Delete,_=>RowChangeKind.Update},original,values,row.RowState==DataRowState.Added?null:previews));
        }
        return changes;
    }
    // Used only after a positively acknowledged commit; disables resubmission before refresh.
    public QueryResult AcceptCommitted()
    {
        foreach(DataRow row in Data.Rows.Cast<DataRow>().Where(r=>r.RowState!=DataRowState.Deleted))row.EndEdit();
        var rows=Data.Rows.Cast<DataRow>().Where(r=>r.RowState!=DataRowState.Deleted).Select(r=>Enumerable.Range(0,Columns.Count).Select(i=>!CanEditColumn(i) && _snapshots.TryGetValue(r,out var original) ? CloneValue(original[i]) : r[i] is DBNull ? null : r[i]).ToArray()).ToArray();
        Data.AcceptChanges();return new(_original.Columns,rows,0,_original.Truncated,_original.Types,_original.PreviewColumns);
    }
}
