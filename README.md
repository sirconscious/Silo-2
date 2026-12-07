# Silo

Silo is a tiny container engine written for a school project. It starts an
Alpine Linux container with its own hostname, filesystem, process list and
network (its own IP address, able to reach the host, other containers and the
internet), limits its memory, CPU and number of processes, and opens a shell
inside it.

It is deliberately the simplest version that works, meant to be fully
understood and grown later.

## The core rule: C# organizes, bash acts

The `Container` class (C#) stores the settings, checks they are valid, and
calls bash scripts in the right order. The scripts do all the Linux work:
copying files, cgroups, namespaces, network, killing processes.

Why? The .NET runtime always runs several threads. Creating namespaces or
forking from a multithreaded process is unsafe (the child gets only one
thread, possibly while another held a lock, and the kernel refuses some
namespace changes to multithreaded processes). Each script runs as a separate,
single-threaded bash process, so the problem never happens.

## The `Container` class

```csharp
var c = new Container();
c.SetHostname("web");
c.SetMemory("100M");
c.SetCpu(50);
c.SetPids(20);
c.SetIp("10.0.0.5");   // optional, picked automatically if not set
c.Start();
Console.WriteLine($"Started container {c.Id} with IP {c.Ip}");
c.Shell();      // opens a shell inside the container
c.Stop();
c.Delete();
```

| Property | Default | Meaning |
| --- | --- | --- |
| `Id` | random | 12 lowercase hex characters, made in the constructor |
| `Hostname` | `silo` | hostname inside the container |
| `Memory` | `100M` | memory limit (`100M`, `1G`, `max`…) |
| `CpuPercent` | `50` | percent of one CPU core, 1 to 100 |
| `MaxPids` | `20` | maximum number of processes |
| `Ip` | empty | IP address, `10.0.0.2` to `10.0.0.254`; picked by `Start()` if not set |
| `IsRunning` | computed | true if the container's cgroup has a process |

| Method | What it does |
| --- | --- |
| `SetHostname(name)` | 1–63 letters, digits, `-`, `.`, not starting with `-`. Only before `Start()`. |
| `SetMemory(value)` | A number with optional `K`/`M`/`G`, or `max`. Applied immediately if running. |
| `SetCpu(percent)` | 1 to 100. Applied immediately if running. |
| `SetPids(max)` | At least 1. Applied immediately if running. |
| `SetIp(ip)` | `10.0.0.2` to `10.0.0.254`, not used by another container. Only before `Start()`. |
| `Start()` | Picks the lowest free IP if none was set, then creates and starts the container in the background (`start.sh`). |
| `Shell()` | Opens a shell inside the container, connected to the terminal (`shell.sh`). |
| `Stop()` | Kills everything in the container; fine if already stopped (`stop.sh`). The container keeps its IP. |
| `Delete()` | Stops it if needed, removes its network, cgroup and files (`delete.sh`). Frees its IP. |

Invalid values throw `ArgumentException`; calling a method at the wrong time
(e.g. `Start()` twice) throws `InvalidOperationException`.

Which IPs are used? `start.sh` saves each container's IP in
`/var/lib/silo/containers/<id>/ip`, and `Container` reads all those files.
A stopped container still counts: its IP is only freed by `Delete()`.

## The scripts (`src/Silo/helpers/`)

| Script | Role |
| --- | --- |
| `start.sh <id> <hostname> <memory> <cpu> <pids> <ip>` | Copies the image, creates the cgroup with its limits and the network (`net-setup.sh`, `net-add.sh`), writes `/etc/resolv.conf`, saves the IP, starts `launch.sh` in the background inside the network namespace. Cleans up if anything fails. |
| `launch.sh` | Joins the cgroup, creates the mount/PID/UTS namespaces with `unshare`. |
| `init.sh` | Inside the namespaces: hostname, `/dev`, `pivot_root`, `/proc`, then runs the container command as PID 1. |
| `net-setup.sh` | Host side, shared by all containers: bridge `silo0`, IP forwarding, NAT and firewall rules. Only adds what is missing, so it is safe to run every time. |
| `net-add.sh <id> <ip>` | One container's network: namespace `silo-<id>`, veth pair, `eth0` with the IP, default route. Undoes everything if a step fails. |
| `net-remove.sh <id>` | Deletes the namespace and the veth pair. Does nothing if they don't exist. |
| `set-limits.sh <id> <memory> <cpu> <pids>` | Writes new limits to the cgroup of a running container. |
| `shell.sh <id>` | Finds the container's PID 1, joins its cgroup and namespaces (network included) with `nsenter` and runs `/bin/sh`. |
| `stop.sh <id>` | Kills every process with `cgroup.kill` and waits until they are gone. |
| `delete.sh <id>` | Stops, removes the network and the cgroup, checks no mount leaked, then removes the files. |

Every script checks that the ID is exactly 12 lowercase hex characters, so it
can never become a path like `../../etc`, and that an IP is `10.0.0.2` to
`10.0.0.254`.

Files on disk:

```
/var/lib/silo/images/alpine          the image (installed by scripts/setup-alpine.sh)
/var/lib/silo/containers/<id>/       one container: rootfs/, pid, ip, container.log
/sys/fs/cgroup/silo/<id>/            its cgroup (limits and process list)
/run/netns/silo-<id>                 its network namespace
```

## Networking

### A bridge, one veth cable per container, and NAT

```
   container web                  container db
  ┌───────────────┐             ┌───────────────┐
  │ eth0 10.0.0.2 │             │ eth0 10.0.0.3 │     each in its own
  └───────┬───────┘             └───────┬───────┘     network namespace
          │ veth pair                   │ veth pair   (silo-<id>)
  ┌───────┴─────────────────────────────┴───────┐
  │ vethXXXXXXXX    silo0 bridge   vethYYYYYYYY │   on the host
  │                 10.0.0.1/24                 │
  └──────────────────────┬──────────────────────┘
                         │ IP forwarding + NAT (masquerade)
                 host's network card ──► internet
```

- **The bridge `silo0`** (`10.0.0.1/24`) is a virtual switch on the host. It
  is also the containers' router: their default route goes to `10.0.0.1`.
- **A veth pair** is a virtual cable with two ends. One end is plugged into
  `silo0` (`veth` + the first 8 characters of the ID, because interface names
  are limited to 15 characters). The other end is moved into the container's
  network namespace and renamed `eth0`.
- **Container to container:** both are plugged into the same switch, so
  packets go straight across `silo0`.
- **Container to internet:** the host forwards the packet
  (`net.ipv4.ip_forward=1`) and NAT rewrites its source `10.0.0.x` into the
  host's own address, so the answer comes back to the host, which hands it
  back to the container.
- **DNS:** `start.sh` writes `nameserver 1.1.1.1` to the container's
  `/etc/resolv.conf`.

### Why no "go" signal is needed

A program inherits the namespaces of the process that starts it. So
`start.sh` first creates the network namespace and configures it completely
(`eth0`, IP, route), and only then starts the container *inside* it:

```bash
setsid nsenter --net=/run/netns/silo-<id> bash launch.sh ...
```

`unshare` (in `launch.sh`) then creates new mount, PID and UTS namespaces, but
keeps the network one it was started in. The container is born with its
network ready, so nothing has to be done after it starts, and `launch.sh` and
`init.sh` didn't have to change at all.

The other order (start the container first, then move a veth into it) would
need the container to wait for a "network is ready" signal before running its
command.

### Why `nsenter --net` and not `ip netns exec`

`ip netns exec` was the first choice, but it does more than switching the
network namespace: it also remounts `/sys` so it shows the new network's
interfaces. That fresh `/sys` hides `/sys/fs/cgroup`, and `launch.sh` failed
with "is not a cgroup directory". `nsenter --net` switches only the network
namespace and leaves the mounts alone.

### Fedora: firewalld

Fedora runs **firewalld**, which has its own rules, separate from the
`iptables` ones added by `net-setup.sh`. By default it drops traffic
forwarded from an interface it doesn't know, so the containers could reach
the host but not the internet. When firewalld is active, `net-setup.sh` puts
`silo0` in firewalld's `trusted` zone:

```bash
firewall-cmd --zone=trusted --add-interface=silo0
```

This is runtime only (no `--permanent`): it disappears on reboot or
`firewall-cmd --reload`, and `net-setup.sh` adds it back the next time a
container starts.

`iptables` must be installed (on Fedora it is the nftables-backed
`iptables-nft`). If it is missing, `net-setup.sh` stops and says what to
install.

## Build and run

Requirements: Linux with cgroups v2, util-linux (`unshare`, `nsenter`,
`setsid`, `findmnt`), iproute2 (`ip`), iptables, procps (`sysctl`), awk,
bash, and the .NET 10 SDK.

```bash
# 1. Install the Alpine image (once)
sudo bash scripts/setup-alpine.sh

# 2. Publish. Self-contained, so root does not need dotnet on its PATH.
DOTNET_ROOT=~/.dotnet ~/.dotnet/dotnet publish src/Silo/Silo.csproj \
    -c Release -r linux-x64 --self-contained -o publish

# 3. Run the demo in a real terminal: it starts two containers, "web" and
#    "db", and opens a shell in "web" (try: ping -c 2 10.0.0.3).
#    Type "exit" to leave; Silo then deletes both containers.
sudo ./publish/silo
```

## Known limitations

- **No port publishing yet.** A server in a container can't be reached from
  outside the host.
- **At most 253 containers.** IPs are limited to `10.0.0.2`–`10.0.0.254`.
- **The bridge and NAT rules stay on the host after Silo exits.** They're
  harmless, and they disappear on reboot.
- **A Silo killed with `kill -9` can leave a network namespace behind.**
  `ip netns delete silo-<id>` removes it.
- **Stop is always SIGKILL.** Processes get no chance to clean up.
- **Each container copies the whole image.** No layers or overlay filesystem.
- **Nothing is saved between runs.** The demo deletes its containers on exit;
  there is no list of containers and no command-line options yet.
- **Only one image** (`alpine`), and the container command is fixed
  (`tail -f /dev/null`, which just keeps it alive).
