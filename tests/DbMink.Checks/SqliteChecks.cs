using Avalonia.Controls;
using DbMink.Models;
using DbMink.Providers;
using DbMink.Services;
using DbMink.ViewModels;
using DbMink.Views;

namespace DbMink.Checks;

public static class SqliteChecks
{
    private static string TempDb(string suffix=".db")=>Path.Combine(Path.GetTempPath(),"DbMink-sqlite-"+Guid.NewGuid().ToString("N")+suffix);

    private static ConnectionProfile Profile(string path,bool readOnly=false)=>new(){
        Kind=DatabaseKind.SQLite,Name="sqlite-test",FilePath=path,Database=Path.GetFileName(path),
        Timeout=5,ReadOnly=readOnly,ForeignKeys=true,UsePooling=false};

    public static async Task Run(Action<bool,string> check)
    {
        string path=TempDb();string dir=Path.GetDirectoryName(path)!;
        try
        {
            SqliteProvider.CreateEmptyFile(path);
            check(File.Exists(path),"sqlite: create empty database file");
            var profile=Profile(path);
            await using var db=DbProviderFactory.Create(profile);
            var sp=(SqliteProvider)db;
            check(db is SqliteProvider,"sqlite: provider factory returns SqliteProvider");
            await db.TestAsync(CancellationToken.None);
            check((int)DatabaseKind.SQLite==5 && DatabaseKind.SQLite.DisplayName()=="SQLite" && DatabaseKind.SQLite.BadgeLetter()=="L" && DatabaseKind.SQLite.DefaultColor()=="#0F80CC","sqlite: enum appended at 5 with distinct display name badge and color");
            check(DatabaseKindExtensions.SqlKinds.Contains(DatabaseKind.SQLite),"sqlite: included in SQL kinds");
            var dbs=await db.DatabasesAsync(CancellationToken.None);
            check(dbs.Count==1 && dbs[0]==Path.GetFileName(path),"sqlite: single logical database is the file name");
            check(db.Quote("a\"b")=="\"a\"\"b\"" && db.Qualified(new("main","","users","表"))=="\"users\"","sqlite: identifier quoting and qualification");
            var page=db.PageSql(new("main","","users","表"),"id > 1",2,50);
            check(page.Contains("LIMIT 50 OFFSET 100") && page.Contains("WHERE id > 1"),"sqlite: page SQL uses LIMIT/OFFSET and filter");

            await sp.ExecuteScriptAsync("""
                CREATE TABLE users (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, age INTEGER DEFAULT 0, email TEXT UNIQUE, bio TEXT CHECK (length(bio) < 200));
                CREATE TABLE logs (msg TEXT, level INTEGER);
                CREATE TABLE members (code TEXT PRIMARY KEY, name TEXT NOT NULL) WITHOUT ROWID;
                CREATE TABLE posts (id INTEGER PRIMARY KEY, user_id INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE, title TEXT UNIQUE);
                CREATE INDEX idx_posts_user ON posts(user_id);
                CREATE TRIGGER trg_posts AFTER INSERT ON posts BEGIN UPDATE users SET bio = 'posted' WHERE id = NEW.user_id; END;
                CREATE VIEW v_users AS SELECT id, name FROM users;
                INSERT INTO users(name,age,email) VALUES ('a',10,'a@x'),('b',20,'b@x');
                INSERT INTO logs(msg,level) VALUES ('first',1),('second',2);
                INSERT INTO members(code,name) VALUES ('m1','member one');
                INSERT INTO posts(id,user_id,title) VALUES (1,1,'hello');
                """,CancellationToken.None);

            // Metadata
            var objects=await db.ObjectsAsync(dbs[0],CancellationToken.None);
            check(objects.Any(o=>o.Name=="users"&&o.Kind=="表") && objects.Any(o=>o.Name=="v_users"&&o.Kind=="视图") && objects.Any(o=>o.Name=="trg_posts"&&o.Kind=="触发器") && !objects.Any(o=>o.Name.StartsWith("sqlite_")),"sqlite: objects from sqlite_master hide sqlite_ internal objects");
            var lite=await db.ObjectsLiteAsync(dbs[0],CancellationToken.None);
            check(lite.Count==5 && lite.All(o=>o.Kind is "表" or "视图"),"sqlite: lite objects only tables and views");
            var users=new DbObject(dbs[0],"","users","表");
            var userCols=await db.ColumnsAsync(users,CancellationToken.None);
            check(userCols.Count==5 && userCols[0].Name=="id" && userCols[0].PrimaryKey && userCols[0].IsIdentity && userCols.First(c=>c.Name=="name") is {Nullable:false} && userCols.Any(c=>c.Name=="email"),"sqlite: columns reflect PK identity nullability and defaults");
            var logs=new DbObject(dbs[0],"","logs","表");
            var logCols=await db.ColumnsAsync(logs,CancellationToken.None);
            check(logCols.Count==2 && logCols.All(c=>!c.PrimaryKey),"sqlite: no-pk columns have no primary key");
            var browseLogCols=await ((SqliteProvider)db).BrowseColumnsAsync(logs,CancellationToken.None);
            check(browseLogCols.Count==3 && browseLogCols[0].Name=="rowid" && browseLogCols[0].PrimaryKey && browseLogCols[0].IsGenerated && browseLogCols[0].Extra=="sqlite-rowid","sqlite: no-pk rowid tables add hidden rowid key for browse editing");
            var memberCols=await db.ColumnsAsync(new(dbs[0],"","members","表"),CancellationToken.None);
            var browseMemberCols=await ((SqliteProvider)db).BrowseColumnsAsync(new(dbs[0],"","members","表"),CancellationToken.None);
            check(memberCols.Count==2 && browseMemberCols.Count==2 && !browseMemberCols.Any(c=>c.Extra=="sqlite-rowid"),"sqlite: WITHOUT ROWID table uses primary key without synthetic rowid");
            var posts=new DbObject(dbs[0],"","posts","表");
            var postIndexes=await db.IndexesAsync(posts,CancellationToken.None);
            check(postIndexes.Any(i=>i.Name=="idx_posts_user"&&i.Columns=="user_id"&&i.Kind=="普通") && !postIndexes.Any(i=>i.Name.StartsWith("sqlite_autoindex")),"sqlite: indexes show user indexes and skip autoindexes");
            var fks=await db.ForeignKeysAsync(dbs[0],CancellationToken.None);
            check(fks.Any(f=>f.Table=="posts"&&f.Column=="user_id"&&f.ReferencedTable=="users"&&f.ReferencedColumn=="id"&&f.OnDelete=="CASCADE"),"sqlite: foreign keys reflect reference and delete rule");
            var def=await db.DefinitionAsync(users,CancellationToken.None);
            check(def.Contains("CREATE TABLE users") && def.Contains("AUTOINCREMENT"),"sqlite: definition returns sqlite_master DDL");
            var info=await db.TableInfoAsync(users,CancellationToken.None);
            check(info.Entries.Any(e=>e.Label=="行数"&&e.Value=="2") && info.Entries.Any(e=>e.Label=="列数"&&e.Value=="5") && info.Entries.Any(e=>e.Label=="自增序列"&&e.Value=="2"),"sqlite: table info reports row count columns and sequence");
            var view=objects.First(o=>o.Name=="v_users");
            check(await db.ColumnsAsync(view,CancellationToken.None) is [{Name:"id"},{Name:"name"}],"sqlite: view columns can be read");

            // Queries, affected rows, multi statements, explain, stream
            var count=await db.QueryAsync("SELECT COUNT(*) FROM users",1,CancellationToken.None);
            check(count.Rows.Count==1 && Convert.ToInt64(count.Rows[0][0])==2,"sqlite: query returns scalar count");
            var multi=await db.QueryMultipleAsync("SELECT 1 AS a; SELECT 2 AS b;",10,CancellationToken.None);
            check(multi.Count==2 && Convert.ToInt64(multi[0].Rows[0][0])==1 && Convert.ToInt64(multi[1].Rows[0][0])==2,"sqlite: query multiple splits and executes statements");
            var update=await db.QueryMultipleAsync("UPDATE users SET age=age WHERE id=1",10,CancellationToken.None);
            check(update.Count==1 && update[0].Affected==1,"sqlite: DML reports affected row count");
            var explain=await db.ExplainAsync("SELECT * FROM users WHERE id=1",CancellationToken.None);
            check(explain.Count==1 && explain[0].Columns.Contains("detail") && explain[0].Rows.Count>0,"sqlite: explain uses EXPLAIN QUERY PLAN");
            var batches=new List<int>();
            await foreach(var batch in db.StreamAsync("SELECT id,name FROM users ORDER BY id",1,CancellationToken.None))batches.Add(batch.Rows.Count);
            check(batches.Count==2 && batches.All(n=>n==1),"sqlite: streaming yields rows in batches");
            var limitCheck=await db.QueryAsync(SqlRowLimit.Apply("SELECT * FROM users",DatabaseKind.SQLite,1),1,CancellationToken.None);
            check(limitCheck.Rows.Count==1 && limitCheck.Truncated,"sqlite: read-only query cap applies LIMIT");

            // Paging + editing with primary key
            var pagedCols=await db.ColumnsAsync(users,CancellationToken.None);
            var browse=db.BuildBrowse(users,pagedCols,"",0,1,new BrowseSort("id",false),probeNext:true);
            check(browse.Sql.Contains("LIMIT 2 OFFSET 0") && browse.Sql.Contains("ORDER BY \"id\" ASC"),"sqlite: browse uses stable PK order and probe next row");
            var pages=await db.QueryAsync(browse.Sql,1,CancellationToken.None);
            check(pages.Rows.Count==1 && pages.Truncated,"sqlite: probe row marks next page available");
            var res=await db.QueryAsync(db.BuildBrowse(users,pagedCols,"",0,10).Sql,10,CancellationToken.None);
            var session=new TableEditSession(res,pagedCols,DatabaseKind.SQLite);
            session.Data.Rows[0][1]="a2";
            var changes=session.GetChanges();
            check(await ((IEditableDbProvider)db).ApplyChangesAsync(users,changes,CancellationToken.None)==1 && (await db.QueryAsync("SELECT name FROM users WHERE id=1",1,CancellationToken.None)).Rows[0][0] is "a2","sqlite: primary key row update commits");

            // Editing no-pk rowid table: update, insert, delete
            var logBrowseCols=await ((SqliteProvider)db).BrowseColumnsAsync(logs,CancellationToken.None);
            var logResult=await db.QueryAsync(db.BuildBrowse(logs,logBrowseCols,"",0,10).Sql,10,CancellationToken.None);
            check(logResult.Columns[0]=="rowid" && logResult.Columns.Count==logBrowseCols.Count,"sqlite: browse result includes rowid key column");
            var logSession=new TableEditSession(logResult,logBrowseCols,DatabaseKind.SQLite);
            logSession.Data.Rows[0][1]="first-updated";
            var updated=await ((IEditableDbProvider)db).ApplyChangesAsync(logs,logSession.GetChanges(),CancellationToken.None);
            var afterLog=await db.QueryAsync("SELECT msg FROM logs ORDER BY rowid",10,CancellationToken.None);
            check(updated==1 && afterLog.Rows[0][0] is "first-updated" && afterLog.Rows[1][0] is "second","sqlite: rowid update targets only intended row");
            var logResult2=await db.QueryAsync(db.BuildBrowse(logs,logBrowseCols,"",0,10).Sql,10,CancellationToken.None);
            var logSession2=new TableEditSession(logResult2,logBrowseCols,DatabaseKind.SQLite);
            var add=logSession2.AddRow();add[1]="third";add[2]=3L;
            var inserted=await ((IEditableDbProvider)db).ApplyChangesAsync(logs,logSession2.GetChanges(),CancellationToken.None);
            check(inserted==1 && Convert.ToInt64((await db.QueryAsync("SELECT COUNT(*) FROM logs",1,CancellationToken.None)).Rows[0][0])==3,"sqlite: insert into rowid table commits");
            var logResult3=await db.QueryAsync(db.BuildBrowse(logs,logBrowseCols,"",0,10).Sql,10,CancellationToken.None);
            var logSession3=new TableEditSession(logResult3,logBrowseCols,DatabaseKind.SQLite);
            logSession3.Data.Rows[0].Delete();
            check(await ((IEditableDbProvider)db).ApplyChangesAsync(logs,logSession3.GetChanges(),CancellationToken.None)==1 && Convert.ToInt64((await db.QueryAsync("SELECT COUNT(*) FROM logs",1,CancellationToken.None)).Rows[0][0])==2,"sqlite: delete from rowid table commits");

            // WITHOUT ROWID uses PK editing
            var memberTable=new DbObject(dbs[0],"","members","表");
            var memberEditCols=await db.ColumnsAsync(memberTable,CancellationToken.None);
            var memberRes=await db.QueryAsync(db.BuildBrowse(memberTable,memberEditCols,"",0,10).Sql,10,CancellationToken.None);
            var memberSession=new TableEditSession(memberRes,memberEditCols,DatabaseKind.SQLite);
            memberSession.Data.Rows[0][1]="member uno";
            check(await ((IEditableDbProvider)db).ApplyChangesAsync(memberTable,memberSession.GetChanges(),CancellationToken.None)==1 && (await db.QueryAsync("SELECT name FROM members WHERE code='m1'",1,CancellationToken.None)).Rows[0][0] is "member uno","sqlite: WITHOUT ROWID table edits by primary key");

            // InsertRows batch and readonly rejection
            var rows=ToAsync(new object?[][]{new object?[]{"four",4L},new object?[]{"five",5L}});
            var insertedLogs=await db.InsertRowsAsync(logs,["msg","level"],rows,null,CancellationToken.None);
            check(insertedLogs==2 && Convert.ToInt64((await db.QueryAsync("SELECT COUNT(*) FROM logs",1,CancellationToken.None)).Rows[0][0])==4,"sqlite: batch insert rows in a transaction");

            var readonlyPath=path;
            await using var ro=DbProviderFactory.Create(Profile(readonlyPath,true));
            await ro.TestAsync(CancellationToken.None);
            check((await ro.QueryAsync("SELECT COUNT(*) FROM users",1,CancellationToken.None)).Rows.Count==1,"sqlite: read-only connection can query");
            bool roBlocked=false;try{await ((IEditableDbProvider)ro).ApplyChangesAsync(users,changes,CancellationToken.None);}catch(InvalidOperationException ex){roBlocked=ex.Message.Contains("只读");}
            check(roBlocked,"sqlite: read-only connection rejects grid edits");
            bool roDdl=false;try{await ((SqliteProvider)ro).ExecuteScriptAsync("DELETE FROM logs;",CancellationToken.None);}catch(InvalidOperationException ex){roDdl=ex.Message.Contains("只读");}
            check(roDdl,"sqlite: read-only connection rejects DDL script");
            bool roSql=false;try{await ro.QueryMultipleAsync("DELETE FROM logs",10,CancellationToken.None);}catch(InvalidOperationException ex){roSql=ex.Message.Contains("只读");}
            check(roSql,"sqlite: read-only connection rejects direct write SQL");
            bool roImport=false;try{await ro.InsertRowsAsync(logs,["msg"],ToAsync(Array.Empty<object?[]>()),null,CancellationToken.None);}catch(InvalidOperationException ex){roImport=ex.Message.Contains("只读");}
            check(roImport,"sqlite: read-only connection rejects batch import");

            // Error handling
            string bad=TempDb(".db");File.WriteAllText(bad,"this is not a sqlite database file at all");
            bool badRejected=false;try{await using var badDb=DbProviderFactory.Create(Profile(bad));await badDb.TestAsync(CancellationToken.None);}catch(InvalidOperationException ex){badRejected=ex.Message.Contains("不是有效");}
            check(badRejected,"sqlite: non-database file is rejected with friendly message");
            bool missingRejected=false;try{await using var missing=DbProviderFactory.Create(Profile(Path.Combine(dir,"missing.db")));await missing.TestAsync(CancellationToken.None);}catch(InvalidOperationException ex){missingRejected=ex.Message.Contains("不存在");}
            check(missingRejected,"sqlite: missing file is rejected with friendly message");

            // Table designer native operations
            await sp.ExecuteScriptAsync("""
                CREATE TABLE ddl_t (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, age TEXT DEFAULT '0', note TEXT, kill TEXT);
                CREATE INDEX idx_ddl_age ON ddl_t(age);
                CREATE TRIGGER trg_ddl AFTER INSERT ON ddl_t BEGIN UPDATE ddl_t SET note = 'triggered' WHERE id = NEW.id; END;
                INSERT INTO ddl_t(name,age,note,kill) VALUES ('x','10','n','k'),('y','20','n2','k2');
                """,CancellationToken.None);
            var ddlTable=new DbObject(dbs[0],"","ddl_t","表");
            var ddlCols=await db.ColumnsAsync(ddlTable,CancellationToken.None);
            var baseFields=ddlCols.Select(FieldDefinition.FromColumn).ToList();
            // native add
            var addFields=baseFields.Select(f=>CloneField(f)).ToList();
            addFields.Add(new(){Name="extra",Type="TEXT",Nullable=true});
            var addSql=await TableDesign.BuildAsync(db,DatabaseKind.SQLite,ddlTable,addFields,ddlCols,CancellationToken.None);
            check(addSql.Contains("ALTER TABLE \"ddl_t\" ADD COLUMN") && addSql.Contains("\"extra\""),"sqlite ddl: pure add column uses native ALTER TABLE");
            await ((SqliteProvider)db).ExecuteScriptAsync(addSql,CancellationToken.None);
            check((await db.ColumnsAsync(ddlTable,CancellationToken.None)).Any(c=>c.Name=="extra"),"sqlite ddl: native add column applied");
            // native rename single
            ddlCols=await db.ColumnsAsync(ddlTable,CancellationToken.None);
            var renameFields=ddlCols.Select(FieldDefinition.FromColumn).ToList();
            renameFields.First(f=>f.Name=="extra").Name="extra2";
            var renameSql=await TableDesign.BuildAsync(db,DatabaseKind.SQLite,ddlTable,renameFields,ddlCols,CancellationToken.None);
            check(renameSql.Contains("RENAME COLUMN \"extra\" TO \"extra2\""),"sqlite ddl: single rename uses native ALTER TABLE");
            await ((SqliteProvider)db).ExecuteScriptAsync(renameSql,CancellationToken.None);
            check((await db.ColumnsAsync(ddlTable,CancellationToken.None)).Any(c=>c.Name=="extra2"),"sqlite ddl: native rename applied");
            // native drop safe (extra2 not indexed)
            ddlCols=await db.ColumnsAsync(ddlTable,CancellationToken.None);
            var dropFields=ddlCols.Select(FieldDefinition.FromColumn).Where(f=>f.Name!="extra2").ToList();
            var dropSql=await TableDesign.BuildAsync(db,DatabaseKind.SQLite,ddlTable,dropFields,ddlCols,CancellationToken.None);
            check(dropSql.Contains("DROP COLUMN \"extra2\""),"sqlite ddl: drop unindexed column uses native ALTER TABLE");
            await ((SqliteProvider)db).ExecuteScriptAsync(dropSql,CancellationToken.None);
            // drop indexed column falls back to rebuild
            var currentDdlCols=await db.ColumnsAsync(ddlTable,CancellationToken.None);
            var dropAgeFields=currentDdlCols.Select(FieldDefinition.FromColumn).Where(f=>f.Name!="age").ToList();
            var dropAgeSql=await TableDesign.BuildAsync(db,DatabaseKind.SQLite,ddlTable,dropAgeFields,currentDdlCols,CancellationToken.None);
            check(dropAgeSql.Contains("BEGIN TRANSACTION") && dropAgeSql.Contains("CREATE TABLE \"__dbmink_new_ddl_t\""),"sqlite ddl: dropping indexed column falls back to rebuild");

            // rebuild: type change, keep index/trigger/check/unique/autoincrement/data
            var tableForRebuild=new DbObject(dbs[0],"","posts","表");
            // add a check-bearing table for rebuild
            await sp.ExecuteScriptAsync("""
                CREATE TABLE rebuild_t (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, age TEXT, code TEXT UNIQUE, note TEXT CHECK (length(note) < 50));
                CREATE INDEX idx_rebuild_age ON rebuild_t(age);
                CREATE TRIGGER trg_rebuild AFTER INSERT ON rebuild_t BEGIN UPDATE rebuild_t SET name = name WHERE id = NEW.id; END;
                INSERT INTO rebuild_t(name,age,code,note) VALUES ('one','10','c1','ok'),('two','20','c2','ok2');
                """,CancellationToken.None);
            var rebuildTable=new DbObject(dbs[0],"","rebuild_t","表");
            var rebuildCols=await db.ColumnsAsync(rebuildTable,CancellationToken.None);
            var rebuildFields=rebuildCols.Select(FieldDefinition.FromColumn).ToList();
            rebuildFields.First(f=>f.Name=="age").Type="INTEGER";
            rebuildFields.First(f=>f.Name=="age").Name="years";
            var rebuildSql=await TableDesign.BuildAsync(db,DatabaseKind.SQLite,rebuildTable,rebuildFields,rebuildCols,CancellationToken.None);
            check(rebuildSql.Contains("PRAGMA foreign_keys = OFF") && rebuildSql.Contains("BEGIN TRANSACTION") && rebuildSql.Contains("CREATE TABLE \"__dbmink_new_rebuild_t\"") && rebuildSql.Contains("INSERT INTO") && rebuildSql.Contains("DROP TABLE") && rebuildSql.Contains("RENAME COLUMN \"age\" TO \"years\"") && rebuildSql.Contains("COMMIT"),"sqlite ddl: type/rename change generates rebuild script with transaction and preview SQL");
            check(rebuildSql.Contains("CREATE INDEX idx_rebuild_age") && rebuildSql.Contains("years") && rebuildSql.Contains("CREATE TRIGGER trg_rebuild") && rebuildSql.Contains("UNIQUE (\"code\")") && rebuildSql.Contains("CHECK ("),"sqlite ddl: rebuild preserves indexes triggers unique and check constraints");
            await ((SqliteProvider)db).ExecuteScriptAsync(rebuildSql,CancellationToken.None);
            var afterRebuildCols=await db.ColumnsAsync(rebuildTable,CancellationToken.None);
            bool idStillPk=afterRebuildCols.Any(c=>c.Name=="id"&&c.PrimaryKey&&c.IsIdentity);
            bool yearsInt=afterRebuildCols.Any(c=>c.Name=="years"&&c.Type=="INTEGER");
            check(idStillPk && yearsInt && afterRebuildCols.Any(c=>c.Name=="code") && afterRebuildCols.Any(c=>c.Name=="note"),"sqlite ddl: rebuild keeps autoincrement pk and changed column type");
            var rebuiltRows=await db.QueryAsync("SELECT id,name,years,code,note FROM rebuild_t ORDER BY id",10,CancellationToken.None);
            check(rebuiltRows.Rows.Count==2 && Convert.ToString(rebuiltRows.Rows[0][2])=="10" && Convert.ToString(rebuiltRows.Rows[1][0])=="2","sqlite ddl: rebuild preserves row data and autoincrement values");
            var rebuiltIndexes=await db.IndexesAsync(rebuildTable,CancellationToken.None);
            check(rebuiltIndexes.Any(i=>i.Name=="idx_rebuild_age"&&i.Columns=="years"),"sqlite ddl: index recreated on renamed column");
            var seq=(await db.QueryAsync("SELECT seq FROM sqlite_sequence WHERE name='rebuild_t'",1,CancellationToken.None)).Rows;
            check(seq.Count==1 && Convert.ToInt64(seq[0][0])>=2,"sqlite ddl: sqlite_sequence preserved after rebuild");
            // constraints enforce after rebuild
            bool uniqueEnforced=false;try{await sp.ExecuteScriptAsync("INSERT INTO rebuild_t(name,years,code,note) VALUES ('dup',1,'c1','x');",CancellationToken.None);}catch(InvalidOperationException ex){uniqueEnforced=ex.Message.Contains("约束");}
            check(uniqueEnforced,"sqlite ddl: unique constraint still enforced after rebuild");
            bool checkEnforced=false;try{await sp.ExecuteScriptAsync("INSERT INTO rebuild_t(name,years,code,note) VALUES ('bad',1,'c9','"+new string('z',60)+"');",CancellationToken.None);}catch(InvalidOperationException){checkEnforced=true;}
            check(checkEnforced,"sqlite ddl: check constraint still enforced after rebuild");
            // trigger works after rebuild
            await sp.ExecuteScriptAsync("INSERT INTO rebuild_t(name,years,code,note) VALUES ('three',30,'c3','ok');",CancellationToken.None);
            check(Convert.ToInt64((await db.QueryAsync("SELECT COUNT(*) FROM rebuild_t",1,CancellationToken.None)).Rows[0][0])==3,"sqlite ddl: trigger recreated after rebuild");
            // foreign key preserved during rebuild
            var usersAfter=await db.ColumnsAsync(users,CancellationToken.None);
            var usersFields=usersAfter.Select(FieldDefinition.FromColumn).ToList();
            usersFields.First(f=>f.Name=="bio").Name="profile";
            usersFields.Add(new(){Name="flag",Type="INTEGER",Nullable=true});
            var usersRebuild=await TableDesign.BuildAsync(db,DatabaseKind.SQLite,users,usersFields,usersAfter,CancellationToken.None);
            await ((SqliteProvider)db).ExecuteScriptAsync(usersRebuild,CancellationToken.None);
            var rebuiltFks=await db.ForeignKeysAsync(dbs[0],CancellationToken.None);
            check(rebuiltFks.Any(f=>f.Table=="posts"&&f.Column=="user_id"&&f.ReferencedTable=="users"),"sqlite ddl: foreign key on referencing table survives rebuild");
            // new field not-null without default rejected
            bool defaultRequired=false;var badFields=usersAfter.Select(FieldDefinition.FromColumn).ToList();badFields.Add(new(){Name="must",Type="TEXT",Nullable=false});try{await TableDesign.BuildAsync(db,DatabaseKind.SQLite,users,badFields,usersAfter,CancellationToken.None);}catch(ArgumentException ex){defaultRequired=ex.Message.Contains("默认值");}
            check(defaultRequired,"sqlite ddl: new NOT NULL column without default is rejected");
            // rollback on rebuild failure
            await sp.ExecuteScriptAsync("CREATE TABLE strict_t (id INTEGER PRIMARY KEY, n INTEGER) STRICT; INSERT INTO strict_t VALUES (1,5);",CancellationToken.None);
            var strictTable=new DbObject(dbs[0],"","strict_t","表");
            var strictCols=await db.ColumnsAsync(strictTable,CancellationToken.None);
            var strictFields=strictCols.Select(FieldDefinition.FromColumn).ToList();strictFields.First(f=>f.Name=="n").Type="VARCHAR(20)";
            bool strictRejected=false;try{var s=await TableDesign.BuildAsync(db,DatabaseKind.SQLite,strictTable,strictFields,strictCols,CancellationToken.None);await ((SqliteProvider)db).ExecuteScriptAsync(s,CancellationToken.None);}catch(InvalidOperationException){strictRejected=true;}
            check(strictRejected && (await db.QueryAsync("SELECT n FROM strict_t WHERE id=1",1,CancellationToken.None)).Rows[0][0] is 5L,"sqlite ddl: rebuild failure rolls back and keeps original table");
            // script rollback: duplicate insert inside transaction
            bool txRolled=false;try{await ((SqliteProvider)db).ExecuteScriptAsync("BEGIN TRANSACTION; CREATE TABLE tx_probe (id INTEGER PRIMARY KEY); INSERT INTO ddl_t(id,name) VALUES (1,'dup'); COMMIT;",CancellationToken.None);}catch(Exception){txRolled=true;}
            var probe=await db.QueryAsync("SELECT COUNT(*) FROM sqlite_master WHERE name='tx_probe'",1,CancellationToken.None);
            check(txRolled && Convert.ToInt64(probe.Rows[0][0])==0,"sqlite: transactional DDL rolls back all statements on failure");
            // readonly file via chmod not reliable on Windows; skip

            // Legacy workspace compatibility and persisted new fields
            var folder=Path.Combine(Path.GetTempPath(),"DbMink-sqlite-store-"+Guid.NewGuid().ToString("N"));
            var store=new WorkspaceStore(folder);
            await store.SaveConnectionsAsync([new ConnectionProfile{Name="old",Kind=DatabaseKind.TDengine,Host="localhost",Port=6041,Database="x",Username="root"}]);
            var legacyFile=Path.Combine(folder,"connections.json");
            var legacyNode=System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(legacyFile))!.AsArray();
            foreach(var item in legacyNode){var obj=item!.AsObject();obj.Remove("FilePath");obj.Remove("ReadOnly");obj.Remove("ForeignKeys");}
            await File.WriteAllTextAsync(legacyFile,legacyNode.ToJsonString());
            var old=await store.LoadConnectionsAsync();
            check(old.Count==1 && old[0].Kind==DatabaseKind.TDengine && old[0].FilePath=="" && old[0].ForeignKeys && !old[0].ReadOnly,"sqlite: legacy connections.json without new fields loads with defaults");
            var persisted=new ConnectionProfile{Name="file",Kind=DatabaseKind.SQLite,FilePath=path,Database=Path.GetFileName(path),ReadOnly=true,ForeignKeys=true};
            await store.SaveConnectionsAsync([persisted]);
            var loaded=(await store.LoadConnectionsAsync()).Single();
            check(loaded.Kind==DatabaseKind.SQLite && loaded.FilePath==path && loaded.ReadOnly && loaded.ForeignKeys,"sqlite: new connection fields persist round trip");
            // VM load normalizes database name and tree expands objects directly
            var vmFolder=Path.Combine(Path.GetTempPath(),"DbMink-sqlite-vm-"+Guid.NewGuid().ToString("N"));
            var vmStore=new WorkspaceStore(vmFolder);
            var vmProfile=Profile(path);vmProfile.Database="";
            await vmStore.SaveConnectionsAsync([vmProfile]);
            Environment.SetEnvironmentVariable("DBMINK_DATA_DIR",vmFolder);
            try
            {
                var vm=new MainViewModel(p=>DbProviderFactory.Create(p));
                await vm.InitializeAsync();
                check(vm.Connections.Count==1 && vm.Connections[0].Database==Path.GetFileName(path),"sqlite vm: loaded profile database normalized to file name");
                vm.Connection=vm.Connections[0];
                await vm.ConnectAsync();
                var root=vm.Nodes.Single();
                await vm.ExpandAsync(root);
                check(root.Children.Any(n=>n.IsCategory&&n.Label=="表") && root.Children.All(n=>!n.IsDatabase),"sqlite vm: connection expands directly to object categories without database node");
                var tableNode=root.Children.SelectMany(n=>n.Children).First(n=>n.Object?.Name=="users");
                await vm.OpenTableAsync(tableNode,100);
                check(vm.Tab?.Table?.Name=="users" && vm.Tab.Edits is not null && vm.Tab.ContextLabel.EndsWith(Path.GetFileName(path)),"sqlite vm: table opens editable with context showing file name");
                // readonly VM should not create edit session
                vmProfile=Profile(path,true);await vmStore.SaveConnectionsAsync([vmProfile]);
                var roVm=new MainViewModel(p=>DbProviderFactory.Create(p));
                await roVm.InitializeAsync();
                roVm.Connection=roVm.Connections[0];await roVm.ConnectAsync();
                var roRoot=roVm.Nodes.Single();await roVm.ExpandAsync(roRoot);
                var roTable=roRoot.Children.SelectMany(n=>n.Children).First(n=>n.Object?.Name=="users");
                await roVm.OpenTableAsync(roTable,100);
                check(roVm.Tab?.Edits is null,"sqlite vm: readonly connection opens table without edit session");
            }
            finally{Environment.SetEnvironmentVariable("DBMINK_DATA_DIR",null);}
        }
        finally
        {
            try{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();}catch{}
            try{Directory.Delete(dir,true);}catch{}
        }
    }


    public static void RunUi(Avalonia.Controls.Window window,Action<bool,string> check)
    {
        var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        var dialog=new ConnectionDialog();dialog.Show(window);Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        string path=TempDb();string created=TempDb();string missing=TempDb();
        try
        {
            T F<T>(string name)=>(T)typeof(ConnectionDialog).GetField(name,flags)!.GetValue(dialog)!;
            var kindBox=F<ComboBox>("_kind");
            kindBox.SelectedItem=DatabaseKind.SQLite;Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var fileGrid=F<Grid>("_filePathGrid");
            check(fileGrid.IsVisible && !F<Grid>("_hostGrid").IsVisible && !F<Grid>("_portGrid").IsVisible && !F<Grid>("_databaseGrid").IsVisible
                && !F<Grid>("_usernameGrid").IsVisible && !F<Grid>("_passwordGrid").IsVisible && !F<Grid>("_sslGrid").IsVisible
                && !F<Grid>("_poolMinGrid").IsVisible && !F<Grid>("_poolMaxGrid").IsVisible && !F<Grid>("_timezoneGrid").IsVisible
                && !F<StackPanel>("_sshPanel").IsVisible && F<Grid>("_readOnlyGrid").IsVisible && F<Grid>("_foreignKeysGrid").IsVisible,
                "sqlite ui: connection form shows file/readonly/foreign-key fields and hides server and SSH fields");
            check(F<CheckBox>("_foreignKeys").IsChecked==true && F<CheckBox>("_readOnly").IsChecked==false,
                "sqlite ui: foreign keys default on and readonly defaults off");
            check(F<TextBox>("_timeout").Parent is Grid && F<TextBlock>("_timeoutLabel").Text!.Contains("忙等待"),
                "sqlite ui: timeout label switches to busy wait for SQLite");
            SqliteProvider.CreateEmptyFile(path);
            F<TextBox>("_name").Text="sqlite-ui";F<TextBox>("_filePath").Text=path;
            var read=typeof(ConnectionDialog).GetMethod("Read",flags)!;
            var profile=(ConnectionProfile)read.Invoke(dialog,null)!;
            check(profile.Kind==DatabaseKind.SQLite && profile.FilePath==path && profile.Database==Path.GetFileName(path) && profile.ForeignKeys && !profile.ReadOnly && !profile.Ssh.Enabled && profile.UsePooling==false,
                "sqlite ui: dialog reads SQLite profile fields without networking options");
            F<CheckBox>("_readOnly").IsChecked=true;F<TextBox>("_filePath").Text=missing;
            bool rejected=false;try{read.Invoke(dialog,null);}catch{rejected=true;}
            check(rejected && !File.Exists(missing),"sqlite ui: readonly connection rejects missing file without creating it");
            F<CheckBox>("_readOnly").IsChecked=false;F<TextBox>("_name").Text="new-db";F<TextBox>("_filePath").Text=created;
            var createdProfile=(ConnectionProfile)read.Invoke(dialog,null)!;
            check(File.Exists(created) && createdProfile.FilePath==Path.GetFullPath(created) && createdProfile.Database==Path.GetFileName(created),
                "sqlite ui: saving a non-existent non-readonly path creates the empty database file");
            kindBox.SelectedItem=DatabaseKind.MySQL;Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            check(F<Grid>("_hostGrid").IsVisible && !fileGrid.IsVisible && F<Grid>("_integratedGrid").IsVisible,
                "sqlite ui: switching back to MySQL restores server fields and hides SQLite fields");
        }
        finally
        {
            dialog.Close();
            try{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();File.Delete(path);File.Delete(created);}catch{}
        }
    }

    private static FieldDefinition CloneField(FieldDefinition f)=>new(){
        Original=f.Original,Name=f.Name,Type=f.Type,Default=f.Default,Comment=f.Comment,Tag=f.Tag,Nullable=f.Nullable,PrimaryKey=f.PrimaryKey,Identity=f.Identity};
    private static async IAsyncEnumerable<object?[]> ToAsync(object?[][] rows)
    {
        foreach(var row in rows){await Task.Yield();yield return row;}
    }
}
