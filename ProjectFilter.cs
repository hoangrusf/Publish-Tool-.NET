using System.Globalization;
using System.Text;

namespace ToolPublish;

public static class ProjectFilter
{
    public static bool IsVisible(ProjectItem project, string query, bool showLibraries, bool showTests)
        => (project.IsTest ? showTests : !project.IsLibrary || showLibraries) && Matches(project.Name, query);

    public static bool Matches(string name, string query)
    {
        var normalized = Normalize(name);
        return query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).All(term =>
        {
            var keyword = Normalize(term);
            if (normalized.Contains(keyword, StringComparison.Ordinal)) return true;
            var index = 0;
            foreach (var character in normalized)
                if (index < keyword.Length && character == keyword[index]) index++;
            return index == keyword.Length;
        });
    }

    private static string Normalize(string value)
    {
        var result = new StringBuilder();
        foreach (var character in value.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark && char.IsLetterOrDigit(character))
                result.Append(character is 'đ' or 'Đ' ? 'd' : char.ToLowerInvariant(character));
        return result.ToString();
    }
}
