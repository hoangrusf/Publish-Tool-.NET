using System.Text.RegularExpressions;

namespace ToolPublish;

/// <summary>Thông tin SSH và Compose của server deploy. Là class (không phải record) để mật khẩu không lọt vào ToString().</summary>
public sealed class ServerOptions
{
    public string Host { get; init; } = "";
    public int Port { get; init; }
    public string Username { get; init; } = "";
    public string Password { get; init; } = "";
    public string ComposeDirectory { get; init; } = "";
    public string[] ComposeFiles { get; init; } = [];
    public string HostKeyFingerprint { get; init; } = "";
    public bool UseSudo { get; init; }
}

public delegate Task<CommandResult> RemoteCommand(string command, IProgress<string>? log, CancellationToken token);

public static class DeployService
{
    public static string[] SplitComposeFiles(string files) =>
        files.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static void Validate(ServerOptions server)
    {
        if (server.Host.Length == 0) throw new InvalidOperationException("Hãy nhập địa chỉ server deploy.");
        if (Uri.CheckHostName(server.Host) == UriHostNameType.Unknown)
            throw new InvalidOperationException("Địa chỉ server chỉ gồm IP hoặc tên host, ví dụ 192.168.1.10; cổng nhập ở ô riêng.");
        if (server.Port is < 1 or > 65535) throw new InvalidOperationException("Cổng SSH phải từ 1 đến 65535 (thường là 22).");
        if (server.Username.Length == 0) throw new InvalidOperationException("Hãy nhập username SSH.");
        if (server.Password.Length == 0) throw new InvalidOperationException("Hãy nhập mật khẩu SSH.");
        if (!server.ComposeDirectory.StartsWith('/') || server.ComposeDirectory.Any(char.IsControl))
            throw new InvalidOperationException("Thư mục Compose trên server phải là đường dẫn tuyệt đối, ví dụ /opt/app.");
        if (server.ComposeFiles.Any(f => f.Any(char.IsControl))) throw new InvalidOperationException("Tên file Compose trên server không hợp lệ.");
    }

    public static string PullCommand(ServerOptions server, string service) => Compose(server, "pull " + ServiceName(service));
    public static string UpCommand(ServerOptions server, string service) => Compose(server, "up -d --no-deps " + ServiceName(service));
    public static string ListServicesCommand(ServerOptions server) => Compose(server, "config --services");

    private static string Compose(ServerOptions server, string command)
    {
        var script = $"cd {Quote(server.ComposeDirectory)} && docker compose {string.Concat(server.ComposeFiles.Select(f => $"-f {Quote(f)} "))}{command}";
        // -S: sudo đọc mật khẩu từ stdin; -H: dùng docker login của root như khi "sudo su".
        // </dev/null: nếu sudo không hỏi mật khẩu thì docker cũng không đọc phải mật khẩu trong stdin.
        return server.UseSudo ? "sudo -S -H -p '' sh -c " + Quote("exec </dev/null; " + script) : script;
    }

    // Mọi giá trị do người dùng nhập được bọc nháy đơn để shell trên server không diễn giải.
    private static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    private static string ServiceName(string service) => Regex.IsMatch(service, @"\A[a-zA-Z0-9_.][a-zA-Z0-9_.-]*\z")
        ? service : throw new InvalidOperationException("Tên service không hợp lệ: " + service);

    /// <summary>Kiểm tra SSH, thư mục và file Compose trên server; trả về các service server đang khai báo.</summary>
    public static async Task<string[]> CheckAsync(ServerOptions server, RemoteCommand run, IProgress<string> log, CancellationToken token)
    {
        Validate(server);
        var result = await run(ListServicesCommand(server), null, token);
        token.ThrowIfCancellationRequested();
        var lines = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (result.ExitCode == 0) return lines;
        foreach (var line in lines) log.Report(line);
        throw new InvalidOperationException($"Đã kết nối SSH nhưng không đọc được Docker Compose trên server (mã {result.ExitCode}). Kiểm tra thư mục/file Compose và {(server.UseSudo ? "quyền sudo" : "quyền chạy docker (hoặc tick Chạy bằng sudo)")} của user {server.Username}.");
    }

    public static async Task DeployAsync(ServerOptions server, string service, RemoteCommand run, IProgress<string> log,
        IProgress<string> status, CancellationToken token)
    {
        Validate(server);
        foreach (var (stage, name, command) in new[]
        {
            ("Đang pull trên server", "pull", PullCommand(server, service)),
            ("Đang up trên server", "up", UpCommand(server, service))
        })
        {
            token.ThrowIfCancellationRequested();
            status.Report(stage);
            log.Report($"{server.Username}@{server.Host}> {command}");
            var result = await run(command, log, token);
            token.ThrowIfCancellationRequested();
            if (result.ExitCode != 0)
                throw new InvalidOperationException($"docker compose {name} trên server thất bại (mã {result.ExitCode})"
                    + (name == "pull" ? "; chưa chạy up, container cũ được giữ nguyên." : "; image mới đã được pull, kiểm tra container trên server."));
        }
        status.Report("✓ Đã deploy");
    }
}
