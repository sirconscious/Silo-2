// Program.cs - a short demo of the Container class: start two containers, open
// a shell in the first one (it can reach the second over the network), and
// clean everything up when the shell exits.
using Silo;

// Cgroups, namespaces, the network and /var/lib/silo all require root.
if (!Environment.IsPrivilegedProcess)
{
    Console.Error.WriteLine("silo: must run as root (try: sudo ./silo)");
    return 1;
}

// Ctrl+C in a terminal sends SIGINT to every process in the foreground group,
// and that includes Silo, not just the container's shell. Without this, Ctrl+C
// typed inside the container would kill Silo before it cleans up.
Console.CancelKeyPress += (_, e) => e.Cancel = true;

var web = new Container();
var db = new Container();
int exitCode = 0;
try
{
    web.SetHostname("web");
    web.SetMemory("100M");
    web.SetCpu(50);
    web.SetPids(20);
    web.Start(); // no SetIp(): the lowest free IP is picked
    Console.WriteLine($"Started container {web.Id} with IP {web.Ip}");

    db.SetHostname("db");
    db.Start();
    Console.WriteLine($"Started container {db.Id} with IP {db.Ip}");

    Console.WriteLine($"Opening a shell in '{web.Hostname}'. Try: ping -c 2 {db.Ip}");
    web.Shell(); // returns when the user types "exit"
}
catch (Exception e)
{
    // Every error ends up here: one clear line on stderr, exit code 1.
    Console.Error.WriteLine($"silo: {e.Message}");
    exitCode = 1;
}
finally
{
    // Always clean up, even after an error. Delete() stops the container
    // first, and is safe on a container that never started. Each one gets its
    // own try, so a failure on the first still cleans up the second.
    foreach (Container c in new[] { web, db })
    {
        try
        {
            c.Delete();
            Console.WriteLine($"Stopped and deleted container {c.Id}");
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"silo: {e.Message}");
            exitCode = 1;
        }
    }
}
return exitCode;
