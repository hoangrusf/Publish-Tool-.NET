using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ToolPublish;

public static class PublishService
{
    public static IEnumerable<string> FindFiles(string root, string pattern, CancellationToken token = default,
        IProgress<ScanProgress>? progress = null)
    {
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("Không tìm thấy thư mục source: " + root);
        var pending = new Stack<string>();
        var updates = Stopwatch.StartNew();
        var visited = 0;
        pending.Push(root);
        while (pending.TryPop(out var dir))
        {
            token.ThrowIfCancellationRequested();
            if (visited++ == 0 || updates.ElapsedMilliseconds >= 150)
            {
                progress?.Report(new("Đang quét thư mục: " + dir, visited));
                updates.Restart();
            }
            string[] files, dirs;
            try
            {
                files = Directory.GetFiles(dir, pattern);
                dirs = Directory.GetDirectories(dir);
            }
            catch (UnauthorizedAccessException) { continue; }
            catch (IOException) { continue; }
            foreach (var file in files) { token.ThrowIfCancellationRequested(); yield return file; }
            foreach (var child in dirs)
            {
                token.ThrowIfCancellationRequested();
                var name = Path.GetFileName(child);
                if (new[] { "bin", "obj", "node_modules", "artifacts", "packages", "TestResults" }.Contains(name, StringComparer.OrdinalIgnoreCase) || name.StartsWith('.')) continue;
                try { if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) pending.Push(child); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    public static List<ProjectItem> ReadProjects(string root, string? solution, CancellationToken token = default,
        IProgress<ScanProgress>? progress = null, IEnumerable<string>? discoveredProjects = null)
    {
        token.ThrowIfCancellationRequested();
        IEnumerable<string> paths;
        if (solution is null)
            paths = discoveredProjects ?? FindFiles(root, "*.*proj", token, progress).Where(IsDotNetProject);
        else
        {
            var baseDir = Path.GetDirectoryName(solution)!;
            var relative = Path.GetExtension(solution).Equals(".slnx", StringComparison.OrdinalIgnoreCase)
                ? XDocument.Load(solution).Descendants("Project").Select(p => (string?)p.Attribute("Path")).OfType<string>()
                : Regex.Matches(File.ReadAllText(solution), "Project\\([^\\r\\n]+?=\\s*\"[^\"]*\",\\s*\"([^\"]+)\"")
                    .Select(m => m.Groups[1].Value);
            paths = relative.Select(p => Path.GetFullPath(Path.Combine(baseDir, p.Replace('\\', Path.DirectorySeparatorChar)))).Where(IsDotNetProject);
        }
        var orderedPaths = paths.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(Path.GetFileName).ToArray();
        var current = 0;
        return orderedPaths.Select(path =>
        {
            token.ThrowIfCancellationRequested();
            progress?.Report(new("Đang đọc project: " + Path.GetFileNameWithoutExtension(path), ++current, orderedPaths.Length));
            token.ThrowIfCancellationRequested();
            try
            {
            if (!File.Exists(path)) throw new FileNotFoundException("Không tìm thấy project trong solution.", path);
            var xml = XDocument.Load(path);
            string Value(string name) => xml.Descendants().FirstOrDefault(e => e.Name.LocalName == name)?.Value ?? "";
            var framework = Value("TargetFramework");
            if (framework.Length == 0) framework = Value("TargetFrameworks");
            if (framework.Length == 0) framework = Value("TargetFrameworkVersion");
            var isLibrary = IsLibraryProject(path, xml);
            var isTest = Value("IsTestProject").Equals("true", StringComparison.OrdinalIgnoreCase)
                || xml.Descendants().Any(e => e.Name.LocalName == "PackageReference" &&
                    string.Equals((string?)e.Attribute("Include"), "Microsoft.NET.Test.Sdk", StringComparison.OrdinalIgnoreCase));
            return new ProjectItem
            {
                Name = Path.GetFileNameWithoutExtension(path), FilePath = path,
                Framework = framework.Length > 0 ? framework : "Theo project",
                IsLibrary = isLibrary,
                Status = isLibrary && !isTest ? "Thư viện" : "Sẵn sàng",
                IsTest = isTest
            };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
            {
                return new ProjectItem
                {
                    Name = Path.GetFileNameWithoutExtension(path), FilePath = path,
                    DiscoveryError = ex.Message, Status = "Không đọc được", Framework = "Project lỗi"
                };
            }
        }).ToList();
    }

    private static bool IsDotNetProject(string path) => new[] { ".csproj", ".fsproj", ".vbproj" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private static bool IsLibraryProject(string path, XDocument xml)
    {
        if (LegacyBuild.IsWeb(xml)) return false;
        // Scan only reads XML. SDK resolution / MSBuild can block on downloads,
        // custom SDK resolvers or build-server startup even for -getProperty.
        var declared = ProjectMetadata.ReadOutputType(path, xml);
        if (declared.Equals("Library", StringComparison.OrdinalIgnoreCase)) return true;
        if (declared.Equals("Exe", StringComparison.OrdinalIgnoreCase) || declared.Equals("WinExe", StringComparison.OrdinalIgnoreCase)) return false;
        var sdks = xml.Descendants().Attributes("Sdk").Select(a => a.Value)
            .Concat(xml.Descendants().Where(e => e.Name.LocalName == "Sdk").Attributes("Name").Select(a => a.Value));
        return !sdks.Any(s => s.Split(';').Any(sdk => sdk.Equals("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase)
            || sdk.Equals("Microsoft.NET.Sdk.Worker", StringComparison.OrdinalIgnoreCase)));
    }

    public static async Task<string> PublishAsync(ProjectItem project, PublishOptions options,
        IProgress<string> log, IProgress<PublishProgress> progress, CancellationToken token)
    {
        if (!project.CanPublish) throw new InvalidOperationException("Project thư viện hoặc project lỗi không được publish riêng.");
        var layout = OutputLayout.RelativePath(project.MainFolder, project.SubFolder);
        Directory.CreateDirectory(options.Output);
        var id = Guid.NewGuid().ToString("N")[..8];
        var staging = Path.Combine(options.Output, ".toolpublish-" + id);
        var outputName = $"{project.Name}_{DateTime.Now:yyyyMMdd_HHmmss}_{id}";
        var finalOutput = Path.Combine(options.Output, outputName + (options.CompressZip ? ".zip" : ""));
        // Folder tự đặt được gom vào một folder của lượt publish, chép đè lên server một lần.
        if (layout.Length > 0 && !options.CompressZip) finalOutput = Path.Combine(options.Output, options.BatchFolder, layout);
        var partial = finalOutput + ".partial";
        var targetsFile = Path.Combine(Path.GetTempPath(), $"toolpublish-{id}.targets");
        Directory.CreateDirectory(staging);
        try
        {
            var xml = XDocument.Load(project.FilePath);
            var legacy = LegacyBuild.IsLegacy(xml);
            var start = legacy ? LegacyBuild.CreateStart(project.FilePath, LegacyBuild.IsWeb(xml), options.Configuration, staging, targetsFile) : new ProcessStartInfo("dotnet");
            start.WorkingDirectory = Path.GetDirectoryName(project.FilePath)!;
            start.UseShellExecute = false; start.RedirectStandardOutput = true; start.RedirectStandardError = true; start.CreateNoWindow = true;
            if (!legacy)
            {
                foreach (var arg in new[] { "publish", project.FilePath, "--configuration", options.Configuration, "--output", staging, "--nologo" }) start.ArgumentList.Add(arg);
                if (!string.IsNullOrWhiteSpace(options.Runtime))
                {
                    start.ArgumentList.Add("--runtime"); start.ArgumentList.Add(options.Runtime);
                }
                start.ArgumentList.Add("--self-contained"); start.ArgumentList.Add(options.SelfContained ? "true" : "false");
            }
            token.ThrowIfCancellationRequested();
            progress.Report(new("Đang publish", 0.05));
            log.Report(legacy ? $"> {start.FileName} {project.FilePath} ({options.Configuration}, .NET Framework: không áp dụng runtime và self-contained)"
                : $"> dotnet publish {project.FilePath} ({options.Configuration}, {options.Runtime ?? "runtime mặc định"})");
            using var process = new Process { StartInfo = start };
            process.Start();
            using var registration = token.Register(() => { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } });
            async Task Drain(StreamReader reader)
            {
                while (await reader.ReadLineAsync() is { } line) log.Report(line);
            }
            await Task.WhenAll(Drain(process.StandardOutput), Drain(process.StandardError), process.WaitForExitAsync());
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new InvalidOperationException($"{(legacy ? "MSBuild" : "dotnet publish")} trả về mã lỗi {process.ExitCode}. Xem nhật ký để biết chi tiết.");
            var files = Directory.GetFiles(staging, "*", SearchOption.AllDirectories);
            if (files.Length == 0) throw new InvalidOperationException("Publish không tạo file đầu ra. Kiểm tra IsPublishable và cấu hình project.");
            if (options.ExcludeAppSettings)
            {
                var excluded = files.Where(OutputLayout.IsAppSettings).ToArray();
                foreach (var file in excluded) File.Delete(file);
                files = files.Except(excluded).ToArray();
                log.Report(excluded.Length == 0 ? $"[{project.Name}] Không có file appsettings để loại bỏ."
                    : $"[{project.Name}] Đã loại bỏ: {string.Join(", ", excluded.Select(f => Path.GetRelativePath(staging, f)))}");
            }
            if (options.ExcludeWebConfig)
            {
                // Chỉ file ở gốc site; Views\Web.config là một phần của ứng dụng MVC, thiếu thì view không chạy.
                var config = files.FirstOrDefault(f => Path.GetRelativePath(staging, f).Equals("web.config", StringComparison.OrdinalIgnoreCase));
                if (config is not null) { File.Delete(config); files = files.Where(f => f != config).ToArray(); }
                log.Report($"[{project.Name}] " + (config is null ? "Không có Web.config ở thư mục gốc để loại bỏ." : "Đã loại bỏ: " + Path.GetFileName(config)));
            }
            if (!options.CompressZip)
            {
                progress.Report(new("Đang hoàn tất", 0.95));
                token.ThrowIfCancellationRequested();
                if (layout.Length > 0) OutputLayout.MoveInto(staging, finalOutput);
                else Directory.Move(staging, finalOutput);
                progress.Report(new("Hoàn tất", 1));
                return finalOutput;
            }
            progress.Report(new("Đang đóng ZIP", 0.75));
            using (var stream = new FileStream(partial, FileMode.CreateNew))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                for (var i = 0; i < files.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var entry = archive.CreateEntry(Path.Combine(layout, Path.GetRelativePath(staging, files[i])).Replace('\\', '/'), CompressionLevel.Optimal);
                    using var source = File.OpenRead(files[i]);
                    using var target = entry.Open();
                    await source.CopyToAsync(target, token);
                    progress.Report(new("Đang đóng ZIP", 0.75 + 0.24 * (i + 1) / files.Length));
                }
            }
            token.ThrowIfCancellationRequested();
            File.Move(partial, finalOutput);
            progress.Report(new("Hoàn tất", 1));
            return finalOutput;
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
            catch (Exception ex) { log.Report("Không dọn được thư mục tạm: " + ex.Message); }
            try { if (File.Exists(partial)) File.Delete(partial); }
            catch (Exception ex) { log.Report("Không dọn được ZIP tạm: " + ex.Message); }
            try { File.Delete(targetsFile); }
            catch (Exception ex) { log.Report("Không dọn được file targets tạm: " + ex.Message); }
        }
    }
}
