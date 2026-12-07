// Container.cs - the only class of Silo.
//
// Core rule: C# organizes, bash acts. This class stores the settings, checks
// they are valid, and calls the helper scripts in the right order. The
// scripts do all the Linux work (copying files, cgroups, namespaces, killing
// processes).
//
// Why? The .NET runtime always runs several threads (garbage collector, thread
// pool...). Creating namespaces or forking from a multithreaded process is
// unsafe: the child gets a copy of only one thread, possibly while another
// thread held a lock, and the kernel even refuses some namespace changes
// (like a new user namespace) to multithreaded processes. Each script runs as
// a separate, single-threaded bash process, so the problem never happens.
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Silo;

public class Container
{
    // The helpers/ folder is copied next to the executable at build/publish time.
    private static readonly string Helpers = Path.Combine(AppContext.BaseDirectory, "helpers");

    // One folder per container. start.sh saves each container's IP in <id>/ip.
    private const string ContainersDir = "/var/lib/silo/containers";

    // Set by Start(). The hostname can only change before this.
    private bool _started;

    /// <summary>12 lowercase hex characters, e.g. "3f9a1c2b7d4e".</summary>
    public string Id { get; }

    /// <summary>Hostname inside the container.</summary>
    public string Hostname { get; private set; } = "silo";

    /// <summary>Memory limit in cgroup format: "100M", "1G", or "max".</summary>
    public string Memory { get; private set; } = "100M";

    /// <summary>Percent of one CPU core, 1 to 100.</summary>
    public int CpuPercent { get; private set; } = 50;

    /// <summary>Maximum number of processes, at least 1.</summary>
    public int MaxPids { get; private set; } = 20;

    /// <summary>IP address, 10.0.0.2 to 10.0.0.254. Empty until set, or picked by Start().</summary>
    public string Ip { get; private set; } = "";

    /// <summary>
    /// True if the container's cgroup has at least one process. The kernel
    /// lists every process of a cgroup in its cgroup.procs file, so a missing
    /// or empty file means nothing is running.
    /// </summary>
    public bool IsRunning
    {
        get
        {
            string procs = $"/sys/fs/cgroup/silo/{Id}/cgroup.procs";
            return File.Exists(procs) && File.ReadAllText(procs).Trim().Length > 0;
        }
    }

    public Container()
    {
        // A GUID without dashes is 32 lowercase hex characters. 12 are short to
        // type and still practically never collide. Because the ID is always
        // made here, every script receives a safe ID (no "../" possible).
        Id = Guid.NewGuid().ToString("N")[..12];
    }

    /// <summary>Sets the hostname. Only before Start(): it is applied when the container starts.</summary>
    public void SetHostname(string name)
    {
        if (_started)
        {
            throw new InvalidOperationException("the hostname can only be set before Start()");
        }
        // Hostname rules: 1 to 63 characters, letters, digits, '-' and '.', not starting with '-'.
        if (!Regex.IsMatch(name, "^[A-Za-z0-9.][A-Za-z0-9.-]{0,62}$"))
        {
            throw new ArgumentException(
                $"invalid hostname '{name}' (1 to 63 letters, digits, '-' or '.', not starting with '-')");
        }
        Hostname = name;
    }

    /// <summary>Sets the memory limit ("100M", "1G", "max"...). Applied immediately if running.</summary>
    public void SetMemory(string value)
    {
        // A positive number (no leading 0, so "0" and "0M" are refused) with an
        // optional K, M or G suffix, or "max" for no limit.
        if (value != "max" && !Regex.IsMatch(value, "^[1-9][0-9]*[KMG]?$"))
        {
            throw new ArgumentException($"invalid memory '{value}' (examples: 100M, 1G, max)");
        }
        Memory = value;
        ApplyLimitsIfRunning();
    }

    /// <summary>Sets the CPU limit in percent of one core. Applied immediately if running.</summary>
    public void SetCpu(int percent)
    {
        if (percent < 1 || percent > 100)
        {
            throw new ArgumentException($"invalid cpu '{percent}' (must be 1 to 100)");
        }
        CpuPercent = percent;
        ApplyLimitsIfRunning();
    }

    /// <summary>Sets the maximum number of processes. Applied immediately if running.</summary>
    public void SetPids(int max)
    {
        if (max < 1)
        {
            throw new ArgumentException($"invalid pids '{max}' (must be at least 1)");
        }
        MaxPids = max;
        ApplyLimitsIfRunning();
    }

    /// <summary>Sets the IP address (10.0.0.2 to 10.0.0.254, not used by another container). Only before Start().</summary>
    public void SetIp(string ip)
    {
        if (_started)
        {
            throw new InvalidOperationException("the IP can only be set before Start()");
        }
        // 10.0.0.0 is the network itself, 10.0.0.1 the bridge (the containers'
        // router) and 10.0.0.255 broadcast, so 2 to 254 are left. No leading
        // zeros, so "10.0.0.05" is refused. \z instead of $: in .NET, $ also
        // matches before a final "\n", so "10.0.0.2\n" would pass.
        Match match = Regex.Match(ip, @"^10\.0\.0\.([1-9][0-9]{0,2})\z");
        if (!match.Success || int.Parse(match.Groups[1].Value) is < 2 or > 254)
        {
            throw new ArgumentException($"invalid ip '{ip}' (must be 10.0.0.2 to 10.0.0.254)");
        }
        if (GetUsedIps().Contains(ip))
        {
            throw new ArgumentException($"ip {ip} is already used by another container");
        }
        Ip = ip;
    }

    /// <summary>Creates and starts the container in the background.</summary>
    public void Start()
    {
        if (_started)
        {
            throw new InvalidOperationException($"container {Id} was already started");
        }

        HashSet<string> used = GetUsedIps();
        if (Ip == "")
        {
            // No IP chosen: take the lowest free one.
            Ip = Enumerable.Range(2, 253).Select(n => $"10.0.0.{n}").FirstOrDefault(ip => !used.Contains(ip))
                ?? throw new InvalidOperationException("no free IP left (at most 253 containers)");
        }
        else if (used.Contains(Ip))
        {
            // Checked again: another container may have taken it since SetIp().
            throw new InvalidOperationException($"ip {Ip} is already used by another container");
        }

        RunScript("start.sh", Id, Hostname, Memory, CpuPercent.ToString(), MaxPids.ToString(), Ip);
        _started = true;
    }

    /// <summary>Opens a shell inside the container. Returns when the user types "exit".</summary>
    public void Shell()
    {
        if (!IsRunning)
        {
            throw new InvalidOperationException($"container {Id} is not running");
        }
        // The exit code is ignored on purpose: "exit" returns the status of the
        // user's last command (e.g. 137 after a process was killed), which is
        // not a Silo error. If shell.sh itself fails, its message is already
        // on the terminal.
        RunScriptInteractive("shell.sh", Id);
    }

    /// <summary>Kills everything in the container. Fine if already stopped.</summary>
    public void Stop() => RunScript("stop.sh", Id);

    /// <summary>Stops the container if needed, then removes its cgroup and files.</summary>
    public void Delete() => RunScript("delete.sh", Id);

    // The IPs of every existing container (running or stopped: a stopped
    // container keeps its IP until it is deleted). start.sh saves each one in
    // /var/lib/silo/containers/<id>/ip.
    private static HashSet<string> GetUsedIps()
    {
        var used = new HashSet<string>();
        if (!Directory.Exists(ContainersDir))
        {
            return used; // no container was ever created
        }
        foreach (string dir in Directory.GetDirectories(ContainersDir))
        {
            string file = Path.Combine(dir, "ip");
            if (File.Exists(file))
            {
                used.Add(File.ReadAllText(file).Trim());
            }
        }
        return used;
    }

    // Cgroup limits can change while a container runs: the kernel applies a
    // new value as soon as it is written.
    private void ApplyLimitsIfRunning()
    {
        if (IsRunning)
        {
            RunScript("set-limits.sh", Id, Memory, CpuPercent.ToString(), MaxPids.ToString());
        }
    }

    // Runs "bash <helpers>/<script> args...", captures its output, and throws if it fails.
    private static void RunScript(string script, params string[] args)
    {
        ProcessStartInfo info = MakeStartInfo(script, args);
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;

        using Process process = Process.Start(info)
            ?? throw new Exception($"could not start {script}");

        // Read stdout and stderr at the same time. If we read one to the end
        // first while the script fills the other pipe (its buffer is ~64 KB),
        // the script blocks on its write and we block on our read: a deadlock.
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        Task.WaitAll(stdout, stderr);

        if (process.ExitCode != 0)
        {
            throw new Exception($"{script} failed (exit code {process.ExitCode}): {stderr.Result.Trim()}");
        }
    }

    // Same, but connected to the user's terminal (nothing redirected), so the
    // user can type into the script. Used by Shell(). Returns the exit code
    // instead of throwing, because the caller decides what it means.
    private static int RunScriptInteractive(string script, params string[] args)
    {
        using Process process = Process.Start(MakeStartInfo(script, args))
            ?? throw new Exception($"could not start {script}");
        process.WaitForExit();
        return process.ExitCode;
    }

    // Running through "bash" means the scripts don't need the executable bit.
    // ArgumentList passes each argument separately (never one big string), so
    // a space or quote in a value can't split it or inject extra arguments.
    private static ProcessStartInfo MakeStartInfo(string script, string[] args)
    {
        var info = new ProcessStartInfo("bash") { UseShellExecute = false };
        info.ArgumentList.Add(Path.Combine(Helpers, script));
        foreach (string arg in args)
        {
            info.ArgumentList.Add(arg);
        }
        return info;
    }
}
