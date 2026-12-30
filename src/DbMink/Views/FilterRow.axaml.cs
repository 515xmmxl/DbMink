using Avalonia.Controls;
using DbMink.Models;
using DbMink.Services;

namespace DbMink.Views;

public sealed partial class FilterRow : UserControl
{
    private sealed record Choice(FilterOp Op,string Label)
    {
        public override string ToString()=>Label;
    }
    private static readonly Choice[] Operators=[
        new(FilterOp.Equal,"=  等于"),new(FilterOp.NotEqual,"<>  不等于"),
        new(FilterOp.Contains,"包含"),new(FilterOp.NotContains,"不包含"),
        new(FilterOp.StartsWith,"开头是"),new(FilterOp.EndsWith,"结尾是"),
        new(FilterOp.Greater,">  大于"),new(FilterOp.AtLeast,">=  大于等于"),
        new(FilterOp.Less,"<  小于"),new(FilterOp.AtMost,"<=  小于等于"),
        new(FilterOp.Between,"介于"),new(FilterOp.NotBetween,"不介于"),
        new(FilterOp.In,"IN  属于"),new(FilterOp.NotIn,"NOT IN  不属于"),
        new(FilterOp.IsNull,"IS NULL"),new(FilterOp.IsNotNull,"IS NOT NULL"),
        new(FilterOp.Empty,"为空字符串"),new(FilterOp.NotEmpty,"非空字符串"),
        new(FilterOp.Like,"LIKE  匹配"),new(FilterOp.NotLike,"NOT LIKE")];

    private IReadOnlyList<ColumnInfo> _columns=[];
    private DatabaseKind _kind;
    private ColumnInfo? Selected=>_columns.ElementAtOrDefault(FilterField.SelectedIndex);
    private FilterOp Operation=>(FilterOperator.SelectedItem as Choice)?.Op??FilterOp.Equal;
    private FilterJoin Join=>JoinSelector.SelectedIndex==1?FilterJoin.Or:FilterJoin.And;
    public FilterClause Clause=>new(Selected?.Name??"",Operation,FilterValue.Text??"",FilterEnd.Text??"",FilterEnabled.IsChecked==true,Join);
    public event Action? Changed;
    public event Action<FilterRow>? Remove;

    public FilterRow()
    {
        InitializeComponent();
        FilterField.SelectionChanged+=(_,_)=>UpdateOperators(Operation);
        FilterOperator.SelectionChanged+=(_,_)=>UpdateInputs();
        FilterValue.TextChanging+=(_,_)=>Changed?.Invoke();
        FilterEnd.TextChanging+=(_,_)=>Changed?.Invoke();
        FilterEnabled.IsCheckedChanged+=(_,_)=>Changed?.Invoke();
        JoinSelector.SelectionChanged+=(_,_)=>Changed?.Invoke();
        RemoveCondition.Click+=(_,_)=>Remove?.Invoke(this);
    }
    public void Configure(IReadOnlyList<ColumnInfo> columns,DatabaseKind kind,FilterClause? clause)
    {
        _columns=columns;
        _kind=kind;
        FilterField.ItemsSource=columns.Select(c=>c.Name).ToArray();
        FilterField.SelectedItem=clause?.Column;
        UpdateOperators(clause?.Operation??FilterOp.Equal);
        FilterValue.Text=clause?.Value??"";
        FilterEnd.Text=clause?.End??"";
        FilterEnabled.IsChecked=clause?.Enabled??true;
        JoinSelector.SelectedIndex=clause?.Join==FilterJoin.Or?1:0;
    }
    private void UpdateOperators(FilterOp previous)
    {
        bool text=Selected is {} column && TableFilter.IsText(column,_kind);
        var options=Operators.Where(choice=>choice.Op switch{
            FilterOp.Contains or FilterOp.NotContains or FilterOp.StartsWith or FilterOp.EndsWith
                or FilterOp.Like or FilterOp.NotLike or FilterOp.Empty or FilterOp.NotEmpty=>text,
            _=>true
        }).ToArray();
        FilterOperator.ItemsSource=options;
        FilterOperator.SelectedItem=options.FirstOrDefault(o=>o.Op==previous)??options[0];
        ToolTip.SetTip(FilterField,Selected is {} field?$"{field.Name} · {field.Type}":"选择字段");
        UpdateInputs();
    }
    private void UpdateInputs()
    {
        var op=Operation;
        var range=TableFilter.IsRange(op);
        Grid.SetColumnSpan(FilterValue,range?1:3);
        RangeSeparator.IsVisible=FilterEnd.IsVisible=range;
        FilterValue.IsVisible=TableFilter.NeedsValue(op);
        NoValue.IsVisible=!FilterValue.IsVisible;
        FilterValue.Watermark=op switch{
            FilterOp.Between or FilterOp.NotBetween=>"起始值",
            FilterOp.In or FilterOp.NotIn=>"多个值用逗号分隔",
            FilterOp.Like or FilterOp.NotLike=>"用 % 匹配任意字符，_ 匹配单个字符",
            _=>Selected is {} field?$"输入值（{field.Type}）":"输入值，按 Enter 应用"
        };
        Changed?.Invoke();
    }
    public void FocusInput()
    {
        if(Selected is null)FilterField.Focus();
        else if(FilterValue.IsVisible){FilterValue.Focus();FilterValue.SelectAll();}
        else FilterOperator.Focus();
    }
    public void ShowRemove(bool visible)
    {
        RemoveCondition.IsVisible=visible;
        RowGrid.ColumnDefinitions[5].Width=new GridLength(visible?28:0);
    }
    public void ShowJoin(bool visible,bool reserve=false)
    {
        JoinSelector.IsVisible=visible;
        // 多条件时首行也保留连接符列宽，保证各条件的字段与值输入框纵向对齐
        RowGrid.ColumnDefinitions[4].Width=new GridLength(visible||reserve?79:0);
    }
}
