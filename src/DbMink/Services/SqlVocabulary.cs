using DbMink.Models;

namespace DbMink.Services;

// Highlighting and completion share the same dialect vocabulary.
public sealed class SqlVocabulary
{
    private static readonly Dictionary<DatabaseKind,SqlVocabulary> Catalog=Enum.GetValues<DatabaseKind>().ToDictionary(k=>k,k=>new SqlVocabulary(k));
    public static SqlVocabulary For(DatabaseKind kind)=>Catalog[kind];
    public IReadOnlyDictionary<string,string> Functions { get; }
    public HashSet<string> Types { get; }
    public HashSet<string> Keywords { get; }
    public HashSet<string> Words { get; }

    private SqlVocabulary(DatabaseKind kind)
    {
        const string common="SELECT FROM WHERE ORDER BY GROUP HAVING JOIN LEFT RIGHT INNER OUTER CROSS FULL ON AS AND OR NOT NULL IS INSERT INTO VALUES UPDATE SET DELETE CREATE ALTER DROP TABLE VIEW INDEX DISTINCT UNION ALL DESC ASC CASE WHEN THEN ELSE END EXISTS IN BETWEEN LIKE WITH OVER PARTITION EXPLAIN BEGIN COMMIT ROLLBACK PRIMARY KEY UNIQUE DEFAULT DATABASE SCHEMA FOREIGN REFERENCES CONSTRAINT CHECK TRUNCATE TRANSACTION TRUE FALSE ROWS RANGE CURRENT ROW PRECEDING FOLLOWING UNBOUNDED RECURSIVE";
        var dialect=kind switch{
            DatabaseKind.SqlServer=>"TOP OFFSET FETCH NEXT ONLY GO IDENTITY MERGE OUTPUT DECLARE EXEC PROCEDURE FUNCTION PRINT RETURN",
            DatabaseKind.PostgreSQL=>"LIMIT OFFSET RETURNING ILIKE CONFLICT DO NOTHING LATERAL FILTER MATERIALIZED WINDOW NULLS FIRST LAST USING EXCEPT INTERSECT",
            DatabaseKind.MySQL=>"LIMIT OFFSET SHOW DESCRIBE AUTO_INCREMENT ENGINE USE DELIMITER PROCEDURE FUNCTION CALL DECLARE CURSOR OPEN FETCH CLOSE CONTINUE HANDLER FOR FOUND LOOP LEAVE WHILE REPEAT UNTIL DO IF PREPARE EXECUTE DEALLOCATE RETURN MODIFY COLUMN UNSIGNED DUPLICATE REPLACE COLLATE USING REGEXP",
            DatabaseKind.SQLite=>"LIMIT OFFSET PRAGMA VACUUM ANALYZE REINDEX ATTACH DETACH AUTOINCREMENT WITHOUT ROWID STRICT CONFLICT REPLACE ABORT FAIL IGNORE ROLLBACK INDEXED GLOB MATCH",
            _=>"LIMIT OFFSET STABLE TAGS INTERVAL SLIDING FILL SESSION STATE_WINDOW TBNAME TTL KEEP VGROUPS SHOW DESCRIBE USE"};
        var types=kind switch{
            DatabaseKind.SqlServer=>"NVARCHAR NCHAR BIT DATETIME2 UNIQUEIDENTIFIER MONEY",
            DatabaseKind.PostgreSQL=>"SERIAL BIGSERIAL JSONB UUID BYTEA BOOLEAN TIMESTAMPTZ",
            DatabaseKind.MySQL=>"DATETIME JSON ENUM TINYINT MEDIUMINT LONGTEXT BLOB BOOLEAN",
            DatabaseKind.SQLite=>"TEXT BLOB REAL NUMERIC INTEGER",
            _=>"NCHAR BINARY BOOL TINYINT"};
        Types=("INT INTEGER BIGINT SMALLINT FLOAT DOUBLE DECIMAL NUMERIC VARCHAR CHAR TEXT DATE TIME TIMESTAMP "+types).Split(' ').ToHashSet(StringComparer.OrdinalIgnoreCase);
        var functions=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase){
            ["COUNT"]="* 或表达式",["SUM"]="表达式",["AVG"]="表达式",["MIN"]="表达式",["MAX"]="表达式",
            ["COALESCE"]="值, 备用值, …",["NULLIF"]="值 1, 值 2",["CAST"]="表达式 AS 类型",
            ["ROUND"]="数值, 小数位数",["ABS"]="数值",["LOWER"]="文本",["UPPER"]="文本",["TRIM"]="文本",
            ["CONCAT"]="文本 1, 文本 2, …",["SUBSTRING"]="文本, 起始位置, 长度",["ROW_NUMBER"]="",["RANK"]="",["DENSE_RANK"]=""
        };
        if(kind!=DatabaseKind.SqlServer){functions["NOW"]="";functions["LENGTH"]="文本";}
        switch(kind){
            case DatabaseKind.MySQL:
                functions["IFNULL"]="表达式, 备用值";functions["DATE_FORMAT"]="日期, 格式";
                functions["GROUP_CONCAT"]="表达式";functions["DATABASE"]="";functions["CONCAT_WS"]="分隔符, 文本, …";
                functions["REPLACE"]="文本, 原内容, 新内容";functions["JSON_EXTRACT"]="文档, 路径";break;
            case DatabaseKind.PostgreSQL:
                functions["STRING_AGG"]="表达式, 分隔符";functions["TO_CHAR"]="值, 格式";functions["DATE_TRUNC"]="精度, 时间";break;
            case DatabaseKind.SqlServer:
                functions["ISNULL"]="表达式, 备用值";functions["GETDATE"]="";functions["LEN"]="文本";
                functions["DATEADD"]="日期部分, 数量, 日期";functions["CONVERT"]="类型, 表达式";break;
            case DatabaseKind.TDengine:
                functions["LAST"]="字段";functions["FIRST"]="字段";functions["TIMETRUNCATE"]="时间, 单位";break;
            case DatabaseKind.SQLite:
                functions["IFNULL"]="表达式, 备用值";functions["GROUP_CONCAT"]="表达式, 分隔符";
                functions["STRFTIME"]="格式, 时间";functions["JULIANDAY"]="时间";functions["TYPEOF"]="表达式";
                functions["INSTR"]="文本, 子串";functions["SUBSTR"]="文本, 起始位置, 长度";
                functions["DATE"]="时间";functions["TIME"]="时间";functions["DATETIME"]="时间";break;
        }
        Functions=functions;
        Keywords=(common+" "+dialect).Split(' ').ToHashSet(StringComparer.OrdinalIgnoreCase);
        Words=Keywords.Concat(Types).Concat(Functions.Keys).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }
}
