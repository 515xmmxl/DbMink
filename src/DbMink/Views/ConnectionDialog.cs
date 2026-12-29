using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Platform.Storage;
using DbMink.Models;
using DbMink.Providers;
using DbMink.ViewModels;

namespace DbMink.Views;

public sealed class ConnectionDialog : Window
{
    private readonly TextBox _name=new(),_host=new(),_port=new(),_database=new(),_username=new(),_password=new(){PasswordChar='●'},_timeout=new(),_timezone=new();
    private readonly ComboBox _kind=new(){ItemsSource=Enum.GetValues<DatabaseKind>(),ItemTemplate=new Avalonia.Controls.Templates.FuncDataTemplate<DatabaseKind>((kind,_)=>new TextBlock{Text=kind.DisplayName()})};
    private readonly CheckBox _ssl=new(){Content="启用 SSL（验证服务器证书）"},_integrated=new(){Content="Windows 身份验证（仅 SQL Server）"};
    private readonly CheckBox _publicKey=new(){Content="允许获取 MySQL RSA 公钥（仅可信服务器）"};
    private readonly TextBlock _message=DialogUi.Status();
    private readonly Guid _id;
    private readonly string _legacyGroup;
    private readonly bool _favorite;
    private readonly string _color;
    private readonly TextBox _filePath=new(){Watermark="SQLite 数据库文件路径，例如 C:/data/app.db"};
    private readonly List<string> _attachedFiles;
    private readonly CheckBox _readOnly=new(){Content="只读模式（禁止写入与结构变更）"};
    private readonly CheckBox _foreignKeys=new(){Content="启用外键约束（PRAGMA foreign_keys = ON）"};
    private readonly CheckBox _ssh=new(){Content="通过 SSH 隧道连接"};
    private readonly TextBox _sshHost=new(),_sshPort=new(),_sshUser=new(),_sshPassword=new(){PasswordChar='●'},_keyPath=new(),_passphrase=new(){PasswordChar='●'},_fingerprint=new(),_poolMin=new(),_poolMax=new();
    private CancellationTokenSource? _test;
    private Grid? _hostGrid,_portGrid,_usernameGrid,_databaseGrid,_passwordGrid,_integratedGrid,_publicKeyGrid,_timezoneGrid,_poolMinGrid,_poolMaxGrid;
    private Grid? _sslGrid,_filePathGrid,_readOnlyGrid,_foreignKeysGrid;
    private StackPanel? _sshPanel;
    private TextBlock? _serverSection,_timeoutLabel;

    public ConnectionDialog(ConnectionProfile? original=null)
    {
        var heading=original is null ? "新建连接" : "编辑连接";
        Title=heading; Width=660; Height=780; MinWidth=620; MinHeight=640; CanResize=false; WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Classes.Add("dialog");
        DialogUi.EnableEscapeToClose(this);
        var p=original ?? new ConnectionProfile(); _id=p.Id;_legacyGroup=p.Group;_favorite=p.Favorite;_color=p.Color;
        _name.Text=p.Name;_host.Text=p.Host;_port.Text=p.Port.ToString();_database.Text=p.Database;_username.Text=p.Username;_password.Text=p.Password;_timeout.Text=p.Timeout.ToString();_timezone.Text=p.Timezone;
        _filePath.Text=p.FilePath;_readOnly.IsChecked=p.ReadOnly;_foreignKeys.IsChecked=p.ForeignKeys;
        _attachedFiles=(p.AttachedFiles??[]).ToList();
        _kind.SelectedItem=p.Kind; _ssl.IsChecked=p.Ssl;
        // MySQL 8 默认 caching_sha2_password：不启用 TLS 时必须允许获取 RSA 公钥，否则新连接直接认证失败。
        _publicKey.IsChecked=original is null||p.AllowPublicKeyRetrieval; _integrated.IsChecked=p.IntegratedSecurity;
        _poolMin.Text=p.MinimumPoolSize.ToString();_poolMax.Text=p.MaximumPoolSize.ToString();_ssh.IsChecked=p.Ssh.Enabled;
        _sshHost.Text=p.Ssh.Host;_sshPort.Text=p.Ssh.Port.ToString();_sshUser.Text=p.Ssh.Username;_sshPassword.Text=p.Ssh.Password;_keyPath.Text=p.Ssh.PrivateKeyPath;_passphrase.Text=p.Ssh.Passphrase;_fingerprint.Text=p.Ssh.HostKeyFingerprint;

        var form=new StackPanel{Margin=new Thickness(24,18,24,8)};
        _serverSection=Section("服务器");
        form.Children.Add(_serverSection);
        form.Children.Add(DialogUi.Field("连接名称",_name));
        form.Children.Add(DialogUi.Field("数据库类型",_kind));
        _filePathGrid=BuildSqlitePathField();
        form.Children.Add(_filePathGrid);
        _hostGrid=(Grid)DialogUi.Field("主机地址",_host);form.Children.Add(_hostGrid);
        _portGrid=(Grid)DialogUi.Field("端口",_port,controlWidth:120);form.Children.Add(_portGrid);
        _databaseGrid=(Grid)DialogUi.Field("默认数据库",_database);form.Children.Add(_databaseGrid);
        _usernameGrid=(Grid)DialogUi.Field("用户名",_username);form.Children.Add(_usernameGrid);
        _passwordGrid=(Grid)DialogUi.Field("密码",_password);form.Children.Add(_passwordGrid);
        form.Children.Add(DialogUi.Divider());
        form.Children.Add(Section("连接选项"));
        var timeoutField=(Grid)DialogUi.Field("连接超时（秒）",_timeout,controlWidth:120);
        _timeoutLabel=timeoutField.Children.OfType<TextBlock>().First();form.Children.Add(timeoutField);
        _timezoneGrid=(Grid)DialogUi.Field("TDengine 时区",_timezone,controlWidth:260);form.Children.Add(_timezoneGrid);
        _sslGrid=(Grid)DialogUi.Option(_ssl);form.Children.Add(_sslGrid);
        _publicKeyGrid=(Grid)DialogUi.Option(_publicKey);form.Children.Add(_publicKeyGrid);
        _integratedGrid=(Grid)DialogUi.Option(_integrated);form.Children.Add(_integratedGrid);
        _poolMinGrid=(Grid)DialogUi.Field("最小连接池",_poolMin,controlWidth:120);form.Children.Add(_poolMinGrid);
        _poolMaxGrid=(Grid)DialogUi.Field("最大连接池",_poolMax,controlWidth:120);form.Children.Add(_poolMaxGrid);
        _readOnlyGrid=(Grid)DialogUi.Option(_readOnly);form.Children.Add(_readOnlyGrid);
        _foreignKeysGrid=(Grid)DialogUi.Option(_foreignKeys);form.Children.Add(_foreignKeysGrid);
        _sshPanel=new StackPanel();
        _sshPanel.Children.Add(DialogUi.Divider());
        _sshPanel.Children.Add(Section("SSH 隧道"));
        _sshPanel.Children.Add(DialogUi.Option(_ssh));
        _sshPanel.Children.Add(DialogUi.Field("SSH 主机",_sshHost));
        _sshPanel.Children.Add(DialogUi.Field("SSH 端口",_sshPort,controlWidth:120));
        _sshPanel.Children.Add(DialogUi.Field("SSH 用户名",_sshUser));
        _sshPanel.Children.Add(DialogUi.Field("SSH 密码",_sshPassword));
        _sshPanel.Children.Add(DialogUi.Field("私钥文件（优先使用）",_keyPath));
        _sshPanel.Children.Add(DialogUi.Field("私钥口令",_passphrase));
        _sshPanel.Children.Add(DialogUi.Field("SSH 指纹（SHA256:…）",_fingerprint));
        _sshPanel.Children.Add(new TextBlock{Text="首次测试会显示 SSH 指纹，核对后填入。数据库主机填写从 SSH 服务器访问的地址。隧道连接不复用连接池。",Classes={"hint"},Margin=new Thickness(0,4,0,0)});
        form.Children.Add(_sshPanel);

        var body=new ScrollViewer{Content=form,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        var test=new Button{Content="测试连接"};
        test.Click+=async (_,_)=> {
            try { var profile=ReadCore(createMissing:false); test.IsEnabled=false; _test=new CancellationTokenSource(TimeSpan.FromSeconds(profile.Timeout));
                // Redis 使用独立的临时会话测试，避免复用共享缓存中的旧密码连接，测完即释放
                if(profile.Kind==DatabaseKind.Redis){await using var session=new RedisSession(profile);await session.TestAsync(_test.Token);}
                else{await using var provider=DbProviderFactory.Create(profile);await provider.TestAsync(_test.Token);}
                DialogUi.Info(_message,"连接成功，可以保存。");
            } catch(OperationCanceledException) { DialogUi.Error(_message,"连接测试超时或已取消。"); }
            catch(Exception ex) { DialogUi.Error(_message,"连接失败："+ex.Message); }
            finally { test.IsEnabled=true;_test?.Dispose();_test=null; }
        };
        var cancel=DialogUi.Secondary("取消",()=>Close());
        var save=DialogUi.Primary("保存连接",()=>{try { Close(ReadCore(createMissing:true)); }catch(Exception ex){DialogUi.Error(_message,ex.Message);}});
        Closed+=(_,_)=>_test?.Cancel();
        Content=DialogUi.Shell(heading,"配置服务器信息，测试通过后保存；TDengine 使用 taosAdapter REST；SQLite 直接打开本地数据库文件。",body,DialogUi.Footer(_message,test,cancel,save));
        _kind.SelectionChanged+=(_,_)=> {
            if(_kind.SelectedItem is not DatabaseKind kind)return;
            _port.Text=(kind switch{DatabaseKind.MySQL=>3306,DatabaseKind.PostgreSQL=>5432,DatabaseKind.SqlServer=>1433,DatabaseKind.TDengine=>6041,DatabaseKind.Redis=>6379,_=>3306}).ToString();
            _username.Text=kind switch{DatabaseKind.PostgreSQL=>"postgres",DatabaseKind.SqlServer=>"sa",DatabaseKind.Redis=>"",_=>"root"};
            if(kind==DatabaseKind.Redis&&string.IsNullOrWhiteSpace(_database.Text))_database.Text="0";
            UpdateKindFields();
        };
        UpdateKindFields();
    }

    private Grid BuildSqlitePathField()
    {
        var grid=new Grid{ColumnDefinitions=new ColumnDefinitions("150,*"),Margin=new Thickness(0,0,0,12)};
        grid.Children.Add(new TextBlock{Text="数据库文件",Classes={"fieldLabel"},Margin=new Thickness(0,0,16,0)});
        var row=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto,Auto")};
        row.Children.Add(_filePath);
        var browse=new Button{Content="浏览…",Margin=new Thickness(6,0,0,0)};Grid.SetColumn(browse,1);row.Children.Add(browse);
        var create=new Button{Content="新建…",Margin=new Thickness(6,0,0,0)};Grid.SetColumn(create,2);row.Children.Add(create);
        browse.Click+=async (_,_)=>{
            try{
                var files=await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{Title="选择 SQLite 数据库文件",AllowMultiple=false,FileTypeFilter=[new FilePickerFileType("SQLite 数据库"){Patterns=["*.db","*.sqlite","*.sqlite3","*.db3"]}]});
                if(files.Count>0)SetPickedFile(files[0],create:false);
            }catch(Exception ex){DialogUi.Error(_message,ex.Message);}
        };
        create.Click+=async (_,_)=>{
            try{
                var file=await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions{Title="新建 SQLite 数据库文件",SuggestedFileName="database.db",DefaultExtension="db",FileTypeChoices=[new FilePickerFileType("SQLite 数据库"){Patterns=["*.db","*.sqlite","*.sqlite3","*.db3"]}]});
                if(file is not null)SetPickedFile(file,create:true);
            }catch(Exception ex){DialogUi.Error(_message,ex.Message);}
        };
        Grid.SetColumn(row,1);grid.Children.Add(row);
        return grid;
    }

    private void SetPickedFile(IStorageFile file,bool create)
    {
        var path=file.TryGetLocalPath()??file.Path.LocalPath;
        if(string.IsNullOrWhiteSpace(path))throw new InvalidOperationException("无法读取所选文件的本地路径。");
        _filePath.Text=path;
        if(string.IsNullOrWhiteSpace(_name.Text)||_name.Text=="新建连接")_name.Text=Path.GetFileNameWithoutExtension(path);
        if(create&&!File.Exists(path))SqliteProvider.CreateEmptyFile(path);
        if(create)_readOnly.IsChecked=false;
        DialogUi.Info(_message,create?"已创建空的 SQLite 数据库文件，可点击测试连接或保存。":"已选择 SQLite 数据库文件。");
    }

    private void UpdateKindFields()
    {
        bool sqlite=_kind.SelectedItem is DatabaseKind kind&&kind==DatabaseKind.SQLite;
        bool redis=_kind.SelectedItem is DatabaseKind redisKind&&redisKind==DatabaseKind.Redis;
        if(_serverSection is not null)_serverSection.Text=sqlite?"SQLite 数据库":"服务器";
        if(_usernameGrid?.Children.OfType<TextBlock>().FirstOrDefault() is {} userLabel)userLabel.Text=redis?"ACL 用户名（可留空）":"用户名";
        if(_databaseGrid?.Children.OfType<TextBlock>().FirstOrDefault() is {} dbLabel)dbLabel.Text=redis?"默认逻辑库编号":"默认数据库";
        if(_database is not null)_database.Watermark=redis?"0":"";
        if(_timeoutLabel is not null)_timeoutLabel.Text=sqlite?"忙等待超时（秒）":"连接超时（秒）";
        foreach(var grid in new[]{_hostGrid,_portGrid,_databaseGrid,_usernameGrid,_passwordGrid,_sslGrid})
            if(grid is not null)grid.IsVisible=!sqlite;
        foreach(var grid in new[]{_publicKeyGrid,_integratedGrid,_timezoneGrid,_poolMinGrid,_poolMaxGrid})
            if(grid is not null)grid.IsVisible=!sqlite&&!redis;
        foreach(var grid in new[]{_filePathGrid,_readOnlyGrid,_foreignKeysGrid})
            if(grid is not null)grid.IsVisible=sqlite;
        if(_sshPanel is not null)_sshPanel.IsVisible=!sqlite;
    }

    private static TextBlock Section(string title)=>new(){Text=title,Classes={"sectionTitle"},Margin=new Thickness(0,0,0,12)};

    private ConnectionProfile Read()=>ReadCore(true);
    private ConnectionProfile ReadCore(bool createMissing)
    {
        if(_kind.SelectedItem is not DatabaseKind kind)throw new InvalidOperationException("请选择数据库类型。");
        if(string.IsNullOrWhiteSpace(_name.Text))throw new InvalidOperationException("请填写连接名称。");
        if(!int.TryParse(_timeout.Text,out var timeout)||timeout is <1 or >300)throw new InvalidOperationException("超时必须在 1–300 秒之间。");
        if(kind==DatabaseKind.SQLite)
        {
            var raw=(_filePath.Text??"").Trim();
            if(raw.Length==0)throw new InvalidOperationException("请填写或选择 SQLite 数据库文件。");
            string path;
            try{path=Path.GetFullPath(raw);}catch(Exception ex){throw new InvalidOperationException("SQLite 文件路径无效："+ex.Message);}
            bool readOnly=_readOnly.IsChecked==true;
            if(!File.Exists(path))
            {
                if(readOnly)throw new InvalidOperationException("数据库文件不存在，请选择已有文件或取消只读模式后新建。");
                if(!createMissing)throw new InvalidOperationException("数据库文件不存在，请点击“新建…”创建空数据库文件。");
                SqliteProvider.CreateEmptyFile(path);
            }
            return new ConnectionProfile{Id=_id,Name=_name.Text.Trim(),Group=_legacyGroup,Kind=DatabaseKind.SQLite,Host="localhost",Port=0,
                Database=Path.GetFileName(path),FilePath=path,AttachedFiles=[.. _attachedFiles],ReadOnly=readOnly,ForeignKeys=_foreignKeys.IsChecked!=false,
                Timeout=timeout,MinimumPoolSize=0,MaximumPoolSize=100,UsePooling=false,Ssh=new(){Enabled=false},Favorite=_favorite,Color=_color};
        }
        if(string.IsNullOrWhiteSpace(_host.Text)) throw new InvalidOperationException("请填写连接名称和主机地址。");
        if(!int.TryParse(_port.Text,out var port)||port is <1 or >65535)throw new InvalidOperationException("端口必须在 1–65535 之间。");
        if(!int.TryParse(_poolMin.Text,out var min)||!int.TryParse(_poolMax.Text,out var max)||min<0||max<1||max>10000||min>max)throw new InvalidOperationException("连接池范围应满足 0 ≤ 最小值 ≤ 最大值 ≤ 10000，最大值至少为 1。");
        if(!int.TryParse(_sshPort.Text,out var sshPort)||sshPort is <1 or >65535)throw new InvalidOperationException("SSH 端口无效。");
        string database=_database.Text?.Trim()??"";
        if(kind==DatabaseKind.Redis)
        {
            if(!int.TryParse(database,out var dbIndex)||dbIndex<0||dbIndex>255)throw new InvalidOperationException("默认逻辑库编号必须是 0–255 的整数。");
            database=dbIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return new ConnectionProfile{Id=_id,Name=_name.Text.Trim(),Group=_legacyGroup,Kind=kind,Host=_host.Text.Trim(),Port=port,Database=database,Username=_username.Text??"",Password=_password.Text??"",Timeout=timeout,Ssl=_ssl.IsChecked==true,AllowPublicKeyRetrieval=_publicKey.IsChecked==true,IntegratedSecurity=_integrated.IsChecked==true,Timezone=_timezone.Text??"Asia/Shanghai",MinimumPoolSize=min,MaximumPoolSize=max,Favorite=_favorite,Color=_color,
            Ssh=new(){Enabled=_ssh.IsChecked==true,Host=_sshHost.Text?.Trim()??"",Port=sshPort,Username=_sshUser.Text??"",Password=_sshPassword.Text??"",PrivateKeyPath=_keyPath.Text??"",Passphrase=_passphrase.Text??"",HostKeyFingerprint=_fingerprint.Text?.Trim()??""}};
    }
}