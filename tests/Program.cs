using System.IO.Compression;
using ToolPublish;

if (args is ["--scan", var source])
{
    var watch = System.Diagnostics.Stopwatch.StartNew();
    var found = PublishService.ReadProjects(source, null);
    Console.WriteLine($"Scan: {found.Count} projects, {found.Count(p => p.IsLibrary)} libraries, {found.Count(p => p.CanPublish)} applications, {found.Count(p => p.DiscoveryError is not null)} unreadable; {watch.Elapsed.TotalSeconds:F2}s");
    foreach (var p in found) Console.WriteLine($"  {p.Kind,-9} {p.Framework,-8} {p.Name}");
    return;
}

// Không giữ compiler/build server có working directory trong source tạm.
Environment.SetEnvironmentVariable("MSBUILDDISABLENODEREUSE", "1");
Environment.SetEnvironmentVariable("DOTNET_CLI_USE_MSBUILD_SERVER", "0");
Environment.SetEnvironmentVariable("UseSharedCompilation", "false");
var root = Path.Combine(Path.GetTempPath(), "PublishStudio-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    await DockerTests.RunAsync(root);
    await DeployTests.RunAsync();
    var app = Path.Combine(root, "Source with spaces", "Sample App");
    Directory.CreateDirectory(app);
    var projectPath = Path.Combine(app, "Sample App.csproj");
    await File.WriteAllTextAsync(projectPath, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup></Project>");
    await File.WriteAllTextAsync(Path.Combine(app, "Program.cs"), "System.Console.WriteLine(\"Hello publish\");");
    var solution = Path.Combine(root, "Source with spaces", "Example.sln");
    await File.WriteAllTextAsync(solution, "Microsoft Visual Studio Solution File, Format Version 12.00\nProject(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"Sample App\", \"Sample App\\Sample App.csproj\", \"{7AF124A7-1F7B-4C2D-A9F1-B87C8A1914EC}\"\nEndProject\n");
    var items = PublishService.ReadProjects(root, solution);
    Check(items.Count == 1 && items[0].Name == "Sample App", "SLN membership and paths with spaces");
    var slnx = Path.Combine(root, "Source with spaces", "Example.slnx");
    await File.WriteAllTextAsync(slnx, "<Solution><Folder Name=\"/Apps/\"><Project Path=\"Sample App/Sample App.csproj\" /></Folder></Solution>");
    Check(PublishService.ReadProjects(root, slnx).Count == 1, "SLNX nested project discovery");
    var hidden = Path.Combine(root, "obj"); Directory.CreateDirectory(hidden);
    await File.WriteAllTextAsync(Path.Combine(hidden, "Ignored.csproj"), "<Project/>");
    Check(PublishService.ReadProjects(root, null).Count == 1, "Scan excludes build folders");
    var output = Path.Combine(root, "Zip output");
    var log = new InlineProgress<string>(_ => { });
    var options = new PublishOptions(output, "Release", null, false);
    var zip = await PublishService.PublishAsync(items[0], options, log, new InlineProgress<PublishProgress>(_ => { }), default);
    using (var archive = ZipFile.OpenRead(zip))
    {
        Check(archive.Entries.Any(e => e.FullName == "Sample App.dll"), "ZIP contains published assembly at archive root");
        Check(archive.Entries.Any(e => e.FullName.EndsWith(".runtimeconfig.json")), "ZIP contains runtime configuration");
    }
    Check(!Directory.EnumerateDirectories(output).Any() && !Directory.EnumerateFiles(output, "*.partial").Any(), "Successful publish cleans staging");
    // Force a compiler failure and ensure no extra ZIP is produced.
    await File.WriteAllTextAsync(Path.Combine(app, "Program.cs"), "invalid csharp code!!!");
    var failed = false;
    try { await PublishService.PublishAsync(items[0], options, log, new InlineProgress<PublishProgress>(_ => { }), default); }
    catch (InvalidOperationException) { failed = true; }
    Check(failed && Directory.GetFiles(output, "*.zip").Length == 1, "Failed build produces no ZIP and preserves previous results");
    Check(!Directory.EnumerateDirectories(output).Any(), "Failed publish cleans staging");
    // Delay in MSBuild makes cancellation deterministic while a child process is active.
    await File.WriteAllTextAsync(Path.Combine(app, "Program.cs"), "System.Console.WriteLine(\"Hello\");");
    await File.WriteAllTextAsync(projectPath, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup><Target Name=\"SlowPublish\" BeforeTargets=\"Publish\"><Exec Command=\"ping -n 30 127.0.0.1 &amp;gt; nul\" /></Target></Project>".Replace("&amp;gt;", "&gt;"));
    using var cts = new CancellationTokenSource();
    var cancelLog = new InlineProgress<string>(line => { if (line.Contains("Sample App ->")) cts.CancelAfter(500); });
    cts.CancelAfter(TimeSpan.FromSeconds(20));
    var canceled = false;
    try { await PublishService.PublishAsync(items[0], options, cancelLog, new InlineProgress<PublishProgress>(_ => { }), cts.Token); }
    catch (OperationCanceledException) { canceled = true; }
    Check(canceled, "Cancel stops an active dotnet publish process");
    Check(!Directory.EnumerateDirectories(output).Any() && Directory.GetFiles(output, "*.zip").Length == 1, "Canceled publish cleans staging and preserves completed ZIP");
    // Cancellation while streaming the archive must delete the partial ZIP.
    await File.WriteAllTextAsync(projectPath, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup></Project>");
    using var zipCts = new CancellationTokenSource();
    canceled = false;
    try { await PublishService.PublishAsync(items[0], options, log, new InlineProgress<PublishProgress>(p => { if (p.Fraction >= 0.75) zipCts.Cancel(); }), zipCts.Token); }
    catch (OperationCanceledException) { canceled = true; }
    Check(canceled && !Directory.GetFiles(output, "*.partial").Any() && !Directory.EnumerateDirectories(output).Any(), "Cancellation during ZIP removes partial file");
    var folderOutput = Path.Combine(root, "Uncompressed output");
    var folderOptions = options with { Output = folderOutput, CompressZip = false };
    var folderStages = new List<string>();
    var folder = await PublishService.PublishAsync(items[0], folderOptions, log,
        new InlineProgress<PublishProgress>(p => folderStages.Add(p.Stage)), default);
    Check(Directory.Exists(folder) && File.Exists(Path.Combine(folder, "Sample App.dll"))
        && File.Exists(Path.Combine(folder, "Sample App.runtimeconfig.json")), "Uncompressed output contains published files");
    Check(!Directory.GetFiles(folderOutput, "*.zip", SearchOption.AllDirectories).Any()
        && !folderStages.Contains("Đang đóng ZIP"), "Uncompressed mode skips ZIP creation and ZIP progress");
    var nextFolder = await PublishService.PublishAsync(items[0], folderOptions, log, new InlineProgress<PublishProgress>(_ => { }), default);
    Check(nextFolder != folder && File.Exists(Path.Combine(folder, "Sample App.dll")), "Repeated folder publish preserves previous result");
    using var folderCts = new CancellationTokenSource();
    canceled = false;
    try
    {
        await PublishService.PublishAsync(items[0], folderOptions, log,
            new InlineProgress<PublishProgress>(p => { if (p.Stage == "Đang hoàn tất") folderCts.Cancel(); }), folderCts.Token);
    }
    catch (OperationCanceledException) { canceled = true; }
    Check(canceled && Directory.GetDirectories(folderOutput).Length == 2
        && !Directory.GetDirectories(folderOutput, ".toolpublish-*").Any(), "Canceled folder output removes staging and preserves completed folders");
    await File.WriteAllTextAsync(Path.Combine(app, "Program.cs"), "invalid csharp code!!!");
    failed = false;
    try { await PublishService.PublishAsync(items[0], folderOptions, log, new InlineProgress<PublishProgress>(_ => { }), default); }
    catch (InvalidOperationException) { failed = true; }
    Check(failed && Directory.GetDirectories(folderOutput).Length == 2, "Failed uncompressed publish leaves no incomplete output");
    Check(System.Text.Json.JsonSerializer.Deserialize<Settings>("{}")!.CompressZip, "Old settings retain default ZIP mode");
    Check(!System.Text.Json.JsonSerializer.Deserialize<Settings>(System.Text.Json.JsonSerializer.Serialize(new Settings { CompressZip = false }))!.CompressZip,
        "Uncompressed preference survives settings serialization");
    var kinds = Path.Combine(root, "Project kinds");
    Directory.CreateDirectory(kinds);
    foreach (var (name, content) in new[]
    {
        ("ClassLibrary", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>"),
        ("ExplicitLibrary", "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Library</OutputType></PropertyGroup></Project>"),
        ("WebApp", "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>"),
        ("DesktopApp", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0-windows</TargetFramework><OutputType>WinExe</OutputType><UseWPF>true</UseWPF></PropertyGroup></Project>"),
        ("RazorLibrary", "<Project Sdk=\"Microsoft.NET.Sdk.Razor\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>")
    })
    {
        var dir = Path.Combine(kinds, name); Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, name + ".csproj"), content);
    }
    // SDK lookup must never run during discovery, including sources with an unavailable SDK.
    await File.WriteAllTextAsync(Path.Combine(kinds, "global.json"), "{\"sdk\":{\"version\":\"999.0.100\",\"rollForward\":\"disable\"}}");
    var scanWatch = System.Diagnostics.Stopwatch.StartNew();
    var scanUpdates = new List<ScanProgress>();
    var classified = PublishService.ReadProjects(kinds, null, progress: new InlineProgress<ScanProgress>(scanUpdates.Add));
    Check(scanWatch.Elapsed < TimeSpan.FromSeconds(5), "Discovery finishes promptly without SDK resolution");
    Check(scanUpdates.Count(p => p.Total == 5) == 5, "Discovery reports each project being read");
    using (var scanCts = new CancellationTokenSource())
    {
        var scanCanceled = false;
        try { PublishService.FindFiles(kinds, "*", scanCts.Token, new InlineProgress<ScanProgress>(_ => scanCts.Cancel())).ToArray(); }
        catch (OperationCanceledException) { scanCanceled = true; }
        Check(scanCanceled, "Folder traversal can be canceled");
    }
    using (var readCts = new CancellationTokenSource())
    {
        var readCanceled = false;
        try { PublishService.ReadProjects(kinds, null, readCts.Token, new InlineProgress<ScanProgress>(p => { if (p.Total > 0) readCts.Cancel(); })); }
        catch (OperationCanceledException) { readCanceled = true; }
        Check(readCanceled, "Project discovery can be canceled");
    }
    foreach (var item in classified)
    {
        var expectedLibrary = item.Name.Contains("Library");
        Check(item.IsLibrary == expectedLibrary, $"Correct project type: {item.Name}");
        item.Selected = true;
        Check(item.Selected == !expectedLibrary, $"Selection respects project type: {item.Name}");
    }
    var libraryRejected = false;
    try { await PublishService.PublishAsync(classified.First(p => p.IsLibrary), options, log, new InlineProgress<PublishProgress>(_ => { }), default); }
    catch (InvalidOperationException) { libraryRejected = true; }
    Check(libraryRejected, "Service refuses standalone library publish");
    var imported = Path.Combine(root, "Imported output type"); Directory.CreateDirectory(imported);
    await File.WriteAllTextAsync(Path.Combine(imported, "Directory.Build.props"), "<Project><PropertyGroup><OutputType>Exe</OutputType></PropertyGroup></Project>");
    await File.WriteAllTextAsync(Path.Combine(imported, "ImportedApp.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
    Check(!PublishService.ReadProjects(imported, null).Single().IsLibrary, "Shared OutputType is read without MSBuild");
    await File.WriteAllTextAsync(Path.Combine(imported, "Directory.Build.props"), "<Project><Import Project=\"$(MSBuildThisFileDirectory)App.props\" /></Project>");
    await File.WriteAllTextAsync(Path.Combine(imported, "App.props"), "<Project><PropertyGroup><OutputType Condition=\"'$(OutputType)' == ''\">Exe</OutputType></PropertyGroup><Import Project=\"Directory.Build.props\" /></Project>");
    Check(!PublishService.ReadProjects(imported, null).Single().IsLibrary, "Literal imports and default property conditions are read; import cycles do not hang");
    await File.WriteAllTextAsync(Path.Combine(imported, "Empty.csproj"), "");
    var withBrokenProject = PublishService.ReadProjects(imported, null);
    Check(withBrokenProject.Count == 2 && withBrokenProject.Count(p => p.CanPublish) == 1
        && withBrokenProject.Single(p => p.Name == "Empty").DiscoveryError is not null,
        "Malformed project is disabled without stopping discovery of valid projects");
    await OutputLayoutTests.RunAsync(root);
    await LegacyTests.RunAsync(root);
    Console.WriteLine("All smoke tests passed.");
}
finally
{
    for (var attempt = 0; ; attempt++)
    {
        try { Directory.Delete(root, true); break; }
        catch (IOException) when (attempt < 10) { await Task.Delay(300); }
    }
}

static void Check(bool condition, string description)
{
    if (!condition) throw new Exception("FAIL: " + description);
    Console.WriteLine("PASS: " + description);
}
sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
