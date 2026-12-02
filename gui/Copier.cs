using MediaDevices;

namespace NsmbwBuilder;

/// <summary>
/// Puts a build on the SD card: straight onto a mounted card, or over USB to DBI's MTP responder (Windows).
/// Only the files a build makes are written, from a fixed list; nothing is ever deleted, so saves
/// (Saves/, NAND/, NewerWiiSaveData/), settings and caches stay. Files are written under a temporary
/// name and swapped in, so an interrupted copy never leaves half a program.
/// </summary>
public static class Copier
{
    /// <summary>What a build may replace on the card, under switch/ (a trailing / is a whole folder).</summary>
    public static readonly string[] Replaceable =
    [
        "nsmbw/nsmbw.nro", "nsmbw/dsp_coef.bin", "nsmbw/initial_pipeline_cache.db", "nsmbw/wii_bootstrap/",
        "nsmbw/game/", "nsmbw/game-newer/", "newer/newer.nro",
    ];

    // Game files from the same disc and zip keep their size; everything else is always written.
    private static bool SkipIfSameSize(string rel) => rel.StartsWith("nsmbw/game/") || rel.StartsWith("nsmbw/game-newer/");

    public sealed record Item(string Rel, string Source, long Size);

    /// <summary>The files of a build's output folder (its switch/ folder) that go onto the card.</summary>
    public static List<Item> Plan(string outDir)
    {
        var root = Path.Combine(outDir, "switch");
        var items = new List<Item>();
        if (!Directory.Exists(root)) return items;
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (Replaceable.Any(r => r.EndsWith('/') ? rel.StartsWith(r) : rel == r))
                items.Add(new Item(rel, file, new FileInfo(file).Length));
        }
        return items;
    }

    public interface ITarget
    {
        string Name { get; }
        long? FreeBytes { get; }
        /// <summary>Size of switch/rel on the card, null if it is not there.</summary>
        long? SizeOf(string rel);
        void Write(string rel, string source);
    }

    public sealed record Progress(int Done, int Total, long Bytes, long TotalBytes, string Current);

    public sealed record Result(int Copied, int Skipped, long Bytes);

    public static Result Run(List<Item> plan, ITarget target, Action<Progress> progress, CancellationToken ct)
    {
        var todo = plan.Where(i => !SkipIfSameSize(i.Rel) || target.SizeOf(i.Rel) != i.Size).ToList();
        var need = todo.Sum(i => i.Size);
        if (target.FreeBytes is { } free && free < need + 64L * 1024 * 1024)
            throw new IOException(L.T("copy_space", Gb(need), Gb(free)));
        long bytes = 0;
        for (var n = 0; n < todo.Count; n++)
        {
            ct.ThrowIfCancellationRequested();
            var item = todo[n];
            progress(new Progress(n, todo.Count, bytes, need, item.Rel));
            target.Write(item.Rel, item.Source);
            if (target.SizeOf(item.Rel) != item.Size)
                throw new IOException(L.T("copy_verify", item.Rel));
            bytes += item.Size;
        }
        progress(new Progress(todo.Count, todo.Count, need, need, ""));
        return new Result(todo.Count, plan.Count - todo.Count, need);
    }

    public static string Gb(long bytes) => (bytes / (1024.0 * 1024 * 1024)).ToString("0.0");

    // ------------------------------------------------------------------ SD card in this computer

    /// <summary>A mounted volume that looks like a modded Switch's SD card (it has atmosphere/).</summary>
    public sealed class SdCard(string root, string label) : ITarget
    {
        public string Root { get; } = root;
        public string Name { get; } = label;

        public long? FreeBytes
        {
            get
            {
                try { return new DriveInfo(Root).AvailableFreeSpace; }
                catch (Exception) { return null; }
            }
        }

        private string PathOf(string rel) => Path.Combine(Root, "switch", rel.Replace('/', Path.DirectorySeparatorChar));

        public long? SizeOf(string rel)
        {
            var f = new FileInfo(PathOf(rel));
            return f.Exists ? f.Length : null;
        }

        public void Write(string rel, string source)
        {
            var dest = PathOf(rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            var part = dest + ".part";
            File.Copy(source, part, true);
            File.Move(part, dest, true);
        }

        public static List<SdCard> Find()
        {
            var roots = new List<string>();
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    roots.AddRange(DriveInfo.GetDrives()
                        .Where(d => d.IsReady && d.DriveType is DriveType.Removable or DriveType.Fixed && d.Name != Path.GetPathRoot(Environment.SystemDirectory))
                        .Select(d => d.RootDirectory.FullName));
                }
                else
                {
                    var user = Environment.UserName;
                    foreach (var dir in new[] { "/Volumes", $"/media/{user}", $"/run/media/{user}", "/media", "/mnt" })
                        if (Directory.Exists(dir)) roots.AddRange(Directory.EnumerateDirectories(dir));
                }
            }
            catch (Exception)
            {
            }
            var cards = new List<SdCard>();
            foreach (var r in roots.Distinct())
            {
                try
                {
                    if (!Directory.Exists(Path.Combine(r, "atmosphere"))) continue;
                    var label = OperatingSystem.IsWindows() ? r.TrimEnd('\\') : Path.GetFileName(r.TrimEnd('/'));
                    try { if (OperatingSystem.IsWindows() && new DriveInfo(r).VolumeLabel is { Length: > 0 } v) label = $"{v} ({label})"; }
                    catch (Exception) { }
                    cards.Add(new SdCard(r, label));
                }
                catch (Exception)
                {
                }
            }
            return cards;
        }
    }

    // ------------------------------------------------------------------ the Switch over USB (MTP, DBI)

    /// <summary>DBI's MTP responder ("Run MTP responder"), through Windows Portable Devices.</summary>
    public sealed class Mtp : ITarget, IDisposable
    {
        private readonly MediaDevice _device;
        private readonly string _base;  // e.g. \SD Card\switch

        private Mtp(MediaDevice device, string storage, string? testFolder)
        {
            _device = device;
            _base = testFolder == null ? $@"\{storage}\switch" : $@"\{storage}\{testFolder}\switch";
            Name = device.FriendlyName is { Length: > 0 } n ? n : "Nintendo Switch";
        }

        public string Name { get; }

        public long? FreeBytes
        {
            get
            {
                try
                {
                    var storage = _base.Split('\\', StringSplitOptions.RemoveEmptyEntries)[0];
                    var drive = _device.GetDrives()?.FirstOrDefault(d => d.Name.Trim('\\') == storage || d.RootDirectory.Name == storage);
                    return drive?.AvailableFreeSpace is { } f and > 0 ? f : null;
                }
                catch (Exception)
                {
                    return null;
                }
            }
        }

        private string PathOf(string rel) => _base + "\\" + rel.Replace('/', '\\');

        // Every MTP call is a round trip to the Switch, so each folder is listed once (file name -> size;
        // null: the folder isn't there) instead of asking per file.
        //
        // DBI deletes files, but until the Switch reconnects its listing keeps them under their old name
        // and size. So nothing here trusts a name that may have existed before: a file is uploaded under a
        // name of its own, checked there, and only then renamed. A name listed twice counts as unknown.
        private readonly Dictionary<string, Dictionary<string, long>?> _dirs = new(StringComparer.OrdinalIgnoreCase);

        private Dictionary<string, long>? Listing(string dir)
        {
            if (_dirs.TryGetValue(dir, out var known)) return known;
            Dictionary<string, long>? files = null;
            try
            {
                if (_device.DirectoryExists(dir))
                {
                    files = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                    foreach (var f in _device.GetDirectoryInfo(dir).EnumerateFiles())
                    {
                        if (f.Name.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
                        {
                            // Left over from a copy that was cut off.
                            try { _device.DeleteFile(dir + "\\" + f.Name); } catch (Exception) { }
                            continue;
                        }
                        files[f.Name] = files.ContainsKey(f.Name) ? -1 : (long)f.Length;
                    }
                }
            }
            catch (Exception)
            {
            }
            return _dirs[dir] = files;
        }

        private static (string Dir, string Name) Split(string path)
        {
            var i = path.LastIndexOf('\\');
            return (path[..i], path[(i + 1)..]);
        }

        public long? SizeOf(string rel)
        {
            var (dir, name) = Split(PathOf(rel));
            return Listing(dir) is { } files && files.TryGetValue(name, out var size) ? size : null;
        }

        private void MakeDir(string dir)
        {
            if (Listing(dir) != null) return;
            var (parent, _) = Split(dir);
            if (parent.Count(c => c == '\\') > 1) MakeDir(parent);
            _device.CreateDirectory(dir);
            _dirs[dir] = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        }

        public void Write(string rel, string source)
        {
            var dest = PathOf(rel);
            var (dir, name) = Split(dest);
            MakeDir(dir);
            var files = _dirs[dir]!;
            var existed = files.Remove(name);
            // A name that never existed, so the size read back is the new file's and nothing else's.
            var part = $"{dest}.{Guid.NewGuid():N}.part";
            using (var s = File.OpenRead(source)) _device.UploadFile(s, part);
            var size = (long)_device.GetFileInfo(part).Length;
            if (size != new FileInfo(source).Length)
            {
                try { _device.DeleteFile(part); } catch (Exception) { }
                throw new IOException(L.T("copy_verify", rel));
            }
            // Swapped in whole: an interrupted copy never leaves half a program or game file under its name.
            if (existed)
            {
                try { _device.DeleteFile(dest); } catch (Exception) { }
            }
            _device.Rename(part, name);
            files[name] = size;
        }

        /// <summary>Whether the Switch is still connected (it may have been unplugged or DBI closed).</summary>
        public bool StillThere()
        {
            try { return MediaDevice.GetDevices().Any(d => d.DeviceId == _device.DeviceId) && _device.DirectoryExists(_base[.._base.IndexOf('\\', 1)]); }
            catch (Exception) { return false; }
        }

        public void Dispose()
        {
            try { _device.Disconnect(); } catch (Exception) { }
            _device.Dispose();
        }

        /// <summary>The first Switch whose MTP responder shows an SD card. testFolder: write under it (tests).</summary>
        public static Mtp? Find(string? testFolder = null)
        {
            LastError = null;
            if (!OperatingSystem.IsWindows()) return null;
            IEnumerable<MediaDevice> devices;
            try { devices = MediaDevice.GetDevices().ToList(); }
            catch (Exception ex) { LastError = ex.ToString(); return null; }
            foreach (var d in devices)
            {
                try
                {
                    // Description and Manufacturer are only readable once connected.
                    d.Connect();
                    var name = $"{Safe(() => d.FriendlyName)} {Safe(() => d.Description)} {Safe(() => d.Manufacturer)} {Safe(() => d.Model)}";
                    if (!name.Contains("Switch", StringComparison.OrdinalIgnoreCase) && !name.Contains("DBI", StringComparison.OrdinalIgnoreCase)
                        && !name.Contains("Nintendo", StringComparison.OrdinalIgnoreCase))
                    {
                        d.Disconnect();
                        continue;
                    }
                    var storage = d.GetDirectories(@"\").Select(p => p.Trim('\\')).FirstOrDefault(p => p.StartsWith("SD Card", StringComparison.OrdinalIgnoreCase));
                    if (storage != null) return new Mtp(d, storage, testFolder);
                    LastError = $"{name.Trim()}: no SD Card storage";
                    d.Disconnect();
                }
                catch (Exception ex)
                {
                    LastError = ex.ToString();
                    try { d.Disconnect(); } catch (Exception) { }
                }
            }
            return null;
        }

        /// <summary>Why the last Find came back empty, if it hit an error (for the log).</summary>
        public static string? LastError { get; private set; }

        private static string Safe(Func<string> get)
        {
            try { return get() ?? ""; }
            catch (Exception) { return ""; }
        }
    }
}
