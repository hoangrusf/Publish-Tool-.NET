using System.IO;
using System.Net.Sockets;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace ToolPublish;

/// <summary>Server trả về host key chưa được người dùng tin cậy.</summary>
public sealed class UntrustedHostKeyException(string fingerprint) : Exception("Host key của server chưa được xác nhận: " + fingerprint)
{
    public string Fingerprint { get; } = fingerprint;
}

public static class SshRunner
{
    public static async Task<CommandResult> RunAsync(ServerOptions server, string command, IProgress<string>? log, CancellationToken token)
    {
        using var password = new PasswordAuthenticationMethod(server.Username, server.Password);
        // Một số server chỉ cho nhập mật khẩu qua keyboard-interactive (PAM).
        using var interactive = new KeyboardInteractiveAuthenticationMethod(server.Username);
        interactive.AuthenticationPrompt += (_, e) => { foreach (var prompt in e.Prompts) prompt.Response = server.Password; };
        var info = new ConnectionInfo(server.Host, server.Port, server.Username, password, interactive) { Timeout = TimeSpan.FromSeconds(15) };
        using var client = new SshClient(info) { KeepAliveInterval = TimeSpan.FromSeconds(30) };
        string? untrusted = null;
        client.HostKeyReceived += (_, e) =>
        {
            var actual = "SHA256:" + e.FingerPrintSHA256;
            e.CanTrust = actual == server.HostKeyFingerprint;
            if (!e.CanTrust) untrusted = actual;
        };
        try { await client.ConnectAsync(token); }
        catch (Exception) when (untrusted is not null) { throw new UntrustedHostKeyException(untrusted); }
        catch (SshAuthenticationException) { throw new InvalidOperationException("Đăng nhập SSH thất bại. Kiểm tra username và mật khẩu."); }
        catch (Exception ex) when (ex is SocketException or SshException)
        { throw new InvalidOperationException($"Không kết nối được SSH tới {server.Host}:{server.Port}: {ex.Message}"); }

        // Gộp stderr vào stdout: docker compose ghi tiến độ và lỗi ra stderr.
        using var ssh = client.CreateCommand("exec 2>&1; " + command);
        var execution = ssh.ExecuteAsync(token);
        if (server.UseSudo)
        {
            // Gửi mật khẩu qua stdin để không lộ trong danh sách tiến trình; đóng stdin để sudo không chờ nhập lại.
            try
            {
                using var input = ssh.CreateInputStream();
                input.Write(Encoding.UTF8.GetBytes(server.Password + "\n"));
                input.Flush();
            }
            // Lệnh có thể kết thúc trước khi nhận stdin (ví dụ server không có sudo); mã lỗi bên dưới sẽ báo nguyên nhân.
            catch (Exception ex) when (ex is IOException or SshException or InvalidOperationException) { }
        }
        var output = Task.Run(() =>
        {
            var capture = new StringBuilder();
            using var reader = new StreamReader(ssh.OutputStream, Encoding.UTF8);
            while (reader.ReadLine() is { } line)
            {
                if (log is null) capture.AppendLine(line); else if (line.Length > 0) log.Report(line);
            }
            return capture.ToString();
        });
        try { await execution; }
        catch (Exception ex)
        {
            // Dispose ở cuối hàm đóng stream; không chờ reader khi lệnh đã hỏng/hủy.
            _ = output.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            token.ThrowIfCancellationRequested();
            if (ex is SshException) throw new InvalidOperationException("Mất kết nối SSH khi đang chạy lệnh trên server: " + ex.Message);
            throw;
        }
        return new(ssh.ExitStatus ?? -1, await output);
    }
}
