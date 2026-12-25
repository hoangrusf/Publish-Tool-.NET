using ToolPublish;

internal static class LegacyTests
{
    public static async Task RunAsync(string root)
    {
        void Check(bool ok, string name) { if (!ok) throw new Exception("FAILED: " + name); Console.WriteLine("PASS " + name); }
        var source = Path.Combine(root, "Legacy source, 100%");
        string Project(string type, string guids, string items, string imports) => $"""
            <Project ToolsVersion="12.0" DefaultTargets="Build" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <Import Project="$(MSBuildExtensionsPath)\$(MSBuildToolsVersion)\Microsoft.Common.props" />
              <PropertyGroup><Configuration Condition=" '$(Configuration)' == '' ">Debug</Configuration><Platform Condition=" '$(Platform)' == '' ">AnyCPU</Platform>
                {guids}<OutputType>{type}</OutputType><TargetFrameworkVersion>v4.8</TargetFrameworkVersion></PropertyGroup>
              <PropertyGroup Condition=" '$(Configuration)' == 'Release' "><OutputPath>{(guids.Length > 0 ? "bin\\" : "bin\\Release\\")}</OutputPath></PropertyGroup>
              <ItemGroup><Reference Include="System" /><Compile Include="Code.cs" />{items}</ItemGroup>
              <Import Project="$(MSBuildToolsPath)\Microsoft.CSharp.targets" />{imports}
            </Project>
            """;
        const string guid = "<ProjectTypeGuids>{349C5851-65df-11da-9384-00065b846f21};{fae04ec0-301f-11d3-bf4b-00c04f79efbc}</ProjectTypeGuids>";
        const string web = "<Import Project=\"$(MSBuildExtensionsPath32)\\Microsoft\\VisualStudio\\v$(VisualStudioVersion)\\WebApplications\\Microsoft.WebApplication.targets\" />";
        foreach (var (name, project, code) in new[]
        {
            ("OldWeb", Project("Library", guid, "<Content Include=\"Web.config\" /><Content Include=\"Views\\Web.config\" /><ProjectReference Include=\"..\\OldLibrary\\OldLibrary.csproj\" />", web), "public class Page { }"),
            ("OldService", Project("WinExe", "", "<ProjectReference Include=\"..\\OldLibrary\\OldLibrary.csproj\" />", ""), "class P { static void Main() { } }"),
            ("OldLibrary", Project("Library", "", "", ""), "public class Lib { }")
        })
        {
            var dir = Path.Combine(source, name); Directory.CreateDirectory(dir);
            await File.WriteAllTextAsync(Path.Combine(dir, name + ".csproj"), project);
            await File.WriteAllTextAsync(Path.Combine(dir, "Code.cs"), code);
            await File.WriteAllTextAsync(Path.Combine(dir, "Web.config"), "<configuration />");
            Directory.CreateDirectory(Path.Combine(dir, "Views")); await File.WriteAllTextAsync(Path.Combine(dir, "Views", "Web.config"), "<configuration />");
        }
        var items = PublishService.ReadProjects(source, null).ToDictionary(p => p.Name);
        Check(!items["OldWeb"].IsLibrary && items["OldWeb"].CanPublish, "ASP.NET Framework web app declared as Library is an application");
        Check(!items["OldService"].IsLibrary && items["OldLibrary"].IsLibrary, ".NET Framework exe and class library keep their type");
        if (LegacyBuild.FindMSBuild(web: true) is null) { Console.WriteLine("SKIP .NET Framework publish (no Visual Studio MSBuild)"); return; }
        var lines = new List<string>();
        var options = new PublishOptions(Path.Combine(root, "Legacy output"), "Release", "win-x64", true, false);
        async Task<string> Publish(string name)
        {
            try { return await PublishService.PublishAsync(items[name], options, new InlineProgress<string>(l => { lock (lines) lines.Add(l); }), new InlineProgress<PublishProgress>(_ => { }), default); }
            catch { Console.WriteLine(string.Join(Environment.NewLine, lines.TakeLast(20))); throw; }
        }
        var site = await Publish("OldWeb");
        Check(File.Exists(Path.Combine(site, "Web.config")) && File.Exists(Path.Combine(site, "bin", "OldWeb.dll")) && File.Exists(Path.Combine(site, "bin", "OldLibrary.dll"))
            && !File.Exists(Path.Combine(site, "Code.cs")), "ASP.NET Framework site is published with its bin and references, without source");
        options = options with { ExcludeWebConfig = true };
        var kept = await Publish("OldWeb");
        Check(!File.Exists(Path.Combine(kept, "Web.config")) && File.Exists(Path.Combine(kept, "Views", "Web.config")) && File.Exists(Path.Combine(kept, "bin", "OldWeb.dll")),
            "Only the site's root Web.config is excluded");
        var service = await Publish("OldService");
        Check(File.Exists(Path.Combine(service, "OldService.exe")) && File.Exists(Path.Combine(service, "OldLibrary.dll")), ".NET Framework exe is published with its references");
        Check(!Directory.GetDirectories(options.Output, ".toolpublish-*").Any() && !Directory.GetFiles(Path.GetTempPath(), "toolpublish-*.targets").Any(), "Legacy publish cleans temporary files");
    }
}
