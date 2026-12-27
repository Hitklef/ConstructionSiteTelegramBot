using System.Buffers.Binary;
using System.IO.Compression;
using System.Xml.Linq;
using IBK.Bots.Core.Resilience;
using IBK.Bots.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace IBK.Bots.Security.Tests.Resilience;

/// <summary>
/// The ImageMagick resource policy the image ships (plan/11 §4, plan/24 §4, SECURITY §4): what the file says, that the
/// Dockerfile installs it, and — where ImageMagick is on the machine — that ImageMagick under it still does what the
/// pipeline asks (read a photo, measure it, write a PNG) and refuses what nobody asked for: a PostScript payload, a
/// picture wider than the cap, a delegate. The functional half says so and asserts nothing when the tool is missing.
/// </summary>
public sealed class ImageMagickPolicyTests(ITestOutputHelper output)
{
    private static readonly string PolicyPath = Path.Combine(RepositoryRoot.Find(), "deploy", "imagemagick-policy.xml");

    [Fact]
    public void ThePolicyCapsResourcesAndAllowsOnlyPhotoFormats()
    {
        XDocument policy = XDocument.Load(PolicyPath);
        List<XElement> entries = [.. policy.Root!.Elements("policy")];

        static XElement? Find(IEnumerable<XElement> entries, string domain, string? name = null, string? pattern = null) =>
            entries.FirstOrDefault(entry =>
                (string?)entry.Attribute("domain") == domain
                && (name is null || (string?)entry.Attribute("name") == name)
                && (pattern is null || (string?)entry.Attribute("pattern") == pattern));

        Assert.Equal("512MiB", (string?)Find(entries, "resource", "memory")?.Attribute("value"));
        Assert.Equal("1GiB", (string?)Find(entries, "resource", "map")?.Attribute("value"));
        Assert.Equal("1GiB", (string?)Find(entries, "resource", "disk")?.Attribute("value"));
        Assert.Equal("64MP", (string?)Find(entries, "resource", "area")?.Attribute("value"));
        Assert.Equal("16KP", (string?)Find(entries, "resource", "width")?.Attribute("value"));
        Assert.Equal("16KP", (string?)Find(entries, "resource", "height")?.Attribute("value"));
        Assert.Equal("1", (string?)Find(entries, "resource", "thread")?.Attribute("value"));
        Assert.Equal("120", (string?)Find(entries, "resource", "time")?.Attribute("value"));

        Assert.Equal("none", (string?)Find(entries, "delegate", pattern: "*")?.Attribute("rights"));
        Assert.Equal("none", (string?)Find(entries, "filter", pattern: "*")?.Attribute("rights"));
        Assert.Equal("none", (string?)Find(entries, "path", pattern: "@*")?.Attribute("rights"));
        Assert.Equal("none", (string?)Find(entries, "coder", pattern: "*")?.Attribute("rights"));
        string allowed = (string?)Find(entries, "coder", pattern: "{JPEG,JPG,PNG,WEBP,HEIC,TIFF,BMP,GIF}")?.Attribute("rights") ?? string.Empty;
        Assert.Equal("read|write", allowed);
        Assert.Equal("write", (string?)Find(entries, "coder", pattern: "{INFO,NULL}")?.Attribute("rights"));

        string dockerfile = File.ReadAllText(Path.Combine(RepositoryRoot.Find(), "Dockerfile"));
        Assert.Contains("COPY deploy/imagemagick-policy.xml /etc/ImageMagick-6/policy.xml", dockerfile, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ImageMagickUnderThePolicyReadsPhotosAndRefusesTheRestAsync()
    {
        ProcessRunner runner = new(NullLogger<ProcessRunner>.Instance);
        if (!(await runner.RunAsync(new ProcessRequest("convert", ["-version"], TimeSpan.FromSeconds(20)), CancellationToken.None)).Succeeded)
        {
            output.WriteLine("ImageMagick is not installed here; the policy check did not run.");
            return;
        }

        string directory = Path.Combine(Path.GetTempPath(), "ibk-security-tests", Guid.NewGuid().ToString("N"));
        string policyDirectory = Path.Combine(directory, "policy");
        Directory.CreateDirectory(policyDirectory);
        File.Copy(PolicyPath, Path.Combine(policyDirectory, "policy.xml"));
        string photo = Path.Combine(directory, "photo.png");
        await File.WriteAllBytesAsync(photo, Png(64, 48));
        // The policy is read from here first; ImageMagick applies every policy file it finds, so the machine's own only adds to it.
        Dictionary<string, string> environment = new(StringComparer.Ordinal) { ["MAGICK_CONFIGURE_PATH"] = policyDirectory };

        async Task<ProcessResult> ConvertAsync(params string[] arguments) =>
            await runner.RunAsync(new ProcessRequest("convert", arguments, TimeSpan.FromSeconds(60), Environment: environment), CancellationToken.None);

        try
        {
            // What the pipeline does: measure, prepare, write a PNG and a JPEG.
            ProcessResult measured = await ConvertAsync(photo + "[0]", "-ping", "-format", "%w %h", "info:");
            Assert.True(measured.Succeeded, measured.StandardError);
            Assert.Equal("64 48", measured.StandardOutput.Trim());
            ProcessResult prepared = await ConvertAsync(photo, "-colorspace", "Gray", "-resize", "200%", Path.Combine(directory, "prepared.png"));
            Assert.True(prepared.Succeeded, prepared.StandardError);
            ProcessResult jpeg = await ConvertAsync(photo, Path.Combine(directory, "copy.jpg"));
            Assert.True(jpeg.Succeeded, jpeg.StandardError);

            // What nobody asked for: a PostScript payload, a picture past the cap, a shell delegate.
            ProcessResult postscript = await ConvertAsync(photo, Path.Combine(directory, "payload.ps"));
            Assert.False(postscript.Succeeded);
            Assert.Contains("not allowed by the security policy", postscript.StandardError, StringComparison.OrdinalIgnoreCase);
            ProcessResult oversize = await ConvertAsync(photo, "-resize", "20000x20000!", Path.Combine(directory, "huge.png"));
            Assert.False(oversize.Succeeded);
            ProcessResult delegated = await ConvertAsync(photo, Path.Combine(directory, "page.pdf"));
            Assert.False(delegated.Succeeded);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>A grayscale PNG of one flat shade, built by hand so that the test does not need a tool to make its own input.</summary>
    private static byte[] Png(int width, int height)
    {
        byte[] raw = new byte[(width + 1) * height];
        for (int row = 0; row < height; row++)
        {
            raw[row * (width + 1)] = 0; // filter: none
            Array.Fill(raw, (byte)0xC0, row * (width + 1) + 1, width);
        }

        using MemoryStream compressed = new();
        using (ZLibStream zlib = new(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(raw);
        }

        byte[] header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4, 4), height);
        header[8] = 8; // bit depth
        header[9] = 0; // grayscale
        header[10] = 0; // deflate
        header[11] = 0; // adaptive filtering
        header[12] = 0; // no interlace

        using MemoryStream png = new();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk(png, "IHDR", header);
        Chunk(png, "IDAT", compressed.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void Chunk(Stream png, string type, byte[] data)
    {
        byte[] length = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        byte[] typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        byte[] crc = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32([.. typeBytes, .. data]));
        png.Write(length);
        png.Write(typeBytes);
        png.Write(data);
        png.Write(crc);
    }

    private static uint Crc32(byte[] bytes)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte value in bytes)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) == 1 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
            }
        }

        return ~crc;
    }
}
