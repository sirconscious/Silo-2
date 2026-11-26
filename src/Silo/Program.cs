// Program.cs - the command line. It reads the arguments, then calls the
// Container class. All the real work happens in Container (and the scripts).
using Silo;

const string Usage = """
    usage:
      sudo silo create [--memory 100M] [--cpus 50] [--pids 20]
      sudo silo list
      sudo silo update <id> [--memory VALUE] [--cpus N] [--pids N]
      sudo silo stop <id>
      sudo silo delete <id>
      sudo silo shell <id>
    """;

// No arguments or --help: print the usage (no root needed for this).
if (args.Length == 0 || args[0] is "--help" or "-h" or "help")
{
    Console.WriteLine(Usage);
    return 0;
}

// Cgroups, namespaces and /var/lib/silo all require root.
if (!Environment.IsPrivilegedProcess)
{
    Console.Error.WriteLine("silo: must run as root (try: sudo silo ...)");
    return 1;
}

try
{
    switch (args[0])
    {
        case "create":
        {
            // silo create [--memory 100M] [--cpus 50] [--pids 20]
            Dictionary<string, string> options = ParseOptions(args, 1);
            Container container = Container.Create(
                options.GetValueOrDefault("--memory", "100M"),
                GetInt(options, "--cpus", 50),
                GetInt(options, "--pids", 20));
            Console.WriteLine(container.Id);
            break;
        }

        case "list":
        {
            // silo list
            Console.WriteLine($"{"ID",-14}{"MEMORY",-8}{"CPU",-6}{"PIDS",-6}STATUS");
            foreach (Container container in ContainerRegistry.LoadAll())
            {
                string status = container.IsRunning ? "running" : "stopped";
                Console.WriteLine(
                    $"{container.Id,-14}{container.Memory,-8}{container.CpuPercent,-6}{container.MaxPids,-6}{status}");
            }
            break;
        }

        case "update":
        {
            // silo update <id> [--memory VALUE] [--cpus N] [--pids N]
            // Options that are not given keep their current value.
            Container container = FindContainer(args);
            Dictionary<string, string> options = ParseOptions(args, 2);
            container.UpdateLimits(
                options.GetValueOrDefault("--memory", container.Memory),
                GetInt(options, "--cpus", container.CpuPercent),
                GetInt(options, "--pids", container.MaxPids));
            break;
        }

        case "stop":
            // silo stop <id>
            CheckArgCount(args, 2);
            FindContainer(args).Stop();
            break;

        case "delete":
            // silo delete <id>
            CheckArgCount(args, 2);
            FindContainer(args).Delete();
            break;

        case "shell":
        {
            // silo shell <id>
            // The ID is safe to pass on: FindContainer only returns containers
            // whose ID was validated when they were loaded.
            CheckArgCount(args, 2);
            Container container = FindContainer(args);
            BashRunner.RunInteractive("shell.sh", container.Id);
            break;
        }

        default:
            throw new ArgumentException($"unknown command '{args[0]}' (try: silo --help)");
    }
    return 0;
}
catch (Exception e)
{
    // Every error ends up here: one clear line on stderr, exit code 1.
    Console.Error.WriteLine($"silo: {e.Message}");
    return 1;
}

// args[1] is the container ID. Throws if it is missing or unknown.
static Container FindContainer(string[] args)
{
    if (args.Length < 2)
    {
        throw new ArgumentException($"missing container id (usage: silo {args[0]} <id>)");
    }
    return ContainerRegistry.Find(args[1])
        ?? throw new ArgumentException($"no container with id {args[1]}");
}

// For commands that take exactly an ID and nothing else.
static void CheckArgCount(string[] args, int expected)
{
    if (args.Length > expected)
    {
        throw new ArgumentException($"too many arguments (usage: silo {args[0]} <id>)");
    }
}

// Reads "--name value" pairs starting at args[start] into a dictionary.
static Dictionary<string, string> ParseOptions(string[] args, int start)
{
    var options = new Dictionary<string, string>();
    for (int i = start; i < args.Length; i += 2)
    {
        string name = args[i];
        if (name is not ("--memory" or "--cpus" or "--pids"))
        {
            throw new ArgumentException($"unknown option '{name}'");
        }
        if (i + 1 >= args.Length)
        {
            throw new ArgumentException($"option {name} needs a value");
        }
        options[name] = args[i + 1];
    }
    return options;
}

// Returns the option as a number, or the default if it was not given.
static int GetInt(Dictionary<string, string> options, string name, int defaultValue)
{
    if (!options.TryGetValue(name, out string? text))
    {
        return defaultValue;
    }
    if (!int.TryParse(text, out int value))
    {
        throw new ArgumentException($"{name} must be a whole number, not '{text}'");
    }
    return value;
}
