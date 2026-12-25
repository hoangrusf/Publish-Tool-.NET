using System.IO.Compression;
using ToolPublish;

internal static class OutputLayoutTests
{
    public static async Task RunAsync(string root)
    {
        Check(OutputLayout.RelativePath(" AXDD ", "apps/auth") == Path.Combine("AXDD", "apps", "auth")
            && OutputLayout.RelativePath("", "auth") == "auth" && OutputLayout.RelativePath("AXDD", "") == "AXDD"
            && OutputLayout.RelativePath("", " ") == "", "Main and sub folders are combined; either can be empty");
        foreach (var invalid in new[] { "..", "a\\..\\b", "C:\\inetpub", "\\\\server\\share", "/abs", "a?b", "con", "nul.txt", "ten." })
            Check(Throws(() => OutputLayout.RelativePath(invalid, "")) && Throws(() => OutputLayout.RelativePath("", invalid)), "Reject unsafe folder name: " + invalid);
        ProjectItem Item(string name, string main, string sub) => new() { Name = name, FilePath = name + ".csproj", MainFolder = main, SubFolder = sub };
        Check(Throws(() => OutputLayout.Validate([Item("A", "Site", "api"), Item("B", "site", "API")])), "Two projects cannot share one folder");
        OutputLayout.Validate([Item("A", "", ""), Item("B", "", ""), Item("C", "Site", ""), Item("D", "Site", "api")]);
        Check(OutputLayout.IsAppSettings("x/appsettings.json") && OutputLayout.IsAppSettings("AppSettings.Production.json")
            && !OutputLayout.IsAppSettings("myappsettings.json") && !OutputLayout.IsAppSettings("App.deps.json"), "Only appsettings files match");

        var items = new[] { Item("Web", "AXDD", ""), Item("Auth", "AXDD", "apps/auth"), Item("Other", "AXDD2", "x"), Item("New", "", "") };
        var rows = OutputTree.Build(items);
        Check(rows.Select(r => $"{r.Depth}:{r.Name}:{r.ProjectNames}").SequenceEqual(["0:AXDD:Web", "1:apps:", "2:auth:Auth", "0:AXDD2:", "1:x:Other", "0::New"]),
            "Output tree lists parents before children and unset projects last");
        OutputTree.Rename(items, rows[0], "Portal");
        Check(items[0].MainFolder == "Portal" && items[1] is { MainFolder: "Portal", SubFolder: "apps\\auth" } && items[2].MainFolder == "AXDD2", "Renaming a parent folder updates every project inside it only");
        OutputTree.Rename(items, OutputTree.Build(items).Single(r => r.Name == "apps"), "");
        Check(items[1].SubFolder == "auth", "Clearing a folder name removes that level");
        OutputTree.Rename(items, OutputTree.Build(items).Last(), "Portal\\auth");
        Check(OutputTree.Build(items).Any(r => r.Error.Length > 0) && Throws(() => OutputLayout.Validate(items)), "Tree flags duplicate folders");
        Check(Throws(() => OutputTree.Rename(items, OutputTree.Build(items)[0], "..")) && items[0].MainFolder == "Portal", "Invalid rename changes nothing");

        var source = Path.Combine(root, "Layout source"); Directory.CreateDirectory(source);
        var path = Path.Combine(source, "Site.csproj");
        await File.WriteAllTextAsync(path, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup><ItemGroup><None Update=\"*.json\" CopyToPublishDirectory=\"Always\" /></ItemGroup></Project>");
        await File.WriteAllTextAsync(Path.Combine(source, "Program.cs"), "System.Console.WriteLine();");
        foreach (var file in new[] { "appsettings.json", "appsettings.Production.json", "other.json" }) await File.WriteAllTextAsync(Path.Combine(source, file), "{}");
        var output = Path.Combine(root, "Layout output");
        var options = new PublishOptions(output, "Release", null, false, CompressZip: false, ExcludeAppSettings: true, BatchFolder: "Publish_1");
        var batch = Path.Combine(output, "Publish_1");
        Task<string> Publish(string main, string sub, PublishOptions o) => PublishService.PublishAsync(
            new() { Name = "Site", FilePath = path, MainFolder = main, SubFolder = sub }, o, new Ignore<string>(), new Ignore<PublishProgress>(), default);
        // App con trước, site cha sau: folder cha đã tồn tại khi publish site cha.
        var child = await Publish("AXDD", "api", options);
        var parent = await Publish("AXDD", "", options with { ExcludeAppSettings = false });
        Check(child == Path.Combine(batch, "AXDD", "api") && File.Exists(Path.Combine(child, "Site.dll"))
            && parent == Path.Combine(batch, "AXDD") && File.Exists(Path.Combine(parent, "Site.dll")), "Projects are published into one IIS-like tree, including nested apps");
        Check(!Directory.GetFiles(child, "appsettings*").Any() && File.Exists(Path.Combine(child, "other.json"))
            && Directory.GetFiles(parent, "appsettings*").Length == 2, "Appsettings are excluded only when requested");
        var zip = await Publish("AXDD", "api", options with { CompressZip = true });
        using (var archive = ZipFile.OpenRead(zip))
            Check(archive.Entries.All(e => e.FullName.StartsWith("AXDD/api/")) && !archive.Entries.Any(e => e.Name.StartsWith("appsettings")),
                "ZIP contains the configured folders without appsettings");
        Check(!Directory.GetDirectories(output, ".toolpublish-*").Any(), "Custom folder publish cleans staging");
    }

    private static bool Throws(Action action) { try { action(); return false; } catch (InvalidOperationException) { return true; } }
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("FAIL: " + message);
        Console.WriteLine("PASS: " + message);
    }
    private sealed class Ignore<T> : IProgress<T> { public void Report(T value) { } }
}
