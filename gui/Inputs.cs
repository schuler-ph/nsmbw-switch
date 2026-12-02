using System.IO.Compression;
using System.Text;
using SkiaSharp;

namespace NsmbwBuilder;

/// <summary>What the GUI can tell about the user's disc image before the build (the build checks again).</summary>
public sealed record GameInfo(string? GameId, int? Revision, string? Error)
{
    public bool Supported => GameId == "SMNE01" && Revision == 1;

    public string Region => GameId is { Length: >= 4 } id ? id[3] switch
    {
        'E' => "USA",
        'P' => "Europe",
        'J' => "Japan",
        'K' => "Korea",
        'W' => "Taiwan",
        _ => "?",
    } : "?";

    /// <summary>The disc header's ID and revision from an .iso, .wbfs, .rvz, .wia or an extracted folder.</summary>
    public static GameInfo Read(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                foreach (var root in new[] { path, Path.Combine(path, "DATA") })
                {
                    var boot = Path.Combine(root, "sys", "boot.bin");
                    if (File.Exists(boot) && Directory.Exists(Path.Combine(root, "files")))
                    {
                        return FromHeader(File.ReadAllBytes(boot).AsSpan(0, 8).ToArray());
                    }
                }
                return new GameInfo(null, null, "folder");
            }
            using var f = File.OpenRead(path);
            var head = new byte[0x400];
            var n = f.Read(head, 0, head.Length);
            if (n < 0x100) return new GameInfo(null, null, "short");
            var magic = Encoding.ASCII.GetString(head, 0, 4);
            if (magic is "RVZ\u0001" or "WIA\u0001")
            {
                // wia_file_head_t (0x48 bytes), then wia_disc_t: four u32 fields, then the disc header.
                return FromHeader(head.AsSpan(0x58, 8).ToArray());
            }
            if (magic == "WBFS")
            {
                // The disc header sits at the start of the second HD sector (its size is 2^head[8]).
                var sector = 1 << head[8];
                if (sector + 8 > n)
                {
                    f.Seek(sector, SeekOrigin.Begin);
                    var h = new byte[8];
                    f.ReadExactly(h);
                    return FromHeader(h);
                }
                return FromHeader(head.AsSpan(sector, 8).ToArray());
            }
            // .iso: the disc header is at offset 0; a Wii disc has its magic at 0x18.
            if (head[0x18] == 0x5D && head[0x19] == 0x1C && head[0x1A] == 0x9E && head[0x1B] == 0xA3)
            {
                return FromHeader(head.AsSpan(0, 8).ToArray());
            }
            return new GameInfo(null, null, "unknown");
        }
        catch (Exception e)
        {
            return new GameInfo(null, null, e.Message);
        }
    }

    private static GameInfo FromHeader(byte[] h)
    {
        var id = Encoding.ASCII.GetString(h, 0, 6);
        return id.All(c => char.IsAsciiLetterOrDigit(c)) ? new GameInfo(id, h[7], null) : new GameInfo(null, null, "unknown");
    }
}

/// <summary>Whether a zip (or its unpacked folder) is the Newer Team's Riivolution release 1.30.</summary>
public static class NewerZip
{
    private const long DlCodeUs1Size = 463252;  // NewerRes/DLCodeUS_1.bin in v1.30

    public static bool IsNewer130(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                var xml = Directory.EnumerateFiles(path, "NewerSMBW.xml", SearchOption.AllDirectories).FirstOrDefault();
                var dl = Directory.EnumerateFiles(path, "DLCodeUS_1.bin", SearchOption.AllDirectories).FirstOrDefault();
                return xml != null && dl != null && new FileInfo(dl).Length == DlCodeUs1Size;
            }
            using var zip = ZipFile.OpenRead(path);
            var hasXml = zip.Entries.Any(e => e.FullName.EndsWith("riivolution/NewerSMBW.xml", StringComparison.OrdinalIgnoreCase));
            var code = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith("NewerRes/DLCodeUS_1.bin", StringComparison.OrdinalIgnoreCase));
            return hasXml && code?.Length == DlCodeUs1Size;
        }
        catch (Exception)
        {
            return false;
        }
    }
}

/// <summary>Any picture as the 256×256 JPEG the homebrew menu shows: cut to a centred square, scaled, quality 95.</summary>
public static class IconTool
{
    public static string? MakeIcon(string source, string name)
    {
        using var input = SKBitmap.Decode(source);
        if (input == null) return null;
        var side = Math.Min(input.Width, input.Height);
        var crop = new SKRectI((input.Width - side) / 2, (input.Height - side) / 2,
            (input.Width - side) / 2 + side, (input.Height - side) / 2 + side);
        using var square = new SKBitmap(side, side);
        input.ExtractSubset(square, crop);
        using var scaled = square.Resize(new SKImageInfo(256, 256), SKFilterQuality.High);
        using var image = SKImage.FromBitmap(scaled);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 95);
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NsmbwSwitchBuilder", "icons");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"{name}-{DateTime.Now:yyyyMMddHHmmss}.jpg");
        using (var s = File.Create(file)) data.SaveTo(s);
        return file;
    }
}
