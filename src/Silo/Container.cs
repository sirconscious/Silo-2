using System.Text.RegularExpressions;

namespace Silo;

/// <summary>
/// One container: its ID and its limits. The methods decide *what* to do and in
/// which order; the helper scripts do the actual Linux work.
/// </summary>
public class Container
{
    /// <summary>12 lowercase hex characters, e.g. "3f9a1c2b7d4e".</summary>
    public string Id { get; }

    /// <summary>Memory limit in cgroup format: "100M", "1G", or "max".</summary>
    public string Memory { get; private set; }

    /// <summary>Percent of one CPU core, 1 to 100.</summary>
    public int CpuPercent { get; private set; }

    /// <summary>Maximum number of processes, at least 1.</summary>
    public int MaxPids { get; private set; }

    /// <summary>
    /// True if the container's cgroup has at least one process in it. The kernel
    /// lists every process of a cgroup in its cgroup.procs file, so an empty or
    /// missing file means nothing is running (for example after a reboot, since
    /// cgroups live in memory and disappear).
    /// </summary>
    public bool IsRunning
    {
        get
        {
            string procs = $"/sys/fs/cgroup/silo/{Id}/cgroup.procs";
            return File.Exists(procs) && File.ReadAllText(procs).Trim().Length > 0;
        }
    }

    /// <summary>Builds a container object (used by the registry when it reads the file).</summary>
    public Container(string id, string memory, int cpuPercent, int maxPids)
    {
        CheckId(id);
        ValidateLimits(memory, cpuPercent, maxPids);
        Id = id;
        Memory = memory;
        CpuPercent = cpuPercent;
        MaxPids = maxPids;
    }

    /// <summary>Creates a container, starts it in the background, and saves it.</summary>
    public static Container Create(string memory, int cpuPercent, int maxPids)
    {
        ValidateLimits(memory, cpuPercent, maxPids);

        // A GUID without dashes is 32 hex characters; 12 is short to type and
        // still practically never collides.
        string id = Guid.NewGuid().ToString("N")[..12];

        BashRunner.Run("create.sh", id, memory, cpuPercent.ToString(), maxPids.ToString());

        var container = new Container(id, memory, cpuPercent, maxPids);
        ContainerRegistry.Add(container);
        return container;
    }

    /// <summary>Kills everything running in the container. Fine if already stopped.</summary>
    public void Stop()
    {
        CheckId(Id);
        BashRunner.Run("stop.sh", Id);
    }

    /// <summary>Stops the container, removes its files and cgroup, and forgets it.</summary>
    public void Delete()
    {
        CheckId(Id);
        BashRunner.Run("delete.sh", Id);
        ContainerRegistry.Remove(Id);
    }

    /// <summary>Changes the limits of a running container.</summary>
    public void UpdateLimits(string memory, int cpuPercent, int maxPids)
    {
        CheckId(Id);
        ValidateLimits(memory, cpuPercent, maxPids);

        // Change the cgroup first: only save the new values once the kernel accepted them.
        BashRunner.Run("update.sh", Id, memory, cpuPercent.ToString(), maxPids.ToString());

        Memory = memory;
        CpuPercent = cpuPercent;
        MaxPids = maxPids;
        ContainerRegistry.Update(this);
    }

    /// <summary>True if the text is a valid container ID (12 lowercase hex characters).</summary>
    public static bool IsValidId(string id) => Regex.IsMatch(id, "^[0-9a-f]{12}$");

    // The ID becomes part of paths like /var/lib/silo/containers/<id>, and
    // delete.sh runs "rm -rf" on that path. Checking the format means a bad ID
    // such as "../../etc" can never reach a script.
    private static void CheckId(string id)
    {
        if (!IsValidId(id))
        {
            throw new ArgumentException($"invalid container id '{id}' (expected 12 lowercase hex characters)");
        }
    }

    // Shared by Create and UpdateLimits.
    private static void ValidateLimits(string memory, int cpuPercent, int maxPids)
    {
        // "max" (no limit), or a positive number of bytes with an optional K, M or G suffix.
        if (memory != "max" && !Regex.IsMatch(memory, "^[1-9][0-9]*[KMG]?$"))
        {
            throw new ArgumentException($"invalid memory '{memory}' (examples: 100M, 1G, max)");
        }
        if (cpuPercent < 1 || cpuPercent > 100)
        {
            throw new ArgumentException($"invalid cpu '{cpuPercent}' (must be 1 to 100)");
        }
        if (maxPids < 1)
        {
            throw new ArgumentException($"invalid pids '{maxPids}' (must be at least 1)");
        }
    }
}
