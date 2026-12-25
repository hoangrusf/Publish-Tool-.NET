using System.IO;
using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Input;
using ToolPublish;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var root = Path.Combine(Path.GetTempPath(), "PublishStudio-session-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        // These are the two named styles required to instantiate the real window.
        app.Resources["Card"] = new Style(typeof(Border));
        app.Resources["Label"] = new Style(typeof(TextBlock));
        app.Dispatcher.InvokeAsync(async () =>
        {
            try { await RunAsync(root); Console.WriteLine("All session tests passed."); }
            catch (Exception ex) { Console.WriteLine(ex); Environment.ExitCode = 1; }
            finally { foreach (Window window in app.Windows.Cast<Window>().ToArray()) window.Close(); app.Shutdown(); }
        });
        app.Run();
        Directory.Delete(root, recursive: true);
    }

    private static T Control<T>(MainWindow window, string name) where T : FrameworkElement => (T)window.FindName(name);
    private static ProjectItem[] Items(MainWindow window) => ((ICollectionView)Control<ListView>(window, "ProjectList").ItemsSource).SourceCollection.Cast<ProjectItem>().ToArray();
    private static ProjectItem[] Visible(MainWindow window) => Control<ListView>(window, "ProjectList").Items.Cast<ProjectItem>().ToArray();
    private static void Click(MainWindow window, string name) => Control<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception("FAIL: " + message);
        Console.WriteLine("PASS: " + message);
    }
    private static T? FindVisual<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match) return match;
            if (FindVisual<T>(child) is { } nested) return nested;
        }
        return null;
    }
    private static MainWindow Open(string settingsPath)
    {
        var window = (MainWindow)Activator.CreateInstance(typeof(MainWindow), BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, args: [settingsPath], culture: null)!;
        window.Show(); window.Hide();
        return window;
    }
    private static async Task WaitForIdle(MainWindow window)
    {
        for (var i = 0; i < 200 && !Control<Button>(window, "PublishButton").IsEnabled; i++) await Task.Delay(50);
        Check(Control<Button>(window, "PublishButton").IsEnabled, "Window returns to idle");
    }
    private static async Task RunAsync(string root)
    {
        var source = Path.Combine(root, "Source with spaces"); Directory.CreateDirectory(source);
        var output = Path.Combine(root, "Output"); Directory.CreateDirectory(output);
        await File.WriteAllTextAsync(Path.Combine(output, "existing-result.txt"), "keep");
        var solution = Path.Combine(source, "App.slnx");
        await File.WriteAllTextAsync(solution, "<Solution><Project Path=\"AppA.csproj\"/><Project Path=\"AppB.csproj\"/><Project Path=\"Library.csproj\"/><Project Path=\"AppTests.csproj\"/></Solution>");
        foreach (var name in new[] { "AppA", "AppB", "Library" })
            await File.WriteAllTextAsync(Path.Combine(source, name + ".csproj"), $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>{(name == "Library" ? "Library" : "Exe")}</OutputType></PropertyGroup></Project>");
        await File.WriteAllTextAsync(Path.Combine(source, "AppTests.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><IsTestProject>true</IsTestProject></PropertyGroup></Project>");
        var settingsPath = Path.Combine(root, "settings.json");
        SettingsStore.Save(settingsPath, new Settings
        {
            Source = source, Output = output, Configuration = "Debug", Runtime = "win-x64", CompressZip = false,
            PublishAll = false, HasProjectSnapshot = true, SelectedSolutionPath = solution,
            Solutions = [new("App.slnx", solution), new("Tất cả project trong thư mục", null)],
            DiscoveredProjects = [Path.Combine(source, "AppA.csproj"), Path.Combine(source, "Library.csproj")],
            Projects =
            [
                new() { Name = "AppA", FilePath = Path.Combine(source, "AppA.csproj"), Selected = true },
                new() { Name = "CachedOnly", FilePath = Path.Combine(source, "CachedOnly.csproj"), Selected = false },
                new() { Name = "Library", FilePath = Path.Combine(source, "Library.csproj"), IsLibrary = true, Status = "Thư viện" }
            ],
            DockerServices = [new() { Name = "admin-webapp", Image = "172.16.15.140:5000/axdd/admin-webapp:latest" }]
        });
        var window = Open(settingsPath);
        Check(Control<CheckBox>(window, "BuildDockerBox").IsChecked == false
            && Control<CheckBox>(window, "PushDockerBox").IsChecked == false, "Docker build and push controls default to off");
        Check(Control<ComboBox>(window, "RegistryBox").Text == "", "Default push destination uses Compose registry");
        Control<ComboBox>(window, "RegistryBox").Text = "172.16.15.141:5000";
        var dockerItem = Control<ListView>(window, "DockerList").Items.Cast<DockerServiceItem>().Single();
        Check(dockerItem.PushImage == "Push → 172.16.15.141:5000/axdd/admin-webapp:latest", "Push destination preview updates immediately when selecting a server");
        typeof(MainWindow).GetMethod("RememberRegistry", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
        Check(Control<TextBox>(window, "SourceBox").Text == source && Control<TextBox>(window, "OutputBox").Text == output,
            "Folder inputs are restored on startup");
        Check(Items(window).Any(p => p.Name == "CachedOnly") && !Items(window).Any(p => p.Name == "AppB")
            && !Control<TextBox>(window, "LogBox").Text.Contains("Bắt đầu quét"), "Startup restores cached project list without scanning source");
        Check(((SolutionItem)Control<ComboBox>(window, "SolutionCombo").SelectedItem).FilePath == solution
            && Items(window).Single(p => p.Name == "AppA").Selected && !Control<CheckBox>(window, "AllBox").IsChecked!.Value
            && Control<CheckBox>(window, "CompressZipBox").IsChecked == false, "Solution, project selection and publish options are restored");
        Items(window).Single(p => p.Name == "AppA").Selected = false;
        await Task.Delay(650);
        Check(!SettingsStore.Load(settingsPath)!.Projects.Single(p => p.Name == "AppA").Selected, "Project selection is saved without publishing or closing");
        var changedOutput = Path.Combine(root, "New output");
        Control<CheckBox>(window, "BuildDockerBox").IsChecked = true;
        Control<CheckBox>(window, "PushDockerBox").IsChecked = true;
        var deployBox = Control<CheckBox>(window, "DeployDockerBox"); var pushBox = Control<CheckBox>(window, "PushDockerBox");
        void Toggle(CheckBox box, bool value) { box.IsChecked = value; box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent)); }
        Check(deployBox.IsChecked == false, "Deploy defaults to off");
        Toggle(pushBox, false); Toggle(deployBox, true);
        Check(pushBox.IsChecked == true, "Enabling deploy also enables push");
        Toggle(pushBox, false);
        Check(deployBox.IsChecked == false, "Disabling push also disables deploy");
        Toggle(deployBox, true);
        Check(Control<TextBlock>(window, "PipelineText").Text.EndsWith("Build → Push → Deploy"), "Pipeline summary lists enabled steps");
        Check(Control<CheckBox>(window, "ServerSudoBox").IsChecked == true, "Sudo defaults to on");
        Toggle(Control<CheckBox>(window, "ServerSudoBox"), false);
        Control<TextBox>(window, "ServerHostBox").Text = "192.0.2.10"; Control<TextBox>(window, "ServerPortBox").Text = "2222";
        Control<TextBox>(window, "ServerUserBox").Text = "deployer"; Control<PasswordBox>(window, "ServerPasswordBox").Password = "s3cret-Value";
        Control<TextBox>(window, "ServerDirectoryBox").Text = "/opt/app"; Control<TextBox>(window, "ServerComposeFilesBox").Text = "a.yml; b.yml";
        Check(Control<TextBox>(window, "DeployPreviewBox").Text.Contains("cd '/opt/app' && docker compose -f 'a.yml' -f 'b.yml' pull"), "Deploy command preview follows server settings");
        Control<TextBox>(window, "OutputBox").Text = changedOutput;
        Items(window).Single(p => p.Name == "CachedOnly").Selected = true;
        Check(Control<CheckBox>(window, "ExcludeAppSettingsBox").IsChecked == false, "Appsettings are kept by default");
        Control<CheckBox>(window, "ExcludeAppSettingsBox").IsChecked = true;
        Check(Control<CheckBox>(window, "ExcludeWebConfigBox").IsChecked == false, "Web.config is kept by default");
        Control<CheckBox>(window, "ExcludeWebConfigBox").IsChecked = true;
        Check(Control<CheckBox>(window, "PublishDotNetBox").IsChecked == true, "Publish .NET defaults to on");
        Control<CheckBox>(window, "PublishDotNetBox").IsChecked = false;
        Check(Control<TextBlock>(window, "PipelineText").Text == "0 Docker → Build → Push → Deploy", "Docker can run without .NET");
        Items(window).Single(p => p.Name == "AppA").MainFolder = "AXDD"; Items(window).Single(p => p.Name == "AppA").SubFolder = "auth";
        window.Close();
        Directory.Move(source, source + ".offline");
        window = Open(settingsPath);
        Check(Control<CheckBox>(window, "BuildDockerBox").IsChecked == true
            && Control<CheckBox>(window, "PushDockerBox").IsChecked == true, "Docker preferences persist across restart");
        Check(Control<CheckBox>(window, "DeployDockerBox").IsChecked == true && Control<TextBox>(window, "ServerHostBox").Text == "192.0.2.10"
            && Control<TextBox>(window, "ServerPortBox").Text == "2222" && Control<TextBox>(window, "ServerUserBox").Text == "deployer"
            && Control<PasswordBox>(window, "ServerPasswordBox").Password == "s3cret-Value" && Control<TextBox>(window, "ServerDirectoryBox").Text == "/opt/app"
            && Control<CheckBox>(window, "ServerSudoBox").IsChecked == false,
            "Deploy option and server settings persist across restart");
        Check(!File.ReadAllText(settingsPath).Contains("s3cret-Value"), "Server password is never stored in plain text");
        Check(Control<ComboBox>(window, "RegistryBox").Text == "172.16.15.141:5000"
            && Control<ComboBox>(window, "RegistryBox").Items.Cast<string>().Contains("172.16.15.141:5000"), "Selected push server and history persist across restart");
        Check(Control<TextBox>(window, "OutputBox").Text == changedOutput && Items(window).Single(p => p.Name == "CachedOnly").Selected,
            "Immediate close saves latest inputs and selections before debounce completes");
        Check(Items(window).Length == 3 && !Directory.Exists(source), "Cached session restores even when source is temporarily unavailable");
        Check(Control<CheckBox>(window, "ExcludeAppSettingsBox").IsChecked == true && Items(window).Single(p => p.Name == "AppA") is { MainFolder: "AXDD", SubFolder: "auth" },
            "Output folder names and appsettings option persist across restart");
        Check(Control<CheckBox>(window, "ExcludeWebConfigBox").IsChecked == true, "Web.config option persists across restart");
        Check(Control<CheckBox>(window, "PublishDotNetBox").IsChecked == false, "Publish mode persists across restart");
        Directory.Move(source + ".offline", source);
        Click(window, "RefreshButton"); await WaitForIdle(window);
        Check(Items(window).Single(p => p.Name == "AppA") is { MainFolder: "AXDD", SubFolder: "auth" }, "Refresh keeps output folder names");
        Check(Items(window).Select(p => p.Name).Order().SequenceEqual(new[] { "AppA", "AppB", "AppTests", "Library" })
            && !Items(window).Single(p => p.Name == "AppA").Selected && !Items(window).Single(p => p.Name == "AppB").Selected,
            "Refresh loads current source, retains manual selections and excludes libraries");
        Click(window, "RefreshButton"); Click(window, "CancelButton"); await WaitForIdle(window);
        Check(Items(window).Length == 4, "Canceling refresh preserves the previous project list");
        Check(Visible(window).Length == 2 && Visible(window).All(p => !p.IsLibrary && !p.IsTest), "Libraries and tests are hidden by default");
        var search = Control<TextBox>(window, "SearchBox");
        search.Text = "aPpA";
        Check(Visible(window).Single().Name == "AppA", "Search updates immediately without case sensitivity");
        search.Text = "a b";
        Check(Visible(window).Single().Name == "AppB", "Search supports separate keywords and abbreviated matches");
        search.Text = "no matching project";
        Check(Visible(window).Length == 0 && Control<StackPanel>(window, "EmptyState").Visibility == Visibility.Visible, "Empty search results show a helpful empty state");
        search.Text = "";
        Control<CheckBox>(window, "ShowTestsBox").IsChecked = true;
        Check(Visible(window).Any(p => p.IsTest) && !Visible(window).Any(p => p.IsLibrary && !p.IsTest), "Test visibility is independent of library visibility");
        Control<CheckBox>(window, "ShowLibrariesBox").IsChecked = true;
        Check(Visible(window).Length == 4, "Both visibility checkboxes reveal all project types");
        var all = Control<CheckBox>(window, "AllBox");
        bool SettingsStoreAll() => ((Settings)typeof(MainWindow).GetMethod("CaptureSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null)!).PublishAll;
        var skipTests = Control<CheckBox>(window, "SkipTestsBox");
        all.IsChecked = true;
        Check(Items(window).Where(p => !p.IsLibrary).All(p => p.Selected) && Items(window).Where(p => p.IsTest || p.IsLibrary).All(p => !p.Selected), "Select all respects skip-test policy and excludes ordinary libraries");
        skipTests.IsChecked = false;
        Check(Items(window).Single(p => p.IsTest).Selected, "Disabling skip tests while select-all is active includes test projects");
        skipTests.IsChecked = true;
        Check(!Items(window).Single(p => p.IsTest).Selected && !Items(window).Single(p => p.IsTest).SelectionEnabled, "Enabling skip tests deselects and disables test checkboxes");
        all.IsChecked = false;
        Check(Items(window).All(p => !p.Selected), "Unchecking select-all clears every project selection");
        var appA = Items(window).Single(p => p.Name == "AppA");
        var appB = Items(window).Single(p => p.Name == "AppB");
        appA.Selected = true; appB.Selected = true;
        Check(all.IsChecked == true, "Selecting every eligible project updates select-all");
        appA.Selected = false;
        Check(all.IsChecked == false && appB.Selected, "Deselecting one row updates select-all without clearing other selected projects");
        search.Text = "appa"; appB.Selected = false; all.IsChecked = true;
        Check(appA.Selected && !appB.Selected && all.IsChecked == true, "Select all while searching only selects visible projects");
        search.Text = "";
        Check(all.IsChecked == false && !SettingsStoreAll(), "Partial selection is never treated as select-all after clearing the search");
        search.Text = "appa"; all.IsChecked = false; appB.Selected = true;
        Check(!appA.Selected, "Unchecking select all while searching only clears visible projects");
        Check(appB.Selected && Control<TextBlock>(window, "ProjectCount").Text.Contains("1 đã chọn"), "Search preserves hidden selections and reports selection count across the solution");
        window.Close(); window = Open(settingsPath);
        Check(Control<TextBox>(window, "SearchBox").Text == "appa" && Visible(window).Single().Name == "AppA"
            && Control<CheckBox>(window, "ShowTestsBox").IsChecked == true, "Search and visibility preferences persist across restart");
        search = Control<TextBox>(window, "SearchBox"); search.Text = "";
        appA = Items(window).Single(p => p.Name == "AppA"); appB = Items(window).Single(p => p.Name == "AppB");
        appA.Status = "✓ Hoàn tất"; appB.Status = "✕ Lỗi";
        await Dispatcher.Yield(DispatcherPriority.Render);
        var list = Control<ListView>(window, "ProjectList"); list.UpdateLayout();
        var successRow = (ListViewItem)list.ItemContainerGenerator.ContainerFromItem(appA);
        var errorRow = (ListViewItem)list.ItemContainerGenerator.ContainerFromItem(appB);
        Check(((SolidColorBrush)successRow.Background).Color == (Color)ColorConverter.ConvertFromString("#E6F7ED")
            && ((SolidColorBrush)errorRow.Background).Color == (Color)ColorConverter.ConvertFromString("#FDEBEC"), "Project rows turn green on success and red on failure in realtime");
        var allProjects = (ObservableCollection<ProjectItem>)((ICollectionView)list.ItemsSource).SourceCollection;
        for (var index = 0; index < 30; index++)
            allProjects.Add(new ProjectItem { Name = $"ScrollTest{index:00}", FilePath = Path.Combine(source, $"ScrollTest{index:00}.csproj") });
        list.Height = 95; list.UpdateLayout();
        var scroll = FindVisual<ScrollViewer>(list)!;
        scroll.ScrollToVerticalOffset(18);
        await Dispatcher.Yield(DispatcherPriority.Loaded);
        list.UpdateLayout();
        var partlyVisible = (ListViewItem)list.ItemContainerGenerator.ContainerFromItem(appA);
        var offset = scroll.VerticalOffset;
        Check(offset > 0 && partlyVisible is not null, "Scroll regression fixture contains a partially visible row");
        list.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
        partlyVisible!.BringIntoView();
        await Dispatcher.Yield(DispatcherPriority.Loaded);
        Check(Math.Abs(scroll.VerticalOffset - offset) < 0.1, "Mouse interaction with a partially visible project row does not jump the scroll position");
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        partlyVisible.BringIntoView();
        await Dispatcher.Yield(DispatcherPriority.Loaded);
        Check(scroll.VerticalOffset < offset, "Keyboard and programmatic navigation can still bring rows into view");
        var footer = Control<Border>(window, "ProjectFooter");
        Check(list.ClipToBounds && footer.TranslatePoint(new Point(), list).Y >= list.ActualHeight,
            "Project viewport is clipped and footer occupies a separate area");
        Click(window, "ResetButton");
        Check(Control<CheckBox>(window, "DeployDockerBox").IsChecked == false && Control<TextBox>(window, "ServerHostBox").Text == ""
            && Control<PasswordBox>(window, "ServerPasswordBox").Password == "" && Control<TextBox>(window, "ServerPortBox").Text == "22", "Reset clears server settings and password");
        Check(Control<CheckBox>(window, "ExcludeAppSettingsBox").IsChecked == false
            && SettingsStore.Load(settingsPath)!.ProjectFolders.Count == 0, "Reset clears output folder names");
        Check(Control<CheckBox>(window, "BuildDockerBox").IsChecked == false
            && Control<CheckBox>(window, "PushDockerBox").IsChecked == false, "Reset turns Docker build and push off");
        Check(Control<ComboBox>(window, "RegistryBox").Text == ""
            && !Control<ComboBox>(window, "RegistryBox").Items.Cast<string>().Contains("172.16.15.141:5000"), "Reset clears selected push server and custom history");
        Check(Items(window).Length == 0 && Control<TextBox>(window, "SourceBox").Text == ""
            && Control<TextBox>(window, "OutputBox").Text == "" && Control<ComboBox>(window, "SolutionCombo").Items.Count == 0,
            "Reset clears folder inputs, solutions and project list");
        Check(File.Exists(Path.Combine(output, "existing-result.txt")), "Reset preserves published output files");
        window.Close(); window = Open(settingsPath);
        Check(Items(window).Length == 0 && Control<TextBox>(window, "SourceBox").Text == ""
            && Control<CheckBox>(window, "CompressZipBox").IsChecked == true, "Reset persists across restart and restores default options");
        window.Close();
        Check(!Directory.GetFiles(root, "*.tmp").Any(), "Atomic settings writes leave no temporary files");
    }
}
