using System.Runtime.InteropServices;
using Npgsql;

namespace StockExchange.HgenPromotion;

/// <summary>
/// Operator-only endpoint safety. Requires private Unix socket directories owned by the
/// current user, refuses the retained original HGEN state root and known live target
/// locations/database, and requires the actual (endpoint, port, database) pair to differ
/// independent of connection usernames/passwords.
/// </summary>
internal static class EndpointSafety
{
    private const string OriginalRetainedRoot = "/home/ubuntu/hgen-state-BVDMWL0H/hgen-v4";
    private const string LiveTargetDatabase = "stock_exchange";

    private static readonly string[] DeniedLiveSocketDirectories =
    {
        "/run/postgresql", "/var/run/postgresql", "/var/lib/postgresql"
    };

    public static void Validate(string sourceConnectionString, string targetConnectionString)
    {
        var source = Parse(sourceConnectionString, "source");
        var target = Parse(targetConnectionString, "target");

        var sourceSocket = ValidateSocketDirectory(source.Host, "source");
        var targetSocket = ValidateSocketDirectory(target.Host, "target");

        RequireNotOriginalRetained(sourceSocket, "source");
        RequireNotOriginalRetained(targetSocket, "target");
        RequireNotLiveTarget(sourceSocket, source.Database, "source");
        RequireNotLiveTarget(targetSocket, target.Database, "target");

        if (string.Equals(sourceSocket, targetSocket, StringComparison.Ordinal) &&
            source.Port == target.Port &&
            string.Equals(source.Database, target.Database, StringComparison.Ordinal))
            throw new PromotionGateException("safety",
                "Source and target resolve to the same endpoint/port/database; usernames do not make them distinct.");
    }

    private sealed record ParsedEndpoint(string Host, int Port, string Database);

    private static ParsedEndpoint Parse(string connectionString, string label)
    {
        try
        {
            var builder = new NpgsqlConnectionStringBuilder(connectionString);
            var host = builder.Host ?? "";
            var database = builder.Database ?? "";
            if (string.IsNullOrWhiteSpace(host))
                throw new PromotionGateException("safety", $"{label} connection has no Unix socket host.");
            if (string.IsNullOrWhiteSpace(database))
                throw new PromotionGateException("safety", $"{label} connection has no database.");
            if (builder.Port is <= 0 or > 65535)
                throw new PromotionGateException("safety", $"{label} connection has an invalid port.");
            return new ParsedEndpoint(host, builder.Port, database);
        }
        catch (PromotionGateException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new PromotionGateException("safety", $"{label} connection string is invalid: {ex.Message}");
        }
    }

    private static string ValidateSocketDirectory(string host, string label)
    {
        if (!Path.IsPathFullyQualified(host) || !host.StartsWith('/'))
            throw new PromotionGateException("safety",
                $"{label} must use an absolute private Unix socket directory; TCP/live hosts are refused.");

        var fullPath = Path.GetFullPath(host);
        var info = new DirectoryInfo(fullPath);
        if (!info.Exists)
            throw new PromotionGateException("safety", $"{label} socket directory does not exist: {fullPath}");
        if (info.LinkTarget != null)
            throw new PromotionGateException("safety", $"{label} socket directory must not be a symlink: {fullPath}");

        if (StatNoFollow(fullPath, out var stat) != 0)
            throw new PromotionGateException("safety", $"{label} socket directory cannot be inspected: {fullPath}");
        if ((stat.stx_mode & 0xF000) == 0xA000)
            throw new PromotionGateException("safety", $"{label} socket directory must not be a symlink: {fullPath}");
        if ((stat.stx_mode & 0xF000) != 0x4000)
            throw new PromotionGateException("safety", $"{label} socket path is not a directory: {fullPath}");
        var euid = GetEuid();
        if (stat.stx_uid != euid)
            throw new PromotionGateException("safety",
                $"{label} socket directory must be owned by the current user (uid {euid}, found {stat.stx_uid}): {fullPath}");
        if ((stat.stx_mode & 0x1FF) != 0x1C0 || (stat.stx_mode & 0xE00) != 0)
            throw new PromotionGateException("safety",
                $"{label} socket directory must be private owner-only mode 0700: {fullPath}");

        return RealPath(fullPath, label);
    }

    private static void RequireNotOriginalRetained(string resolvedSocket, string label)
    {
        var root = Directory.Exists(OriginalRetainedRoot)
            ? RealPath(OriginalRetainedRoot, "original retained HGEN root")
            : Path.GetFullPath(OriginalRetainedRoot);
        if (IsSameOrUnder(resolvedSocket, root))
            throw new PromotionGateException("safety",
                $"{label} socket resolves under the retained original HGEN PostgreSQL root ({OriginalRetainedRoot}); use a private copy.");
    }

    private static void RequireNotLiveTarget(string resolvedSocket, string database, string label)
    {
        foreach (var denied in DeniedLiveSocketDirectories)
        {
            if (Directory.Exists(denied))
            {
                var resolvedDenied = RealPath(denied, "live PostgreSQL socket directory");
                if (IsSameOrUnder(resolvedSocket, resolvedDenied))
                    throw new PromotionGateException("safety",
                        $"{label} resolves to a live/system PostgreSQL socket directory ({resolvedSocket}); use a private copy.");
            }
        }
        if (string.Equals(database, LiveTargetDatabase, StringComparison.OrdinalIgnoreCase))
            throw new PromotionGateException("safety",
                $"{label} database '{database}' is the live exchange target; use a private clone database for rehearsal.");
    }

    private static bool IsSameOrUnder(string path, string root) =>
        string.Equals(path, root, StringComparison.Ordinal) ||
        path.StartsWith(root.TrimEnd('/') + "/", StringComparison.Ordinal);

    private static string RealPath(string path, string label)
    {
        var ptr = realpath(path, IntPtr.Zero);
        if (ptr == IntPtr.Zero)
            throw new PromotionGateException("safety", $"{label} path cannot be resolved: {path}");
        try
        {
            var resolved = Marshal.PtrToStringUTF8(ptr);
            if (string.IsNullOrWhiteSpace(resolved))
                throw new PromotionGateException("safety", $"{label} path resolved to empty: {path}");
            return resolved;
        }
        finally
        {
            free(ptr);
        }
    }

    private const int AtFdcwd = -100;
    private const int AtSymlinkNoFollow = 0x100;
    private const uint StatxBasicStats = 0x7FF;
    private const uint StatxRequiredFields = 0x1 | 0x2 | 0x8; // TYPE | MODE | UID

    private static int StatNoFollow(string path, out Statx stat)
    {
        stat = default;
        if (!OperatingSystem.IsLinux())
            return -1;
        try
        {
            if (statx(AtFdcwd, path, AtSymlinkNoFollow, StatxBasicStats, out stat) != 0)
            {
                stat = default;
                return -1;
            }
            if ((stat.stx_mask & StatxRequiredFields) != StatxRequiredFields)
            {
                stat = default;
                return -1;
            }
            return 0;
        }
        catch
        {
            stat = default;
            return -1;
        }
    }

    // Linux struct statx has a stable, architecture-independent layout (256 bytes),
    // unlike glibc struct stat whose field order/width differs across architectures.
    [StructLayout(LayoutKind.Sequential, Size = 256)]
    private struct Statx
    {
        public uint stx_mask;
        public uint stx_blksize;
        public ulong stx_attributes;
        public uint stx_nlink;
        public uint stx_uid;
        public uint stx_gid;
        public ushort stx_mode;
        public ushort __spare0;
    }

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int statx(int dirfd, [MarshalAs(UnmanagedType.LPUTF8Str)] string pathname,
        int flags, uint mask, out Statx statxbuf);

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEuid();

    [DllImport("libc", EntryPoint = "realpath", SetLastError = true)]
    private static extern IntPtr realpath([MarshalAs(UnmanagedType.LPUTF8Str)] string path, IntPtr resolvedPath);

    [DllImport("libc", EntryPoint = "free")]
    private static extern void free(IntPtr ptr);
}
