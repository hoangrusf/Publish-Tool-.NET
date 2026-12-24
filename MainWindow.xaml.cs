using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ToolPublish;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<ProjectItem> projects = [];
    private readonly ICollectionView projectView;
    private readonly string settingsPath;
    private readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private CancellationTokenSource? cancellation;
    private bool scanning;
    private bool updatingSelection;
    private bool loaded;
    private string[]? discoveredProjects;
    private bool restoring;
    private bool mouseSelectingProject;
    private string[] composeFiles = [];
    private readonly ObservableCollection<DockerServiceItem> dockerServices = [];
    private readonly List<string> registryHistory = [];

    public MainWindow() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PublishStudio", "settings.json")) { }

    internal MainWindow(string settingsPath)
    {
        this.settingsPath = settingsPath;
        InitializeComponent();
        DockerList.ItemsSource = dockerServices;
        BuildDockerBox.Click += (_, _) => ScheduleSave();
        PushDockerBox.Click += (_, _) => ScheduleSave();
        DependencyPropertyDescriptor.FromProperty(ComboBox.TextProperty, typeof(ComboBox))
            .AddValueChanged(RegistryBox, (_, _) => { if (loaded && !restoring) { UpdatePushPreview(); ScheduleSave(); } });
        RegistryBox.LostKeyboardFocus += (_, _) => RememberRegistry();
        projectView = CollectionViewSource.GetDefaultView(projects);
        projectView.Filter = item => item is ProjectItem project && ProjectFilter.IsVisible(project,
            SearchBox.Text, ShowLibrariesBox.IsChecked == true, ShowTestsBox.IsChecked == true);
        ProjectList.ItemsSource = projectView;
        projects.CollectionChanged += (_, e) =>
        {
            if (e.OldItems is not null) foreach (ProjectItem item in e.OldItems) item.PropertyChanged -= Project_PropertyChanged;
            if (e.NewItems is not null) foreach (ProjectItem item in e.NewItems) item.PropertyChanged += Project_PropertyChanged;
        };
        ConfigCombo.SelectionChanged += (_, _) => ScheduleSave();
        RuntimeCombo.SelectionChanged += (_, _) => ScheduleSave();
        SelfContainedBox.Click += (_, _) => ScheduleSave();
        CompressZipBox.Click += (_, _) => ScheduleSave();
        saveTimer.Tick += (_, _) => { saveTimer.Stop(); SaveSettings(); };
        Loaded += (_, _) =>
        {
            if (loaded) return;
            try
            {
                if (SettingsStore.Load(settingsPath) is { } settings)
                {
                    RestoreSession(settings);
                    StatusText.Text = "Đã khôi phục phiên trước";
                    SummaryText.Text = settings.HasProjectSnapshot ? "Nhấn Refresh khi cần cập nhật danh sách từ source." : "Nhấn Refresh để tải danh sách project lần đầu.";
                    AppendLog("Đã khôi phục thiết lập và danh sách đã lưu.");
                }
            }
            catch (Exception ex) { AppendLog("Không khôi phục được thiết lập: " + ex.Message); }
            finally { loaded = true; }
        };
    }

    private void RestoreSession(Settings settings)
    {
        restoring = true;
        try
        {
            SourceBox.Text = settings.Source; OutputBox.Text = settings.Output;
            ConfigCombo.SelectedIndex = settings.Configuration == "Debug" ? 1 : 0;
            RuntimeCombo.SelectedIndex = 0;
            foreach (ComboBoxItem item in RuntimeCombo.Items) if ((string)item.Content == settings.Runtime) RuntimeCombo.SelectedItem = item;
            SelfContainedBox.IsChecked = settings.SelfContained; SkipTestsBox.IsChecked = settings.SkipTests;
            CompressZipBox.IsChecked = settings.CompressZip; AllBox.IsChecked = settings.PublishAll;
            SearchBox.Text = settings.SearchQuery;
            ShowLibrariesBox.IsChecked = settings.ShowLibraries; ShowTestsBox.IsChecked = settings.ShowTests;
            BuildDockerBox.IsChecked = settings.BuildDocker; PushDockerBox.IsChecked = settings.PushDocker;
            registryHistory.Clear(); registryHistory.AddRange(settings.RegistryHistory);
            RegistryBox.ItemsSource = null;
            RegistryBox.ItemsSource = new[] { "", "172.16.15.140:5000" }.Concat(registryHistory).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            RegistryBox.Text = settings.PushRegistry;
            composeFiles = settings.ComposeFiles;
            ComposeFilesBox.Text = string.Join(" | ", composeFiles);
            dockerServices.Clear();
            foreach (var service in settings.DockerServices)
            {
                if (service.Status is "Đang build" or "Đang push" or "Đang tag image") service.Status = "Sẵn sàng";
                dockerServices.Add(service);
            }
            UpdatePushPreview();
            discoveredProjects = settings.DiscoveredProjects;
            SolutionCombo.Items.Clear();
            foreach (var solution in settings.Solutions) SolutionCombo.Items.Add(solution);
            SolutionCombo.SelectedItem = SolutionCombo.Items.OfType<SolutionItem>().FirstOrDefault(s => string.Equals(s.FilePath, settings.SelectedSolutionPath, StringComparison.OrdinalIgnoreCase));
            foreach (var item in projects) item.PropertyChanged -= Project_PropertyChanged;
            projects.Clear();
            foreach (var item in settings.Projects)
            {
                if (item.Status is "Đang chờ" or "Đang publish" or "Đang đóng ZIP" or "Đang hoàn tất")
                    item.Status = item.IsLibrary && !item.IsTest ? "Thư viện" : "Sẵn sàng";
                projects.Add(item);
            }
            ApplySelection();
            projectView.Refresh();
            UpdateProjectCount();
        }
        finally { restoring = false; }
    }

    private void UpdateProjectCount()
    {
        var visible = projectView.Cast<ProjectItem>().Count();
        EmptyState.Visibility = visible == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyTitle.Text = projects.Count == 0 ? "Dự án của bạn sẽ xuất hiện ở đây" : "Không tìm thấy project phù hợp";
        EmptyHint.Text = projects.Count == 0 ? "Bắt đầu bằng cách chọn thư mục source code" : "Thử từ khóa khác hoặc bật hiện library/test";
        ProjectCount.Text = $"Hiển thị {visible}/{projects.Count} project · {projects.Count(p => p.Selected && IsEligible(p))} đã chọn (toàn solution)";
        ProgressText.Text = $"{projects.Count} project";
    }

    private void Project_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ProjectItem.Selected) || restoring || updatingSelection || scanning) return;
        if (sender is ProjectItem project && !IsEligible(project) && project.Selected)
        {
            updatingSelection = true; project.Selected = false; updatingSelection = false;
        }
        SyncSelectAll(); UpdateProjectCount(); ScheduleSave();
    }

    private void ProjectFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (!loaded || restoring) return;
        projectView.Refresh(); UpdateProjectCount(); ScheduleSave();
    }

    private bool IsEligible(ProjectItem project) => project.CanPublish && !(SkipTestsBox.IsChecked == true && project.IsTest);

    private void ProjectList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        mouseSelectingProject = true;
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => mouseSelectingProject = false));
    }

    private void ProjectList_PreviewKeyDown(object sender, KeyEventArgs e) => mouseSelectingProject = false;

    private void ProjectRow_RequestBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        // Focusing a partially visible row/checkbox must not scroll it away from the pointer.
        // Keyboard navigation still brings the focused row into view normally.
        if (mouseSelectingProject || Mouse.LeftButton == MouseButtonState.Pressed) e.Handled = true;
    }

    private void SyncSelectAll()
    {
        var eligible = projects.Where(IsEligible).ToArray();
        updatingSelection = true;
        AllBox.IsChecked = eligible.Length > 0 && eligible.All(p => p.Selected);
        updatingSelection = false;
    }

    private void ScheduleSave()
    {
        if (!loaded || restoring || scanning || updatingSelection) return;
        saveTimer.Stop(); saveTimer.Start();
    }

    private void AppendLog(string message)
    {
        // Giới hạn nội dung hiển thị để log build lớn không làm chậm UI.
        if (LogBox.Text.Length > 200_000) LogBox.Text = LogBox.Text[^150_000..];
        LogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        LogBox.ScrollToEnd();
    }

    private async void BrowseSource_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Chọn thư mục chứa source code" };
        if (dialog.ShowDialog(this) != true) return;
        var previous = CaptureSettings();
        SourceBox.Text = dialog.FolderName;
        await RunScanAsync(discoverSolutions: true, previous);
    }

    private void BrowseOutput_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Chọn thư mục lưu kết quả publish" };
        if (dialog.ShowDialog(this) == true) { OutputBox.Text = dialog.FolderName; SaveSettings(); }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(SourceBox.Text))
        { MessageBox.Show(this, "Hãy chọn thư mục source trước khi Refresh.", "Chưa chọn source"); return; }
        await ScanAsync();
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (cancellation is not null) return;
        saveTimer.Stop();
        RestoreSession(new Settings());
        PublishProgressBar.Value = 0;
        StatusText.Text = "Đã reset tất cả";
        SummaryText.Text = "Chọn thư mục source và thư mục đầu ra để bắt đầu.";
        SummaryText.ToolTip = null;
        LogBox.Clear(); AppendLog("Đã xóa input, danh sách và thiết lập. Các file đã publish vẫn được giữ nguyên.");
        SaveSettings();
    }

    private Task ScanAsync() => RunScanAsync(discoverSolutions: true);

    private async Task RunScanAsync(bool discoverSolutions, Settings? previousState = null)
    {
        if (cancellation is not null) return;
        var previous = previousState ?? CaptureSettings();
        var previousSelections = previous.Projects.ToDictionary(p => p.FilePath, p => p.Selected, StringComparer.OrdinalIgnoreCase);
        var selectedSolution = (SolutionCombo.SelectedItem as SolutionItem)?.FilePath;
        saveTimer.Stop();
        using var cts = new CancellationTokenSource();
        cancellation = cts;
        scanning = true; SetBusy(true);
        PublishProgressBar.IsIndeterminate = true;
        PublishProgressBar.Value = 0;
        StatusText.Text = "Đang tìm solution và project…";
        var progress = new Progress<ScanProgress>(p =>
        {
            if (!scanning || cancellation != cts || cts.IsCancellationRequested) return;
            StatusText.Text = p.Total > 0 ? $"Đang đọc project {p.Current}/{p.Total}" : "Đang tìm solution và project…";
            SummaryText.Text = p.Message;
            SummaryText.ToolTip = p.Message;
            ProgressText.Text = p.Total > 0 ? $"{p.Current} / {p.Total}" : $"{p.Current} thư mục";
        });
        try
        {
            var root = SourceBox.Text;
            if (discoverSolutions)
            {
                discoveredProjects = null;
                AppendLog("Bắt đầu quét source: " + root);
                // Traverse once for both solution formats and projects; reuse project paths later.
                var files = await Task.Run(() => PublishService.FindFiles(root, "*", cts.Token, progress)
                    .Where(p => new[] { ".sln", ".slnx", ".csproj", ".fsproj", ".vbproj" }.Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase)).ToArray(), cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                discoveredProjects = files.Where(p => !Path.GetExtension(p).StartsWith(".sln", StringComparison.OrdinalIgnoreCase)).ToArray();
                var solutions = files.Where(p => Path.GetExtension(p).StartsWith(".sln", StringComparison.OrdinalIgnoreCase)).Order().ToArray();
                SolutionCombo.Items.Clear();
                foreach (var solution in solutions) SolutionCombo.Items.Add(new SolutionItem(Path.GetRelativePath(root, solution), solution));
                SolutionCombo.Items.Add(new SolutionItem("Tất cả project trong thư mục", null));
                SolutionCombo.SelectedItem = previous.Solutions.Count > 0
                    ? SolutionCombo.Items.OfType<SolutionItem>().FirstOrDefault(s => string.Equals(s.FilePath, selectedSolution, StringComparison.OrdinalIgnoreCase)) : null;
                if (SolutionCombo.SelectedItem is null) SolutionCombo.SelectedIndex = 0;
                AppendLog($"Đã tìm thấy {solutions.Length} solution và {discoveredProjects.Length} file project.");
            }
            await LoadProjectsAsync(cts.Token, progress, previousSelections);
            StatusText.Text = "Sẵn sàng publish";
            SummaryText.Text = $"Đã đọc {projects.Count} project. Chọn project và thư mục đầu ra để publish.";
            ProgressText.Text = $"{projects.Count} project";
        }
        catch (OperationCanceledException)
        {
            RestoreSession(previous);
            StatusText.Text = "Đã hủy quét source";
            SummaryText.Text = "Danh sách trước khi quét đã được giữ lại.";
            ProgressText.Text = "Đã hủy";
            AppendLog("Đã hủy quét source.");
        }
        catch (Exception ex) { RestoreSession(previous); AppendLog(ex.Message); StatusText.Text = "Không đọc được source code"; }
        finally { scanning = false; cancellation = null; PublishProgressBar.IsIndeterminate = false; SetBusy(false); SaveSettings(); }
    }

    private async Task LoadProjectsAsync(CancellationToken token, IProgress<ScanProgress> progress, Dictionary<string, bool> previousSelections)
    {
        if (SolutionCombo.SelectedItem is not SolutionItem solution) return;
        var root = SourceBox.Text;
        var items = await Task.Run(() => PublishService.ReadProjects(root, solution.FilePath, token, progress, discoveredProjects), token);
        token.ThrowIfCancellationRequested();
        foreach (var item in projects) item.PropertyChanged -= Project_PropertyChanged;
        projects.Clear();
        foreach (var item in items)
        {
            if (AllBox.IsChecked != true) item.Selected = previousSelections.GetValueOrDefault(item.FilePath, false);
            projects.Add(item);
            if (item.DiscoveryError is not null) AppendLog($"Không đọc được [{item.FilePath}]: {item.DiscoveryError}");
        }
        ApplySelection();
        projectView.Refresh(); UpdateProjectCount();
        AppendLog($"Đã tìm thấy {projects.Count} project trong {solution.Name}.");
    }

    private async void SolutionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!loaded || restoring || scanning || SolutionCombo.SelectedItem is null) return;
        var previous = CaptureSettings();
        if (e.RemovedItems.OfType<SolutionItem>().FirstOrDefault() is { } removed) previous.SelectedSolutionPath = removed.FilePath;
        await RunScanAsync(discoverSolutions: false, previous);
    }

    private void SelectionMode_Changed(object sender, RoutedEventArgs e)
    {
        if (!loaded || restoring || updatingSelection) return;
        if (ReferenceEquals(sender, AllBox))
        {
            updatingSelection = true;
            foreach (var project in projects) project.Selected = AllBox.IsChecked == true && IsEligible(project);
            updatingSelection = false;
        }
        ApplySelection();
        if (ReferenceEquals(sender, SkipTestsBox)) SyncSelectAll();
        UpdateProjectCount(); ScheduleSave();
    }

    private void ApplySelection()
    {
        updatingSelection = true;
        foreach (var project in projects)
        {
            project.SelectionEnabled = IsEligible(project);
            if (!IsEligible(project)) { project.Selected = false; continue; }
            if (AllBox.IsChecked == true) project.Selected = true;
        }
        updatingSelection = false;
    }

    private void SetBusy(bool busy)
    {
        SettingsPanel.IsEnabled = !busy; SelectionPanel.IsEnabled = !busy; ProjectList.IsEnabled = !busy;
        FilterPanel.IsEnabled = !busy;
        PublishButton.IsEnabled = !busy;
        RefreshButton.IsEnabled = !busy; ResetButton.IsEnabled = !busy;
        CancelButton.IsEnabled = busy && cancellation is not null;
    }

    private void DockerSelection_Click(object sender, RoutedEventArgs e) => ScheduleSave();

    private void UpdatePushPreview()
    {
        foreach (var item in dockerServices)
        {
            try { item.PushImage = "Push → " + DockerService.ResolvePushImage(item.Image, RegistryBox.Text); }
            catch (InvalidOperationException ex) { item.PushImage = ex.Message; }
        }
    }

    private void RememberRegistry()
    {
        string registry;
        try { registry = DockerService.NormalizeRegistry(RegistryBox.Text); }
        catch (InvalidOperationException) { return; }
        if (registry.Length == 0 || registryHistory.Contains(registry, StringComparer.OrdinalIgnoreCase)) return;
        registryHistory.Insert(0, registry);
        if (registryHistory.Count > 20) registryHistory.RemoveRange(20, registryHistory.Count - 20);
        var text = RegistryBox.Text;
        RegistryBox.ItemsSource = new[] { "", "172.16.15.140:5000" }.Concat(registryHistory).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        RegistryBox.Text = text;
        ScheduleSave();
    }

    private void BrowseCompose_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Chọn file Compose chính (bắt buộc)", Filter = "Docker Compose (*.yml;*.yaml)|*.yml;*.yaml" };
        if (dialog.ShowDialog(this) != true) return;
        var files = new List<string> { dialog.FileName };
        var extra = new OpenFileDialog { Title = "Chọn file override/registry (Cancel nếu không dùng)", Filter = dialog.Filter, Multiselect = true, InitialDirectory = Path.GetDirectoryName(dialog.FileName) };
        if (extra.ShowDialog(this) == true) files.AddRange(extra.FileNames);
        composeFiles = files.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        ComposeFilesBox.Text = string.Join(" | ", composeFiles);
        dockerServices.Clear(); SaveSettings();
    }

    private async void LoadDockerServices_Click(object sender, RoutedEventArgs e)
    {
        if (cancellation is not null) return;
        using var cts = new CancellationTokenSource(); cancellation = cts; SetBusy(true);
        StatusText.Text = "Đang đọc Docker Compose…";
        try
        {
            var selected = dockerServices.Where(s => s.Selected).Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
            var items = await DockerService.LoadAsync(new(composeFiles, false), cts.Token);
            dockerServices.Clear();
            foreach (var item in items) { item.Selected = selected.Contains(item.Name); dockerServices.Add(item); }
            UpdatePushPreview();
            StatusText.Text = $"Đã đọc {items.Count} service có cấu hình build";
            AppendLog("Docker Compose đã sẵn sàng. Chọn service cần build trong phần Docker Compose.");
        }
        catch (OperationCanceledException) { StatusText.Text = "Đã hủy đọc Docker Compose"; }
        catch (Exception ex) { StatusText.Text = "Không đọc được Docker Compose"; AppendLog(ex.Message); }
        finally { cancellation = null; SetBusy(false); SaveSettings(); }
    }

    private async void Publish_Click(object sender, RoutedEventArgs e)
    {
        if (cancellation is not null) return;
        var dockerEnabled = BuildDockerBox.IsChecked == true;
        var dockerSelected = dockerServices.Where(s => s.Selected).ToArray();
        var dockerOptions = new DockerOptions(composeFiles.ToArray(), PushDockerBox.IsChecked == true, RegistryBox.Text.Trim());
        if (dockerEnabled)
        {
            try
            {
                DockerService.ComposeArguments(dockerOptions, "config");
                if (dockerSelected.Length == 0) throw new InvalidOperationException("Hãy đọc Compose và chọn ít nhất một service Docker cần build.");
                if (dockerOptions.Push) DockerService.NormalizeRegistry(dockerOptions.Registry);
                RememberRegistry();
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Cấu hình Docker"); return; }
        }
        var selected = projects.Where(p => IsEligible(p) && p.Selected).ToArray();
        if (selected.Length == 0) { MessageBox.Show(this, "Hãy chọn ít nhất một project để publish.", "Chưa chọn project"); return; }
        if (string.IsNullOrWhiteSpace(OutputBox.Text))
        {
            BrowseOutput_Click(sender, e);
            if (string.IsNullOrWhiteSpace(OutputBox.Text)) return;
        }
        var runtime = ((ComboBoxItem)RuntimeCombo.SelectedItem).Content.ToString()!;
        if (SelfContainedBox.IsChecked == true && runtime == "Mặc định")
        { MessageBox.Show(this, "Hãy chọn runtime đích khi đóng gói kèm .NET runtime.", "Cần chọn runtime"); return; }
        var options = new PublishOptions(OutputBox.Text, ((ComboBoxItem)ConfigCombo.SelectedItem).Content.ToString()!, runtime == "Mặc định" ? null : runtime, SelfContainedBox.IsChecked == true, CompressZipBox.IsChecked == true);
        using var cts = new CancellationTokenSource();
        cancellation = cts; SetBusy(true);
        var timer = Stopwatch.StartNew();
        var completed = 0; var failed = 0; var processed = 0;
        var dockerCompleted = 0; var dockerFailed = 0;
        PublishProgressBar.Value = 0;
        foreach (var project in projects) { project.OutputPath = null; project.Status = project.DiscoveryError is not null ? "Không đọc được" : project.IsLibrary && !project.IsTest ? "Thư viện" : selected.Contains(project) ? "Đang chờ" : "Bỏ qua"; }
        try
        {
            await SaveSettingsAsync();
            AppendLog($"Bắt đầu publish {selected.Length} project → {options.Output}");
            AppendLog(options.CompressZip ? "Đầu ra: file ZIP cho từng project." : "Đầu ra: thư mục riêng cho từng project (không nén ZIP).");
            var log = new Progress<string>(AppendLog);
            async Task BuildDockerAsync()
            {
                if (!dockerEnabled) return;
                foreach (var item in dockerSelected) item.Status = "Đang chờ";
                try
                {
                    // Re-read image names before every run, so changed Compose tags are respected.
                    var resolved = await DockerService.LoadAsync(dockerOptions, cts.Token);
                    foreach (var item in dockerSelected)
                    {
                        var current = resolved.FirstOrDefault(s => s.Name == item.Name)
                            ?? throw new InvalidOperationException($"Service {item.Name} không còn cấu hình build. Đọc lại services.");
                        item.Image = current.Image;
                        if (dockerOptions.Push && string.IsNullOrWhiteSpace(current.Image))
                            throw new InvalidOperationException($"Service {item.Name} cần khai báo image trước khi push.");
                        if (dockerOptions.Push) DockerService.ResolvePushImage(current.Image, dockerOptions.Registry);
                    }
                    UpdatePushPreview();
                    foreach (var item in dockerSelected)
                    {
                        cts.Token.ThrowIfCancellationRequested();
                        var dockerLog = new Progress<string>(line => AppendLog($"[Docker/{item.Name}] {line}"));
                        var dockerStatus = new Progress<string>(stage => item.Status = stage);
                        try
                        {
                            AppendLog($"[Docker/{item.Name}] Bắt đầu build · {(dockerOptions.Push ? "build và push " + DockerService.ResolvePushImage(item.Image, dockerOptions.Registry) : "giữ image local")}");
                            await DockerService.BuildAsync(dockerOptions, item, dockerLog, dockerStatus, cts.Token);
                            dockerCompleted++;
                        }
                        catch (OperationCanceledException) { item.Status = "Đã hủy"; throw; }
                        catch (Exception ex) { item.Status = "✕ Lỗi"; dockerFailed++; AppendLog($"[Docker/{item.Name}] {ex.Message}"); }
                    }
                }
                catch (OperationCanceledException)
                {
                    foreach (var item in dockerSelected.Where(s => s.Status is "Đang chờ" or "Đang build" or "Đang push" or "Đang tag image")) item.Status = "Đã hủy";
                    throw;
                }
                catch (Exception ex)
                {
                    foreach (var item in dockerSelected.Where(s => s.Status == "Đang chờ")) { item.Status = "✕ Lỗi"; dockerFailed++; }
                    AppendLog("[Docker] " + ex.Message);
                }
            }
            async Task PublishProjectsAsync()
            {
            foreach (var project in selected)
            {
                cts.Token.ThrowIfCancellationRequested();
                var index = processed;
                ProgressText.Text = $"{processed} / {selected.Length}";
                StatusText.Text = $"Đang publish · {project.Name}";
                var progress = new Progress<PublishProgress>(p =>
                {
                    project.Status = p.Stage;
                    PublishProgressBar.Value = (index + p.Fraction) / selected.Length * 100;
                });
                try
                {
                    project.OutputPath = await Task.Run(() => PublishService.PublishAsync(project, options, log, progress, cts.Token));
                    project.Status = "✓ Hoàn tất"; completed++;
                    AppendLog((options.CompressZip ? "ZIP đã tạo: " : "Thư mục đã tạo: ") + project.OutputPath);
                }
                catch (OperationCanceledException) { project.Status = "Đã hủy"; throw; }
                catch (Exception ex) { project.Status = "✕ Lỗi"; failed++; AppendLog($"LỖI [{project.Name}]: {ex.Message}"); }
                processed++;
                ProgressText.Text = $"{processed} / {selected.Length}";
                PublishProgressBar.Value = (double)processed / selected.Length * 100;
                SummaryText.Text = $"{completed} thành công · {failed} lỗi · {timer.Elapsed:mm\\:ss}";
            }
            }
            await Task.WhenAll(PublishProjectsAsync(), BuildDockerAsync());
            StatusText.Text = failed + dockerFailed == 0 ? "Publish hoàn tất!" : "Đã xử lý xong, có tác vụ gặp lỗi";
        }
        catch (OperationCanceledException)
        {
            foreach (var project in selected.Where(p => p.Status == "Đang chờ")) project.Status = "Đã hủy";
            StatusText.Text = "Đã hủy publish"; AppendLog("Tác vụ đã hủy. Các kết quả đã hoàn tất vẫn được giữ lại.");
        }
        catch (Exception ex) { StatusText.Text = "Không thể publish"; AppendLog(ex.Message); }
        finally
        {
            cancellation = null; SetBusy(false);
            SummaryText.Text = $"{completed} thành công · {failed} lỗi · {selected.Length - processed} chưa hoàn tất · {timer.Elapsed:mm\\:ss}";
            if (dockerEnabled) SummaryText.Text += $" · Docker: {dockerCompleted} xong / {dockerFailed} lỗi";
            SaveSettings();
        }
    }

    private Settings CaptureSettings() => new()
    {
        Source = SourceBox.Text, Output = OutputBox.Text,
        Configuration = ((ComboBoxItem)ConfigCombo.SelectedItem).Content.ToString()!,
        Runtime = ((ComboBoxItem)RuntimeCombo.SelectedItem).Content.ToString()!,
        SelfContained = SelfContainedBox.IsChecked == true, SkipTests = SkipTestsBox.IsChecked == true,
        CompressZip = CompressZipBox.IsChecked == true, PublishAll = AllBox.IsChecked == true,
        SelectedSolutionPath = (SolutionCombo.SelectedItem as SolutionItem)?.FilePath,
        Solutions = SolutionCombo.Items.OfType<SolutionItem>().ToList(),
        Projects = projects.ToList(), DiscoveredProjects = discoveredProjects, HasProjectSnapshot = true,
        SearchQuery = SearchBox.Text, ShowLibraries = ShowLibrariesBox.IsChecked == true, ShowTests = ShowTestsBox.IsChecked == true,
        BuildDocker = BuildDockerBox.IsChecked == true, PushDocker = PushDockerBox.IsChecked == true,
        ComposeFiles = composeFiles.ToArray(), DockerServices = dockerServices.ToList(),
        PushRegistry = RegistryBox.Text.Trim(), RegistryHistory = registryHistory.ToList()
    };

    private Task SaveSettingsAsync() { SaveSettings(); return Task.CompletedTask; }

    private void SaveSettings()
    {
        if (!loaded || restoring) return;
        saveTimer.Stop();
        try
        {
            SettingsStore.Save(settingsPath, CaptureSettings());
        }
        catch (Exception ex) { AppendLog("Không lưu được thiết lập: " + ex.Message); }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        cancellation?.Cancel(); CancelButton.IsEnabled = false; StatusText.Text = "Đang hủy…";
    }
    private void OpenOutput_Click(object sender, RoutedEventArgs e)
    {
        try { if (Directory.Exists(OutputBox.Text)) Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { OutputBox.Text }, UseShellExecute = true }); }
        catch (Exception ex) { AppendLog(ex.Message); }
    }
    private async void SaveLog_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "Nhật ký (*.txt)|*.txt", FileName = $"publish-{DateTime.Now:yyyyMMdd-HHmmss}.txt" };
        if (dialog.ShowDialog(this) != true) return;
        try { await File.WriteAllTextAsync(dialog.FileName, LogBox.Text); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Không lưu được nhật ký"); }
    }
    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (cancellation is not null)
        {
            e.Cancel = true;
            cancellation.Cancel();
            StatusText.Text = "Đang hủy… Hãy đóng cửa sổ sau khi tác vụ dừng.";
            return;
        }
        SaveSettings();
        saveTimer.Stop();
    }
}
