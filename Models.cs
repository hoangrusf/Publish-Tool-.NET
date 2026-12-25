using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace ToolPublish;

public class ProjectItem : INotifyPropertyChanged
{
    public required string Name { get; init; }
    public required string FilePath { get; init; }
    public string Framework { get; init; } = "Tự động";
    public bool IsTest { get; init; }
    public bool IsLibrary { get; init; }
    public string? DiscoveryError { get; init; }
    [JsonIgnore] public string Description => DiscoveryError is null ? FilePath : FilePath + Environment.NewLine + DiscoveryError;
    [JsonIgnore] public bool CanPublish => (!IsLibrary || IsTest) && DiscoveryError is null;
    [JsonIgnore] public string Kind => IsTest ? "Test" : IsLibrary ? "Library" : "Ứng dụng";
    private bool selectionEnabled = true;
    [JsonIgnore] public bool SelectionEnabled { get => selectionEnabled && CanPublish; set { selectionEnabled = value; Notify(); } }
    private bool selected = true;
    public bool Selected
    {
        get => selected && CanPublish;
        set { var next = value && CanPublish; if (selected == next) return; selected = next; Notify(); }
    }
    private string status = "Sẵn sàng";
    public string Status { get => status; set { status = value; Notify(); Notify(nameof(IsSuccess)); Notify(nameof(HasError)); } }
    [JsonIgnore] public bool IsSuccess => Status == "✓ Hoàn tất";
    [JsonIgnore] public bool HasError => Status is "✕ Lỗi" or "Không đọc được";
    private string mainFolder = "", subFolder = "";
    // Lưu trong Settings.ProjectFolders để không mất khi đổi solution hoặc Refresh.
    [JsonIgnore] public string MainFolder { get => mainFolder; set { mainFolder = value; Notify(); } }
    [JsonIgnore] public string SubFolder { get => subFolder; set { subFolder = value; Notify(); } }
    public string? OutputPath { get; set; }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}

public record SolutionItem(string Name, string? FilePath)
{
    public override string ToString() => Name;
}
public record PublishOptions(string Output, string Configuration, string? Runtime, bool SelfContained, bool CompressZip = true,
    bool ExcludeAppSettings = false, string BatchFolder = "", bool ExcludeWebConfig = false);
public record PublishProgress(string Stage, double Fraction);
public record ScanProgress(string Message, int Current = 0, int Total = 0);
public class Settings
{
    public string Source { get; set; } = "";
    public string Output { get; set; } = "";
    public string Configuration { get; set; } = "Release";
    public string Runtime { get; set; } = "Mặc định";
    public bool SelfContained { get; set; }
    public bool SkipTests { get; set; } = true;
    public bool CompressZip { get; set; } = true;
    public bool ExcludeAppSettings { get; set; }
    public bool ExcludeWebConfig { get; set; }
    public Dictionary<string, FolderNames> ProjectFolders { get; set; } = [];
    public bool PublishAll { get; set; } = true;
    public string? SelectedSolutionPath { get; set; }
    public List<SolutionItem> Solutions { get; set; } = [];
    public List<ProjectItem> Projects { get; set; } = [];
    public string[]? DiscoveredProjects { get; set; }
    public bool HasProjectSnapshot { get; set; }
    public string SearchQuery { get; set; } = "";
    public bool ShowLibraries { get; set; }
    public bool ShowTests { get; set; }
    public bool ShowTree { get; set; }
    public bool PublishDotNet { get; set; } = true;
    public bool BuildDocker { get; set; }
    public bool PushDocker { get; set; }
    public bool DeployDocker { get; set; }
    public ServerSettings Server { get; set; } = new();
    public string PushRegistry { get; set; } = "";
    public List<string> RegistryHistory { get; set; } = [];
    public string[] ComposeFiles { get; set; } = [];
    public List<DockerServiceItem> DockerServices { get; set; } = [];
}

public class ServerSettings
{
    public string Host { get; set; } = "";
    public string Port { get; set; } = "22";
    public string Username { get; set; } = "";
    public string ProtectedPassword { get; set; } = "";
    public string ComposeDirectory { get; set; } = "";
    public string ComposeFiles { get; set; } = "";
    public string HostKeyFingerprint { get; set; } = "";
    public bool UseSudo { get; set; } = true;
}

public class DockerServiceItem : INotifyPropertyChanged
{
    public string Name { get; set; } = "";
    private string image = "";
    public string Image { get => image; set { image = value; PropertyChanged?.Invoke(this, new(nameof(Image))); } }
    private string pushImage = "";
    [JsonIgnore] public string PushImage { get => pushImage; set { pushImage = value; PropertyChanged?.Invoke(this, new(nameof(PushImage))); } }
    public string Dockerfile { get; set; } = "";
    public bool Selected { get; set; }
    private string status = "Sẵn sàng";
    public string Status { get => status; set { status = value; PropertyChanged?.Invoke(this, new(nameof(Status))); } }
    public event PropertyChangedEventHandler? PropertyChanged;
}
