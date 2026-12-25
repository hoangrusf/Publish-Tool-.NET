using ToolPublish;

internal static class DeployTests
{
    private static ServerOptions Server(string host = "192.0.2.10", int port = 22, string user = "deployer", string password = "secret",
        string directory = "/opt/my app", string[]? files = null, bool sudo = false) => new()
        { Host = host, Port = port, Username = user, Password = password, ComposeDirectory = directory, ComposeFiles = files ?? [], UseSudo = sudo };

    public static async Task RunAsync()
    {
        const string pull = "cd '/opt/my app' && docker compose pull admin-webapp";
        const string up = "cd '/opt/my app' && docker compose up -d --no-deps admin-webapp";
        var commands = new List<string>(); var logs = new List<string>(); var states = new List<string>();
        var log = new Immediate(logs.Add); var status = new Immediate(states.Add);
        RemoteCommand Runner(params int[] codes) => (command, _, _) =>
        { commands.Add(command); return Task.FromResult(new CommandResult(codes[commands.Count - 1], "web\napi\n")); };

        await DeployService.DeployAsync(Server(), "admin-webapp", Runner(0, 0), log, status, default);
        Check(commands.SequenceEqual([pull, up]), "Deploy pulls then ups only the selected service without dependencies");
        Check(states.SequenceEqual(["Đang pull trên server", "Đang up trên server", "✓ Đã deploy"]), "Deploy stages are reported in order");
        Check(!logs.Any(l => l.Contains("secret")), "Password never appears in the log");

        commands.Clear();
        Check(await Fails(() => DeployService.DeployAsync(Server(), "admin-webapp", Runner(1, 0), log, status, default)) && commands.Count == 1,
            "Pull failure prevents up");
        commands.Clear(); states.Clear();
        Check(await Fails(() => DeployService.DeployAsync(Server(), "admin-webapp", Runner(0, 1), log, status, default))
            && !states.Contains("✓ Đã deploy"), "Up failure is reported");

        using var cts = new CancellationTokenSource(); commands.Clear(); var canceled = false;
        try
        {
            await DeployService.DeployAsync(Server(), "admin-webapp",
                (command, _, _) => { commands.Add(command); cts.Cancel(); return Task.FromResult(new CommandResult(0, "")); }, log, status, cts.Token);
        }
        catch (OperationCanceledException) { canceled = true; }
        Check(canceled && commands.Count == 1, "Cancel between pull and up prevents up");

        Check(DeployService.PullCommand(Server(directory: "/a'; reboot #", files: ["x y.yml", "b.yml"]), "web")
            == "cd '/a'\\''; reboot #' && docker compose -f 'x y.yml' -f 'b.yml' pull web", "Paths and files are shell-quoted");
        var sudo = DeployService.UpCommand(Server(directory: "/opt/app", sudo: true), "web");
        Check(sudo == "sudo -S -H -p '' sh -c 'exec </dev/null; cd '\\''/opt/app'\\'' && docker compose up -d --no-deps web'"
            && !sudo.Contains("secret"), "Sudo wraps the whole command without exposing the password");
        foreach (var service in new[] { "web; reboot", "-v", "$(id)", "web\n", "" })
            Check(Throws(() => DeployService.UpCommand(Server(), service)), "Reject invalid service name: " + service.Trim());
        foreach (var (name, server) in new[]
        {
            ("host", Server(host: "")), ("host with subnet", Server(host: "192.0.2.10 / 22")), ("port", Server(port: 0)), ("user", Server(user: "")),
            ("password", Server(password: "")), ("directory", Server(directory: "")), ("relative directory", Server(directory: "app"))
        }) Check(Throws(() => DeployService.Validate(server)), "Server settings require valid " + name);

        commands.Clear();
        Check((await DeployService.CheckAsync(Server(), Runner(0), log, default)).SequenceEqual(["web", "api"])
            && commands.Single().EndsWith("docker compose config --services"), "Server check is read-only and lists services");
        commands.Clear();
        Check(await Fails(() => DeployService.CheckAsync(Server(), Runner(1), log, default)), "Server check reports unreadable Compose");
        Check(!new Settings().DeployDocker, "Deploy is disabled by default");
    }

    private static bool Throws(Action action) { try { action(); return false; } catch (InvalidOperationException) { return true; } }
    private static async Task<bool> Fails(Func<Task> action) { try { await action(); return false; } catch (InvalidOperationException) { return true; } }
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("FAIL: " + message);
        Console.WriteLine("PASS: " + message);
    }
    private sealed class Immediate(Action<string> report) : IProgress<string> { public void Report(string value) => report(value); }
}
