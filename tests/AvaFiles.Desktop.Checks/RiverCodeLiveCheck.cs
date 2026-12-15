using AvaFiles.Desktop;

/// <summary>Reads the threads of a real project through the selected app's t3 command.</summary>
internal static class RiverCodeLiveCheck
{
    internal static int Run(string[] args)
    {
        var app = args[0] == "--t3-code-live" ? CodeAssistant.T3 : CodeAssistant.River;
        if (args.Length != 2 || !Directory.Exists(args[1]))
        {
            Console.Error.WriteLine($"Pass {args[0]} <project folder> with {app.Name} running.");
            return 2;
        }
        if (RiverCodeCli.Find(app) is not { } cli)
        {
            Console.Error.WriteLine($"No {app.Name} command in T3CODE_HOME, ~/{app.Home}/bin or PATH.");
            return 1;
        }
        var started = System.Diagnostics.Stopwatch.StartNew();
        var list = cli.List(Path.GetFullPath(args[1]), null, default).GetAwaiter().GetResult();
        Console.WriteLine($"{cli.Command} answered {list.Outcome} with {list.Threads.Count} threads of project {list.ProjectId} in {started.ElapsedMilliseconds} ms.");
        if (list.Outcome != RiverListOutcome.Threads) return 1;
        if (list.ProjectId != null)
        {
            started.Restart();
            var byId = cli.List(Path.GetTempPath(), list.ProjectId, default).GetAwaiter().GetResult();
            Console.WriteLine($"By project id: {byId.Outcome} with {byId.Threads.Count} threads in {started.ElapsedMilliseconds} ms.");
            if (byId.Outcome != RiverListOutcome.Threads || byId.Threads.Count != list.Threads.Count) return 1;
        }
        var now = DateTimeOffset.UtcNow;
        foreach (var thread in list.Relevant(now)) Console.WriteLine($"  {thread.Title} · {thread.Describe(now)} · {thread.Link}");
        if (list.Threads.FirstOrDefault() is { } first)
        {
            if (first.Link == null)
            {
                Console.Error.WriteLine($"Missing or unsupported {app.Name} thread link.");
                return 1;
            }
            string? message = cli.LastMessage(first.Id, default).GetAwaiter().GetResult();
            Console.WriteLine(message == null ? $"No latest message for {first.Title}." : $"Latest message of {first.Title}: {message[..Math.Min(message.Length, 120)]}");
        }
        return 0;
    }
}
