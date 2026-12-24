using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace ToolPublish;

public record DockerOptions(string[] ComposeFiles, bool Push, string Registry = "");
public record CommandResult(int ExitCode, string Output);
public delegate Task<CommandResult> DockerCommand(string directory, IReadOnlyList<string> arguments,
    IProgress<string>? log, CancellationToken token);

public static class DockerService
{
    public static string NormalizeRegistry(string registry)
    {
        registry = registry.Trim();
        if (registry.Length == 0) return "";
        if (registry.Contains('/') || registry.Contains('\\') || registry.Contains('@') || registry.Contains('?')
            || registry.Contains('#') || registry.Any(char.IsWhiteSpace) || registry.StartsWith('-')
            || !Uri.TryCreate("https://" + registry, UriKind.Absolute, out var uri)
            || uri.HostNameType == UriHostNameType.Unknown || uri.AbsolutePath != "/" || uri.Port == 0)
            throw new InvalidOperationException("Server push phải có dạng host hoặc host:port, ví dụ 172.16.15.140:5000; không nhập http://, đường dẫn hoặc tài khoản.");
        return registry.ToLowerInvariant();
    }

    public static string ResolvePushImage(string sourceImage, string registry)
    {
        var targetRegistry = NormalizeRegistry(registry);
        if (targetRegistry.Length == 0) return sourceImage;
        if (string.IsNullOrWhiteSpace(sourceImage) || sourceImage.StartsWith('-') || sourceImage.Any(char.IsWhiteSpace))
            throw new InvalidOperationException("Image nguồn không hợp lệ để tag/push.");
        if (sourceImage.Contains('@')) throw new InvalidOperationException("Image dùng digest không thể tag sang server khác. Hãy khai báo image:tag trong Compose.");
        var slash = sourceImage.IndexOf('/');
        var repository = sourceImage;
        if (slash >= 0)
        {
            var first = sourceImage[..slash];
            if (first.Contains('.') || first.Contains(':') || first.Equals("localhost", StringComparison.OrdinalIgnoreCase))
                repository = sourceImage[(slash + 1)..];
        }
        if (repository.Length == 0) throw new InvalidOperationException("Image chưa có tên repository.");
        return targetRegistry + "/" + repository;
    }

    public static string[] ComposeArguments(DockerOptions options, params string[] command)
    {
        if (options.ComposeFiles.Length == 0 || options.ComposeFiles.Any(p => !File.Exists(p)))
            throw new InvalidOperationException("Chọn các file Docker Compose tồn tại trước khi build.");
        return new[] { "compose", "--ansi", "never" }.Concat(options.ComposeFiles.SelectMany(p => new[] { "-f", Path.GetFullPath(p) })).Concat(command).ToArray();
    }

    public static async Task<List<DockerServiceItem>> LoadAsync(DockerOptions options, CancellationToken token,
        DockerCommand? command = null)
    {
        var args = ComposeArguments(options, "config", "--format", "json");
        var directory = Path.GetDirectoryName(Path.GetFullPath(options.ComposeFiles[0]))!;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        CommandResult result;
        try { result = await (command ?? RunAsync)(directory, args, null, timeout.Token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new InvalidOperationException("Đọc Docker Compose quá 30 giây. Kiểm tra Docker CLI và cấu hình Compose."); }
        // Never log resolved Compose JSON: it can contain environment secrets.
        if (result.ExitCode != 0) throw new InvalidOperationException("Không đọc được Docker Compose. Kiểm tra file, biến môi trường và Docker Compose v2.");
        using var json = JsonDocument.Parse(result.Output);
        return json.RootElement.GetProperty("services").EnumerateObject().Where(s => s.Value.TryGetProperty("build", out var b) && b.ValueKind == JsonValueKind.Object)
            .Select(s =>
            {
                var build = s.Value.GetProperty("build");
                return new DockerServiceItem
                {
                    Name = s.Name,
                    Image = s.Value.TryGetProperty("image", out var image) ? image.GetString() ?? "" : "",
                    Dockerfile = build.TryGetProperty("dockerfile", out var file) ? file.GetString() ?? "Dockerfile" : "Dockerfile"
                };
            }).OrderBy(s => s.Name).ToList();
    }

    public static async Task BuildAsync(DockerOptions options, DockerServiceItem item, IProgress<string> log,
        IProgress<string> status, CancellationToken token, DockerCommand? command = null)
    {
        if (string.IsNullOrWhiteSpace(item.Name) || item.Name.StartsWith('-')) throw new InvalidOperationException("Tên service không hợp lệ.");
        if (options.Push && (string.IsNullOrWhiteSpace(item.Image) || item.Image.StartsWith('-')))
            throw new InvalidOperationException($"Service {item.Name} chưa khai báo image để push.");
        var targetImage = options.Push ? ResolvePushImage(item.Image, options.Registry) : item.Image;
        var args = ComposeArguments(options, "build", item.Name);
        var directory = Path.GetDirectoryName(Path.GetFullPath(options.ComposeFiles[0]))!;
        status.Report("Đang build");
        var runner = command ?? RunAsync;
        var result = await runner(directory, args, log, token);
        token.ThrowIfCancellationRequested();
        if (result.ExitCode != 0) throw new InvalidOperationException($"Docker build thất bại (mã {result.ExitCode}).");
        if (options.Push)
        {
            if (!string.Equals(item.Image, targetImage, StringComparison.Ordinal))
            {
                status.Report("Đang tag image");
                log.Report($"Tag image: {item.Image} → {targetImage}");
                result = await runner(directory, ["tag", item.Image, targetImage], log, token);
                token.ThrowIfCancellationRequested();
                if (result.ExitCode != 0) throw new InvalidOperationException($"Docker tag thất bại (mã {result.ExitCode}); chưa push image.");
            }
            status.Report("Đang push");
            log.Report("Push image: " + targetImage);
            result = await runner(directory, ["push", targetImage], log, token);
            token.ThrowIfCancellationRequested();
            if (result.ExitCode != 0) throw new InvalidOperationException($"Docker push thất bại (mã {result.ExitCode}); image build được giữ ở local.");
        }
        status.Report(options.Push ? "✓ Đã build & push" : "✓ Đã build local");
    }

    public static async Task<CommandResult> RunAsync(string directory, IReadOnlyList<string> arguments,
        IProgress<string>? log, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var info = new ProcessStartInfo("docker")
        {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in arguments) info.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = info };
        process.Start();
        using var registration = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        });
        async Task<string> Drain(StreamReader reader)
        {
            var capture = new System.Text.StringBuilder();
            while (await reader.ReadLineAsync() is { } line)
            {
                if (log is null) capture.AppendLine(line); else log.Report(line);
            }
            return capture.ToString();
        }
        var stdout = Drain(process.StandardOutput);
        var stderr = Drain(process.StandardError);
        await Task.WhenAll(stdout, stderr, process.WaitForExitAsync());
        token.ThrowIfCancellationRequested();
        return new(process.ExitCode, await stdout);
    }
}
