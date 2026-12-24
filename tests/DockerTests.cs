using System.IO;
using ToolPublish;

internal static class DockerTests
{
    public static async Task RunAsync(string root)
    {
        var dir = Path.Combine(root, "Docker source with spaces"); Directory.CreateDirectory(dir);
        var main = Path.Combine(dir, "docker-compose.yml");
        var registry = Path.Combine(dir, "docker-compose.registry.yml");
        await File.WriteAllTextAsync(main, "services: {}\n");
        await File.WriteAllTextAsync(registry, "services: {}\n");
        var options = new DockerOptions([main, registry], true);
        var calls = new List<string[]>();
        var states = new List<string>();
        var log = new ImmediateProgress<string>(_ => { });
        DockerCommand runner = (directory, arguments, _, token) =>
        {
            token.ThrowIfCancellationRequested();
            Check(directory == dir, "Compose working directory follows first file");
            calls.Add(arguments.ToArray()); return Task.FromResult(new CommandResult(0, ""));
        };
        var service = new DockerServiceItem { Name = "admin-webapp", Image = "172.16.15.140:5000/axdd/admin-webapp:latest" };
        await DockerService.BuildAsync(options, service, log, new ImmediateProgress<string>(states.Add), default, runner);
        Check(calls.Count == 2 && calls[0].SequenceEqual(new[] { "compose", "--ansi", "never", "-f", main, "-f", registry, "build", "admin-webapp" })
            && calls[1].SequenceEqual(new[] { "push", service.Image }), "Build uses ordered Compose files then pushes exact registry tag");
        Check(states.Last() == "✓ Đã build & push", "Build and push status is reported");
        calls.Clear();
        await DockerService.BuildAsync(options with { Push = false }, service, log, new ImmediateProgress<string>(_ => { }), default, runner);
        Check(calls.Count == 1, "Push disabled performs build only");
        var targetOptions = options with { Registry = "172.16.15.141:5000" };
        var targetImage = "172.16.15.141:5000/axdd/admin-webapp:latest";
        calls.Clear();
        await DockerService.BuildAsync(targetOptions, service, log, new ImmediateProgress<string>(states.Add), default, runner);
        Check(calls.Count == 3 && calls[1].SequenceEqual(new[] { "tag", service.Image, targetImage })
            && calls[2].SequenceEqual(new[] { "push", targetImage }) && service.Image == "172.16.15.140:5000/axdd/admin-webapp:latest",
            "Custom registry tags before push while preserving source image and repository/tag");
        Check(DockerService.ResolvePushImage("axdd/admin-webapp:v2", "registry.example.com:5443") == "registry.example.com:5443/axdd/admin-webapp:v2"
            && DockerService.ResolvePushImage("admin-webapp:latest", "localhost:5000") == "localhost:5000/admin-webapp:latest"
            && DockerService.ResolvePushImage("docker.io/team/app:v3", "[::1]:5000") == "[::1]:5000/team/app:v3",
            "Destination mapping supports namespaced images, plain tags, DNS registries and IPv6");
        foreach (var invalid in new[] { "http://host:5000", "host:5000/path", "host:5000/", "user@host", "host:99999", "host:0", "host name", "host?x=y" })
        {
            var rejected = false;
            try { DockerService.NormalizeRegistry(invalid); }
            catch (InvalidOperationException) { rejected = true; }
            Check(rejected, "Reject invalid push server: " + invalid);
        }
        calls.Clear();
        await DockerService.BuildAsync(options with { Registry = "172.16.15.140:5000" }, service, log, new ImmediateProgress<string>(_ => { }), default, runner);
        Check(calls.Count == 2, "Same registry needs no extra tag command");
        var tagFailed = false; var tagCalls = 0;
        try
        {
            await DockerService.BuildAsync(targetOptions, service, log, new ImmediateProgress<string>(_ => { }), default,
                (_, _, _, _) => Task.FromResult(new CommandResult(++tagCalls == 1 ? 0 : 1, "")));
        }
        catch (InvalidOperationException) { tagFailed = true; }
        Check(tagFailed && tagCalls == 2, "Tag failure prevents pushing to the destination server");
        using (var tagCts = new CancellationTokenSource())
        {
            var tagCanceled = false; tagCalls = 0;
            try
            {
                await DockerService.BuildAsync(targetOptions, service, log, new ImmediateProgress<string>(_ => { }), tagCts.Token,
                    (_, _, _, _) => { if (++tagCalls == 2) tagCts.Cancel(); return Task.FromResult(new CommandResult(0, "")); });
            }
            catch (OperationCanceledException) { tagCanceled = true; }
            Check(tagCanceled && tagCalls == 2, "Cancellation after tagging prevents push");
        }
        var commandCount = 0; var failed = false;
        try
        {
            await DockerService.BuildAsync(options, service, log, new ImmediateProgress<string>(_ => { }), default,
                (_, _, _, _) => { commandCount++; return Task.FromResult(new CommandResult(1, "")); });
        }
        catch (InvalidOperationException) { failed = true; }
        Check(failed && commandCount == 1, "Failed Docker build never pushes");
        commandCount = 0; failed = false;
        try
        {
            await DockerService.BuildAsync(options, service, log, new ImmediateProgress<string>(_ => { }), default,
                (_, _, _, _) => Task.FromResult(new CommandResult(++commandCount == 1 ? 0 : 1, "")));
        }
        catch (InvalidOperationException) { failed = true; }
        Check(failed && commandCount == 2, "Push failure is reported after successful build");
        using var cts = new CancellationTokenSource();
        var canceled = false; commandCount = 0;
        try
        {
            await DockerService.BuildAsync(options, service, log, new ImmediateProgress<string>(_ => { }), cts.Token,
                (_, _, _, _) => { commandCount++; cts.Cancel(); return Task.FromResult(new CommandResult(0, "")); });
        }
        catch (OperationCanceledException) { canceled = true; }
        Check(canceled && commandCount == 1, "Cancel between build and push prevents push");
        var loaded = await DockerService.LoadAsync(options, default, (_, args, output, _) =>
        {
            Check(output is null && args.TakeLast(3).SequenceEqual(new[] { "config", "--format", "json" }), "Compose config is captured without logging environment secrets");
            return Task.FromResult(new CommandResult(0, """
                {"services":{"database":{"image":"postgres"},"admin-webapp":{"build":{"context":"/source","dockerfile":"Dockerfile"},"image":"172.16.15.140:5000/axdd/admin-webapp:latest"}}}
                """));
        });
        Check(loaded.Count == 1 && loaded[0].Name == service.Name && !loaded[0].Selected, "Discovery lists buildable services without selecting unrelated images");
        failed = false;
        try { await DockerService.BuildAsync(options, new() { Name = "missing-image" }, log, new ImmediateProgress<string>(_ => { }), default, runner); }
        catch (InvalidOperationException) { failed = true; }
        Check(failed, "Push requires explicit image name");
        Check(!new Settings().BuildDocker && !new Settings().PushDocker, "Docker and push are disabled by default");
        Console.WriteLine("Docker tests passed without building or pushing real images.");
    }
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("FAIL: " + message);
        Console.WriteLine("PASS: " + message);
    }
    private sealed class ImmediateProgress<T>(Action<T> report) : IProgress<T> { public void Report(T value) => report(value); }
}
