using System.Diagnostics;
using System.IO;
using System.Xml.Linq;

namespace ToolPublish;

// Project .NET Framework kiểu cũ (không có Sdk): `dotnet publish` không build được, phải dùng MSBuild của Visual Studio.
internal static class LegacyBuild
{
    private const string WebProjectGuid = "349c5851-65df-11da-9384-00065b846f21";

    public static bool IsLegacy(XDocument xml) => xml.Root is { } root && root.Attribute("Sdk") is null
        && !root.Descendants().Any(e => e.Name.LocalName == "Sdk" || (e.Name.LocalName == "Import" && e.Attribute("Sdk") is not null))
        && root.Descendants().Any(e => e.Name.LocalName == "TargetFrameworkVersion");

    // Web ASP.NET Framework luôn khai báo OutputType=Library nên không thể dựa vào OutputType.
    public static bool IsWeb(XDocument xml) => xml.Descendants().Any(e =>
        (e.Name.LocalName == "ProjectTypeGuids" && e.Value.Contains(WebProjectGuid, StringComparison.OrdinalIgnoreCase))
        || (e.Name.LocalName == "Import" && ((string?)e.Attribute("Project") ?? "").EndsWith("Microsoft.WebApplication.targets", StringComparison.OrdinalIgnoreCase)));

    public static string? FindMSBuild(bool web)
    {
        var vswhere = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "Installer", "vswhere.exe");
        if (!File.Exists(vswhere)) return null;
        var start = new ProcessStartInfo(vswhere) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
        foreach (var arg in new[] { "-products", "*", "-requires", "Microsoft.Component.MSBuild", "-sort", "-utf8", "-property", "installationPath" }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var installations = process.StandardOutput.ReadToEnd().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        process.WaitForExit();
        foreach (var root in installations)
        {
            var msbuild = new[] { "Current", "15.0" }.Select(v => Path.Combine(root, "MSBuild", v, "Bin", "MSBuild.exe")).FirstOrDefault(File.Exists);
            if (msbuild is null) continue;
            var extensions = Path.Combine(root, "MSBuild", "Microsoft", "VisualStudio");
            if (!web || (Directory.Exists(extensions) && Directory.GetDirectories(extensions, "v*")
                .Any(v => File.Exists(Path.Combine(v, "WebApplications", "Microsoft.WebApplication.targets"))))) return msbuild;
        }
        return null;
    }

    public static ProcessStartInfo CreateStart(string project, bool web, string configuration, string staging, string targetsFile)
    {
        var msbuild = FindMSBuild(web) ?? throw new InvalidOperationException(
            "Project .NET Framework cần MSBuild của Visual Studio hoặc Build Tools" + (web ? " có workload \"ASP.NET and web development\"." : "."));
        var start = new ProcessStartInfo(msbuild);
        // `dotnet run` truyền các biến này xuống, khiến MSBuild của Visual Studio nạp nhầm SDK.
        foreach (var name in new[] { "MSBuildSDKsPath", "MSBuildExtensionsPath", "MSBUILD_EXE_PATH" }) start.Environment.Remove(name);
        foreach (var arg in new[] { project, "-restore", "-nologo", "-verbosity:minimal", "-maxCpuCount", "-nodeReuse:false", "-p:Configuration=" + Escape(configuration) }) start.ArgumentList.Add(arg);
        if (web)
        {
            // Gọi target WebPublish thay vì DeployOnBuild để web project được tham chiếu không bị publish lẫn vào đây.
            start.ArgumentList.Add("-t:Build;WebPublish");
            start.ArgumentList.Add("-p:WebPublishMethod=FileSystem");
            start.ArgumentList.Add("-p:PublishUrl=" + Escape(staging));
        }
        else
        {
            // Không đổi OutDir: project cũ thường tìm DLL tham chiếu ngay trong bin của nó. Build bình thường rồi chép ra.
            File.WriteAllText(targetsFile, """
                <Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
                  <Target Name="ToolPublishCopy" DependsOnTargets="Build">
                    <ItemGroup><ToolPublishFile Include="$(OutDir)**\*" /></ItemGroup>
                    <Copy SourceFiles="@(ToolPublishFile)" DestinationFiles="@(ToolPublishFile->'$(ToolPublishDir)\%(RecursiveDir)%(Filename)%(Extension)')" />
                  </Target>
                </Project>
                """);
            start.ArgumentList.Add("-t:ToolPublishCopy");
            start.ArgumentList.Add("-p:CustomAfterMicrosoftCommonTargets=" + Escape(targetsFile));
            start.ArgumentList.Add("-p:ToolPublishDir=" + Escape(staging));
        }
        return start;
    }

    private static string Escape(string value) => value.Replace("%", "%25").Replace(";", "%3B").Replace(",", "%2C");
}
