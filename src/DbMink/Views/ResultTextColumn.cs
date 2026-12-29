using System.Data;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Layout;
using Avalonia.Media;
using DbMink.Services;

namespace DbMink.Views;

public sealed record ResultColumnHeader(string Name,string Type,bool Sorted=false,bool Ascending=true)
{
    public bool HasType=>!string.IsNullOrWhiteSpace(Type);
    public string DisplayName=>Sorted?$"{Name} {(Ascending?"↑":"↓")}":Name;
    public string ToolTipText=>HasType?$"{Name} · {Type}":Name;
    public override string ToString()=>DisplayName;
}

// NULL is a display label, never an editor value to write back to the DataRow.
internal sealed class ResultTextColumn : DataGridTextColumn
{
    public int ColumnIndex { get; init; }
    public IValueConverter? DisplayConverter { get; init; }
    public bool Previewed { get; init; }
    public string HeaderName=>Header is ResultColumnHeader header?header.Name:Header?.ToString()??"";
    public string HeaderType=>Header is ResultColumnHeader header?header.Type:"";
    internal string CellText(DataRow? row)
    {
        if(row is null || row.RowState is DataRowState.Deleted or DataRowState.Detached)return "";
        if(row.IsNull(ColumnIndex))return "NULL";
        var value=row[ColumnIndex];
        var culture=System.Globalization.CultureInfo.CurrentCulture;
        return Convert.ToString(DisplayConverter?.Convert(value,typeof(string),null,culture)??value,culture)??"";
    }
    private string CellState(DataRow? row)
    {
        if(row is null || row.RowState is DataRowState.Deleted or DataRowState.Detached)return "";
        if(row.RowState==DataRowState.Added)return "added";
        if(row.RowState==DataRowState.Modified && !Equals(row[ColumnIndex,DataRowVersion.Original],row[ColumnIndex]))return "changed";
        return row.IsNull(ColumnIndex)?"empty":"";
    }
    protected override Control GenerateEditingElementDirect(DataGridCell cell,object dataItem)
    {
        var textBox=(TextBox)base.GenerateEditingElementDirect(cell,dataItem);
        // 去掉 Fluent TextBox 自带的最小高度、圆角和边框，让编辑框铺满整个单元格
        textBox.MinHeight=0;
        // 只保留极小的文本内边距，避免输入文字贴住单元格边线
        textBox.Padding=new Thickness(4,0);
        textBox.Margin=new Thickness(0);
        textBox.BorderThickness=new Thickness(0);
        textBox.CornerRadius=new CornerRadius(0);
        textBox.Background=Brushes.Transparent;
        textBox.VerticalContentAlignment=VerticalAlignment.Center;
        return textBox;
    }
    protected override Control GenerateElement(DataGridCell cell,object dataItem)
    {
        cell.Tag=this;
        var element=base.GenerateElement(cell,dataItem);
        if(element is TextBlock label)
        {
            label.Bind(Control.TagProperty,new Binding(nameof(ResultRow.Row)){Mode=BindingMode.OneWay,Converter=new FuncValueConverter<DataRow,string>(CellState)});
            label.MaxLines=1;label.TextTrimming=TextTrimming.CharacterEllipsis;
            // Display and highlighting track the same row notifications, including changes made outside the cell editor.
            label.Bind(TextBlock.TextProperty,new Binding(nameof(ResultRow.Row)){Mode=BindingMode.OneWay,Converter=new FuncValueConverter<DataRow,string>(CellText)});
            if(Previewed)ToolTip.SetTip(label,$"大字段仅加载前 {LargeColumns.PreviewLength} 字符；使用“字段详情”或“复制”获取完整内容。");
        }
        return element;
    }
}
