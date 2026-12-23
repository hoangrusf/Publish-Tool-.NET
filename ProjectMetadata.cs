using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ToolPublish;

// Lightweight discovery; the actual publish still uses the project's full MSBuild evaluation.
internal static class ProjectMetadata
{
    public static string ReadOutputType(string project, XDocument document)
    {
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["MSBuildProjectDirectory"] = Path.GetDirectoryName(project)!,
            ["Configuration"] = "Release"
        };
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string Expand(string value) => Regex.Replace(value, @"\$\(([^)]+)\)", m => properties.GetValueOrDefault(m.Groups[1].Value, ""));
        bool Applies(XElement element)
        {
            var condition = (string?)element.Attribute("Condition");
            if (string.IsNullOrWhiteSpace(condition)) return true;
            var match = Regex.Match(Expand(condition), "^\\s*['\"](.*?)['\"]\\s*(==|!=)\\s*['\"](.*?)['\"]\\s*$");
            if (!match.Success) return true; // Unsupported conditions are only approximated during discovery.
            var equal = string.Equals(match.Groups[1].Value, match.Groups[3].Value, StringComparison.OrdinalIgnoreCase);
            return match.Groups[2].Value == "==" ? equal : !equal;
        }
        void Read(string file, XDocument? xml = null)
        {
            if (!visited.Add(Path.GetFullPath(file)) || visited.Count > 64) return;
            if (xml is null && !File.Exists(file)) return;
            var previousDirectory = properties.GetValueOrDefault("MSBuildThisFileDirectory", "");
            properties["MSBuildThisFileDirectory"] = Path.GetDirectoryName(file)! + Path.DirectorySeparatorChar;
            try
            {
                foreach (var element in (xml ?? XDocument.Load(file)).Root!.Elements())
                {
                    if (!Applies(element)) continue;
                    if (element.Name.LocalName == "PropertyGroup")
                    {
                        foreach (var property in element.Elements().Where(Applies)) properties[property.Name.LocalName] = Expand(property.Value.Trim());
                    }
                    else if (element.Name.LocalName == "Import" && element.Attribute("Sdk") is null)
                    {
                        var import = Expand((string?)element.Attribute("Project") ?? "");
                        if (import.Length > 0 && import.IndexOfAny(['$', '*', '?']) < 0)
                            Read(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, import)));
                    }
                }
            }
            finally { properties["MSBuildThisFileDirectory"] = previousDirectory; }
        }
        string? FindShared(string name)
        {
            for (var directory = new DirectoryInfo(Path.GetDirectoryName(project)!); directory is not null; directory = directory.Parent)
            {
                var candidate = Path.Combine(directory.FullName, name);
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }
        if (FindShared("Directory.Build.props") is { } props) Read(props);
        Read(project, document);
        if (FindShared("Directory.Build.targets") is { } targets) Read(targets);
        return properties.GetValueOrDefault("OutputType", "");
    }
}
