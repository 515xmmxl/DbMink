using System.Security.Cryptography;
using DbMink.Models;
using DbMink.ViewModels;
using Renci.SshNet;

namespace DbMink.Providers;

public sealed class SshTunnel : IAsyncDisposable
{
    private readonly ConnectionProfile _profile;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SshClient? _client;
    private ForwardedPortLocal? _port;
    private PrivateKeyFile? _key;
    private bool _disposed;

    private SshTunnel(ConnectionProfile profile) => _profile = MainViewModel.CloneForDatabase(profile, null);

    public string LocalHost => "127.0.0.1";
    public int LocalPort { get; private set; }

    public static string Fingerprint(byte[] hostKey) => "SHA256:" + Convert.ToBase64String(SHA256.HashData(hostKey)).TrimEnd('=');

    public static Task<SshTunnel> OpenAsync(ConnectionProfile profile, CancellationToken ct)
        => new SshTunnel(profile).OpenInternalAsync(ct);

    private async Task<SshTunnel> OpenInternalAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_disposed) throw new ObjectDisposedException(nameof(SshTunnel));
            var options = _profile.Ssh;
            if (string.IsNullOrWhiteSpace(options.Host) || string.IsNullOrWhiteSpace(options.Username))
                throw new InvalidOperationException("请填写 SSH 主机与用户名。");
            AuthenticationMethod auth;
            if (options.PrivateKeyPath.Length > 0)
            {
                _key = options.Passphrase.Length > 0 ? new PrivateKeyFile(options.PrivateKeyPath, options.Passphrase) : new PrivateKeyFile(options.PrivateKeyPath);
                auth = new PrivateKeyAuthenticationMethod(options.Username, _key);
            }
            else auth = new PasswordAuthenticationMethod(options.Username, options.Password);
            var info = new ConnectionInfo(options.Host, options.Port, options.Username, auth) { Timeout = TimeSpan.FromSeconds(_profile.Timeout) };
            _client = new SshClient(info);
            string? presented = null;
            _client.HostKeyReceived += (_, e) =>
            {
                presented = Fingerprint(e.HostKey);
                e.CanTrust = string.Equals(presented, options.HostKeyFingerprint.Trim(), StringComparison.Ordinal);
            };
            try { await _client.ConnectAsync(ct); }
            catch (Exception ex) when (presented is not null && !string.Equals(presented, options.HostKeyFingerprint.Trim(), StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"SSH 主机密钥未验证。服务器提供的指纹为 {presented}。请通过可信渠道核对后填入连接设置。", ex);
            }
            _port = new ForwardedPortLocal(LocalHost, 0, _profile.Host, (uint)_profile.Port);
            _client.AddForwardedPort(_port);
            await Task.Run(() => _port.Start(), ct);
            ct.ThrowIfCancellationRequested();
            LocalPort = checked((int)_port.BoundPort);
            return this;
        }
        catch
        {
            await CleanupAsync();
            throw;
        }
        finally { _gate.Release(); }
    }

    private async ValueTask CleanupAsync()
    {
        if (_port is not null) { try { _port.Stop(); } catch { } _port.Dispose(); _port = null; }
        if (_client is not null) { try { if (_client.IsConnected) _client.Disconnect(); } catch { } _client.Dispose(); _client = null; }
        _key?.Dispose(); _key = null;
        await ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _gate.WaitAsync();
        try { await CleanupAsync(); }
        finally { _gate.Release(); _gate.Dispose(); }
    }
}
