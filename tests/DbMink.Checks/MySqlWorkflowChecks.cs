using DbMink.Models;
using DbMink.Providers;
using DbMink.Services;

namespace DbMink.Checks;

internal static class MySqlWorkflowChecks
{
    // Use synthetic names and data in a disposable schema.
    private static readonly string[] Tables=["example",..Enumerable.Range(2,15).Select(i=>$"fixture_{i}")];
    private static readonly string TableList=string.Join(", ",Tables.Select(t=>$"'{t}'"));
    internal static readonly string ProcedureScript=$"""
        -- 测试脚本，注释中的 ; 和 DELIMITER $$ 不参与分批
        --
        -- SHOW CREATE TABLE <table>; -- comment before the first statement
        DROP PROCEDURE IF EXISTS update_fixture;
        DELIMITER $$
        CREATE PROCEDURE update_fixture()
        BEGIN
          DECLARE done INT DEFAULT 0;
          DECLARE tbl VARCHAR(64);
          DECLARE col_type VARCHAR(64);
          DECLARE col_comment VARCHAR(1024);
          DECLARE cur CURSOR FOR SELECT TABLE_NAME, COLUMN_TYPE, COLUMN_COMMENT
            FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE()
            AND COLUMN_NAME = 'id' AND TABLE_NAME IN ({TableList})
            AND EXTRA LIKE '%auto_increment%';
          DECLARE CONTINUE HANDLER FOR NOT FOUND SET done = 1;
          OPEN cur;
          read_loop: LOOP
            FETCH cur INTO tbl, col_type, col_comment;
            IF done = 1 THEN LEAVE read_loop; END IF;
            SET @ddl = CONCAT('ALTER TABLE `', tbl, '` MODIFY id ', col_type, ' NOT NULL',
              IF(col_comment IS NULL OR col_comment = '', '',
                 CONCAT(' COMMENT ''', REPLACE(col_comment, '''', ''''''), '''')));
            PREPARE stmt FROM @ddl;
            EXECUTE stmt;
            DEALLOCATE PREPARE stmt;
            SELECT CONCAT('已去自增: ', tbl, ' (', col_type, ')') AS progress;
          END LOOP;
          CLOSE cur;
        END$$
        DELIMITER ;
        CALL update_fixture();
        DROP PROCEDURE update_fixture;
        SELECT TABLE_NAME, COLUMN_TYPE, EXTRA FROM information_schema.COLUMNS
          WHERE TABLE_SCHEMA = DATABASE() AND COLUMN_NAME = 'id'
          AND TABLE_NAME IN ({TableList}) AND EXTRA LIKE '%auto_increment%';
        """;

    public static async Task CheckParser(Action<bool,string> check)
    {
        const DatabaseKind kind=DatabaseKind.MySQL;
        string text=ProcedureScript.ReplaceLineEndings("\r\n");
        var batches=new List<ScriptBatch>();
        await foreach(var batch in SqlScript.ReadAsync(new StringReader(text),kind,default))batches.Add(batch);
        check(batches.Count==5 && batches[1].Sql.Contains("PREPARE stmt FROM @ddl;") && batches[1].Sql.EndsWith("END") &&
            batches[2].Sql.Trim()=="CALL update_fixture()" && batches[4].Sql.Contains("information_schema"),"MySQL cursor migration is exactly five batches");
        var selected=SqlTools.StatementAt(text,text.IndexOf("FETCH cur",StringComparison.Ordinal),kind,out int start,out _)!;
        check(SqlTools.StatementAt(text,text.LastIndexOf("DELIMITER ;",StringComparison.Ordinal),kind,out _,out _) is null,
            "DELIMITER line cannot execute an adjacent statement");
        var delimiter=SqlScript.SelectionDelimiter(text,start);
        check(selected.StartsWith("CREATE PROCEDURE") && selected.EndsWith("END$$") && delimiter=="$$","current statement spans the whole procedure and inherits its delimiter");
        var parser=new SqlScript(kind);
        parser.Feed("DELIMITER\t"+delimiter);
        var current=selected.Split("\r\n").SelectMany(parser.Feed).Single();
        check(current.Sql==batches[1].Sql && SqlScript.SelectionDelimiter(text,text.IndexOf("CALL update",StringComparison.Ordinal))==";","selection executes the same batch and resets the delimiter afterwards");
        var large=new SqlScript(kind);
        large.Feed("DELIMITER //");
        large.Feed("CREATE PROCEDURE p() BEGIN");
        for(int i=0;i<15000;i++)large.Feed("SET @n = @n + 1; -- //");
        check(large.Feed("END//").Single().Sql.EndsWith("END"),"long MySQL routine stays intact across 15000 lines");
        await using var db=DbProviderFactory.Create(new(){Kind=kind});
        check(new TableFilter(false,[new("tenant_code",FilterOp.Equal,"000004")]).Build(db,kind,[new("tenant_code","varchar(32)",true,false,"","")])
            =="`tenant_code` = '000004'","MySQL equality preserves leading zeros with a coercible UTF8 literal");
        check(DataValues.Literal("全矿井AI视频分析平台",kind)=="'全矿井AI视频分析平台'"
            && DataValues.Literal("O'Brien",kind)=="'O''Brien'"
            && DataValues.Literal("",kind)=="''"
            && DataValues.Literal("a\\b",kind)=="X'615C62'","MySQL copy literals stay readable and escape quotes safely");
    }

    public static async Task CheckDatabase(IDbProvider db,string database,CancellationToken ct)
    {
        const DatabaseKind kind=DatabaseKind.MySQL;
        var table=new DbObject(database,"","example","表");
        await db.QueryAsync("CREATE TABLE example(id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT PRIMARY KEY COMMENT 'owner''s ID',tenant_code VARCHAR(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL DEFAULT '000004',note VARCHAR(32) DEFAULT NULL,marker VARCHAR(32) DEFAULT 'NULL')",1,ct);
        foreach(string name in Tables.Skip(1))
            await db.QueryAsync($"CREATE TABLE {db.Quote(name)}(id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY)",1,ct);
        await db.QueryAsync("INSERT INTO example (tenant_code) VALUES ('000004'), ('4'), ('中文%_')",1,ct);
        var columns=await db.ColumnsAsync(table,ct);
        foreach(var (op,value) in new[]{(FilterOp.Equal,"000004"),(FilterOp.Contains,"中文%_"),(FilterOp.In,"000004,000009")}){
            var where=new TableFilter(false,[new("tenant_code",op,value)]).Build(db,kind,columns);
            var result=await db.QueryAsync(db.BuildBrowse(table,columns,where,0,20).Sql,20,ct);
            if(result.Rows.Count!=1 || result.Rows[0][1]?.ToString()!=value.Split(',')[0])throw new Exception("filter mismatch "+op);
        }
        for(int i=0;i<2;i++){
            var outcomes=await ScriptRunner.RunAsync(db,new StringReader(ProcedureScript),kind,false,500,null,ct,true);
            if(outcomes.FirstOrDefault(o=>o.Error!=null) is {} error)throw new Exception($"Batch {error.Batch}: {error.Error}");
            if(outcomes.Count!=5 || outcomes[^1].Results.Last().Rows.Count!=0 ||
                outcomes[2].Results.Count(r=>r.Columns.Contains("progress"))!=(i==0?Tables.Length:0))throw new Exception("migration result mismatch");
        }
        columns=await db.ColumnsAsync(table,ct);
        var id=columns.Single(c=>c.Name=="id");
        if(!id.Type.Contains("unsigned",StringComparison.OrdinalIgnoreCase)||id.IsIdentity||id.Comment!="owner's ID")throw new Exception("column metadata mismatch");
        var signed=(await db.ColumnsAsync(table with{Name=Tables[1]},ct)).Single();
        if(signed.Type.Contains("unsigned",StringComparison.OrdinalIgnoreCase)||signed.IsIdentity)throw new Exception("signed ID changed");
        var fields=columns.Select(FieldDefinition.FromColumn).ToList();
        fields[1].Type="VARCHAR(64)";fields[1].Comment="租户编码";
        fields[2].Comment="备注";
        fields[3].Nullable=false;
        await db.QueryAsync(TableDesign.Build(db,kind,table,fields,columns),1,ct);
        var updated=(await db.ColumnsAsync(table,ct))[1];
        if(updated.Collation!="utf8mb4_unicode_ci" || updated.Comment!="租户编码" || updated.Default!=columns[1].Default)
            throw new Exception("designer changed default or collation, or lost the comment");
        await db.QueryAsync("INSERT INTO example(id) VALUES (99)",1,ct);
        var row=(await db.QueryAsync("SELECT tenant_code,note,marker FROM example WHERE id=99",1,ct)).Rows.Single();
        if(row[0]?.ToString()!="000004" || row[1] is not null || row[2]?.ToString()!="NULL")throw new Exception("designer did not preserve string and NULL defaults");
    }
}
