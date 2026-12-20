using System.Text;

namespace DbMink.Services;

// 表格选区复制粘贴使用的制表符分隔文本格式。
public static class GridClipboard
{
    public static string Tsv(string text)=>text.IndexOfAny(['\t','\r','\n','"'])<0
        ? text : "\""+text.Replace("\"","\"\"")+"\"";

    public static string Format(IEnumerable<IReadOnlyList<string>> rows)
        =>string.Join(Environment.NewLine,rows.Select(row=>string.Join("\t",row.Select(Tsv))));

    public static IReadOnlyList<string[]> Parse(string? text)
    {
        var rows=new List<string[]>();
        if(string.IsNullOrEmpty(text))return rows;
        var row=new List<string>();
        int index=0;
        while(index<text.Length)
        {
            string value;
            if(text[index]=='"')
            {
                index++;
                var buffer=new StringBuilder();
                while(index<text.Length)
                {
                    if(text[index]=='"')
                    {
                        if(index+1<text.Length && text[index+1]=='"'){buffer.Append('"');index+=2;continue;}
                        index++;
                        break;
                    }
                    buffer.Append(text[index++]);
                }
                // 兼容第三方剪贴板数据：闭合引号后的文本仍保留在单元格中。
                while(index<text.Length && text[index] is not ('\t' or '\r' or '\n'))buffer.Append(text[index++]);
                value=buffer.ToString();
            }
            else
            {
                int start=index;
                while(index<text.Length && text[index] is not ('\t' or '\r' or '\n'))index++;
                value=text[start..index];
            }
            row.Add(value);
            if(index>=text.Length)break;
            if(text[index]=='\t')
            {
                index++;
                if(index>=text.Length){row.Add("");break;}
                continue;
            }
            if(text[index]=='\r' && index+1<text.Length && text[index+1]=='\n')index+=2;
            else index++;
            rows.Add(row.ToArray());
            row.Clear();
            if(index>=text.Length)break;
        }
        if(row.Count>0)rows.Add(row.ToArray());
        return rows;
    }
}
