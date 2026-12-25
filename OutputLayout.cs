using System.IO;
using System.Text.RegularExpressions;

namespace ToolPublish;

public class FolderNames
{
    public string Main { get; set; } = "";
    public string Sub { get; set; } = "";
}

/// <summary>Cấu trúc folder đầu ra do người dùng đặt, ví dụ giống thư mục site trên IIS.</summary>
public static class OutputLayout
{
    /// <returns>Đường dẫn tương đối "chính\con"; rỗng nếu cả hai ô đều trống.</returns>
    public static string RelativePath(string main, string sub)
    {
        var segments = Segments(main, "Folder chính").Concat(Segments(sub, "Folder con")).ToArray();
        return segments.Length == 0 ? "" : Path.Combine(segments);
    }

    // Cho phép nhiều cấp (apps\auth) nhưng không cho thoát ra ngoài folder đầu ra.
    private static string[] Segments(string value, string label)
    {
        if (value.Trim().Length == 0) return [];
        var segments = value.Split('\\', '/').Select(s => s.Trim()).ToArray();
        foreach (var segment in segments)
            if (segment.Length == 0 || segment.EndsWith('.') || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || Regex.IsMatch(segment, @"^(con|prn|aux|nul|com\d|lpt\d)(\..*)?$", RegexOptions.IgnoreCase))
                throw new InvalidOperationException($"{label} \"{value}\" không hợp lệ. Chỉ nhập tên folder, có thể nhiều cấp như apps\\auth; không nhập ổ đĩa, \"..\" hoặc ký tự đặc biệt.");
        return segments;
    }

    /// <summary>Báo lỗi trước khi publish nếu tên không hợp lệ hoặc hai project cùng ghi vào một folder.</summary>
    public static void Validate(IEnumerable<ProjectItem> projects)
    {
        var used = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var project in projects)
        {
            string path;
            try { path = RelativePath(project.MainFolder, project.SubFolder); }
            catch (InvalidOperationException ex) { throw new InvalidOperationException($"{project.Name}: {ex.Message}"); }
            if (path.Length > 0 && !used.TryAdd(path, project.Name))
                throw new InvalidOperationException($"{used[path]} và {project.Name} cùng xuất vào folder \"{path}\". Hãy đặt folder con khác nhau.");
        }
    }

    public static bool IsAppSettings(string path) =>
        Regex.IsMatch(Path.GetFileName(path), @"^appsettings(\..+)?\.json$", RegexOptions.IgnoreCase);

    /// <summary>Chuyển file vào folder đích; đích có thể đã tồn tại khi folder của project khác nằm bên trong.</summary>
    public static void MoveInto(string source, string target)
    {
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Move(file, destination, overwrite: true);
        }
    }
}

/// <summary>Một dòng trong cây folder đầu ra. Path rỗng: project chưa đặt folder.</summary>
public class OutputTreeRow
{
    public string Path { get; init; } = "";
    public string Name { get; init; } = "";
    public int Depth { get; init; }
    public ProjectItem? Project { get; init; }
    public string ProjectNames { get; init; } = "";
    public string Error { get; init; } = "";
}

public static class OutputTree
{
    public static List<OutputTreeRow> Build(IEnumerable<ProjectItem> projects)
    {
        var folders = new Dictionary<string, List<ProjectItem>>(StringComparer.OrdinalIgnoreCase);
        var unset = new List<OutputTreeRow>();
        foreach (var project in projects)
        {
            var path = ""; var error = "";
            try { path = OutputLayout.RelativePath(project.MainFolder, project.SubFolder); }
            catch (InvalidOperationException) { error = $"Tên folder không hợp lệ: {project.MainFolder}\\{project.SubFolder}"; }
            if (path.Length == 0) { unset.Add(new() { Project = project, ProjectNames = project.Name, Error = error }); continue; }
            for (var parent = Path.GetDirectoryName(path); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent)) folders.TryAdd(parent, []);
            if (!folders.TryGetValue(path, out var items)) folders[path] = items = [];
            items.Add(project);
        }
        // '\0' xếp trước mọi ký tự nên folder cha luôn đứng ngay trước các folder con của nó.
        return folders.OrderBy(f => f.Key.Replace(Path.DirectorySeparatorChar, '\0'), StringComparer.OrdinalIgnoreCase).Select(f => new OutputTreeRow
        {
            Path = f.Key, Name = Path.GetFileName(f.Key), Depth = f.Key.Count(c => c == Path.DirectorySeparatorChar),
            Project = f.Value.FirstOrDefault(), ProjectNames = string.Join(", ", f.Value.Select(p => p.Name)),
            Error = f.Value.Count > 1 ? "Trùng folder, hãy đổi tên" : ""
        }).Concat(unset.OrderBy(r => r.ProjectNames, StringComparer.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>Đổi tên một folder và mọi đường dẫn bên trong; tên rỗng sẽ bỏ cấp folder đó.</summary>
    /// <returns>Đường dẫn mới của folder.</returns>
    public static string Rename(IEnumerable<ProjectItem> projects, OutputTreeRow row, string name)
    {
        var renamed = OutputLayout.RelativePath(name, "");
        if (row.Path.Length == 0) { SetPath(row.Project!, renamed); return renamed; }
        var target = Path.Combine(Path.GetDirectoryName(row.Path) ?? "", renamed);
        foreach (var project in projects)
        {
            string path;
            try { path = OutputLayout.RelativePath(project.MainFolder, project.SubFolder); }
            catch (InvalidOperationException) { continue; }
            if (path.Equals(row.Path, StringComparison.OrdinalIgnoreCase)) SetPath(project, target);
            else if (path.StartsWith(row.Path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                SetPath(project, Path.Combine(target, path[(row.Path.Length + 1)..]));
        }
        return target;
    }

    private static void SetPath(ProjectItem project, string path)
    {
        var parts = path.Split(Path.DirectorySeparatorChar, 2);
        project.MainFolder = parts[0]; project.SubFolder = parts.Length > 1 ? parts[1] : "";
    }
}
