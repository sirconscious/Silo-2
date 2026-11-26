using System.Diagnostics;

namespace Silo;

/// <summary>
/// Runs one helper script from the helpers/ folder and reports failures clearly.
/// C# never touches namespaces or cgroups itself: every Linux action happens in
/// one of these scripts (see the README, "C# organizes, bash acts").
/// </summary>
public static class BashRunner
{
    // The helpers/ folder is copied next to the executable at build/publish time.
    private static readonly string HelpersPath = Path.Combine(AppContext.BaseDirectory, "helpers");

    /// <summary>Runs a script, captures its output, and throws if it fails.</summary>
    public static void Run(string script, params string[] args)
    {
        ProcessStartInfo info = MakeStartInfo(script, args);
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;

        using Process process = Process.Start(info)
            ?? throw new Exception($"could not start {script}");

        // Read stdout and stderr at the same time. If we read one to the end
        // first, and the script fills the other pipe (its buffer is only ~64 KB),
        // the script blocks on its write while we block on our read: a deadlock.
        //
        // Note: ReadToEnd returns only when *every* process holding the pipe has
        // closed it. That is why create.sh redirects the background container's
        // output to container.log: otherwise Silo would wait forever.
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        Task.WaitAll(stdout, stderr);

        if (process.ExitCode != 0)
        {
            throw new Exception(
                $"{script} failed (exit code {process.ExitCode}): {stderr.Result.Trim()}");
        }
    }

    /// <summary>
    /// Runs a script connected to the user's terminal (used for `silo shell`).
    /// Nothing is redirected, so the user types directly into the script.
    /// </summary>
    public static void RunInteractive(string script, params string[] args)
    {
        ProcessStartInfo info = MakeStartInfo(script, args);

        // Ctrl+C in a terminal sends SIGINT to every process in the foreground
        // process group, which includes Silo itself. Without this, Ctrl+C typed
        // inside the container shell would kill Silo. Ignoring it here lets the
        // container's shell handle Ctrl+C on its own.
        ConsoleCancelEventHandler ignore = (_, e) => e.Cancel = true;
        Console.CancelKeyPress += ignore;
        try
        {
            using Process process = Process.Start(info)
                ?? throw new Exception($"could not start {script}");
            process.WaitForExit();

            if (process.ExitCode != 0)
            {
                throw new Exception($"{script} failed (exit code {process.ExitCode})");
            }
        }
        finally
        {
            Console.CancelKeyPress -= ignore;
        }
    }

    // Builds "bash <helpers>/<script> args...". Running through bash means the
    // scripts don't need the executable bit. ArgumentList passes each argument
    // separately, so spaces or quotes in a value can never split or inject arguments.
    private static ProcessStartInfo MakeStartInfo(string script, string[] args)
    {
        string path = Path.Combine(HelpersPath, script);
        if (!File.Exists(path))
        {
            throw new Exception($"helper script not found: {path}");
        }

        var info = new ProcessStartInfo("bash") { UseShellExecute = false };
        info.ArgumentList.Add(path);
        foreach (string arg in args)
        {
            info.ArgumentList.Add(arg);
        }
        return info;
    }
}
