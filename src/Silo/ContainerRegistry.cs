namespace Silo;

/// <summary>
/// Reads and writes /var/lib/silo/containers.txt. Nothing else.
/// One line per container: "&lt;id&gt; &lt;memory&gt; &lt;cpuPercent&gt; &lt;maxPids&gt;".
/// </summary>
public static class ContainerRegistry
{
    private const string FilePath = "/var/lib/silo/containers.txt";

    /// <summary>Reads every container. A missing file means no containers.</summary>
    public static List<Container> LoadAll()
    {
        var containers = new List<Container>();
        if (!File.Exists(FilePath))
        {
            return containers;
        }

        string[] lines = File.ReadAllLines(FilePath);
        for (int i = 0; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i]))
            {
                continue;
            }

            string[] fields = lines[i].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length != 4
                || !int.TryParse(fields[2], out int cpu)
                || !int.TryParse(fields[3], out int pids))
            {
                throw new Exception($"{FilePath} line {i + 1} is malformed: '{lines[i]}'");
            }

            containers.Add(new Container(fields[0], fields[1], cpu, pids));
        }
        return containers;
    }

    /// <summary>Returns the container with this ID, or null.</summary>
    public static Container? Find(string id)
    {
        return LoadAll().Find(c => c.Id == id);
    }

    /// <summary>Adds a new container to the file.</summary>
    public static void Add(Container container)
    {
        List<Container> all = LoadAll();
        if (all.Exists(c => c.Id == container.Id))
        {
            throw new Exception($"container {container.Id} is already in the registry");
        }
        all.Add(container);
        Save(all);
    }

    /// <summary>Rewrites this container's line with its current limits.</summary>
    public static void Update(Container container)
    {
        List<Container> all = LoadAll();
        int index = all.FindIndex(c => c.Id == container.Id);
        if (index < 0)
        {
            throw new Exception($"no container with id {container.Id}");
        }
        all[index] = container;
        Save(all);
    }

    /// <summary>Removes the container with this ID (does nothing if it isn't there).</summary>
    public static void Remove(string id)
    {
        List<Container> all = LoadAll();
        all.RemoveAll(c => c.Id == id);
        Save(all);
    }

    // Write to a temporary file, then rename it over the real one. On Linux a
    // rename within one filesystem is atomic: anyone reading the file sees
    // either the old version or the new one, never half of it, even if Silo
    // crashes in the middle of writing.
    private static void Save(List<Container> containers)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        string tempPath = FilePath + ".tmp";
        File.WriteAllLines(tempPath,
            containers.Select(c => $"{c.Id} {c.Memory} {c.CpuPercent} {c.MaxPids}"));
        File.Move(tempPath, FilePath, overwrite: true);
    }
}
