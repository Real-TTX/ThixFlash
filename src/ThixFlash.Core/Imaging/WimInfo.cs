using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Xml.Linq;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Imaging;

/// <summary>
/// What a Windows image (install.wim, install.esd) holds, from its header and XML description (stored uncompressed in the file): the
/// editions with index, name and size, and the build of Windows (22000 and later: Windows 11).
/// </summary>
internal static class WimInfo
{
    private static ReadOnlySpan<byte> Magic => "MSWIM\0\0\0"u8;

    /// <summary>The editions and the build (0: not read). Empty when the stream is no WIM.</summary>
    public static (List<WindowsEdition> Editions, int Build) Read(Stream wim)
    {
        var header = PartitionReader.ReadAt(wim, 0, 208);
        if (header.Length < 208 || !header.AsSpan(0, 8).SequenceEqual(Magic))
        {
            return ([], 0);
        }

        // rhXmlData: 7 bytes size, 1 byte flags, 8 bytes offset, 8 bytes original size (offset 72 of the header)
        var size = (long)(BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(72)) & 0x00FF_FFFF_FFFF_FFFF);
        var offset = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(80));
        if (size is <= 2 or > 16 * 1024 * 1024 || offset <= 0)
        {
            return ([], 0);
        }

        var xmlBytes = PartitionReader.ReadAt(wim, offset, (int)size);
        return Parse(Encoding.Unicode.GetString(xmlBytes).TrimStart('﻿'));
    }

    internal static (List<WindowsEdition> Editions, int Build) Parse(string xml)
    {
        XDocument document;
        try
        {
            document = XDocument.Parse(xml);
        }
        catch (System.Xml.XmlException)
        {
            return ([], 0);
        }

        var editions = new List<WindowsEdition>();
        var build = 0;
        foreach (var image in document.Root?.Elements("IMAGE") ?? [])
        {
            var index = int.TryParse((string?)image.Attribute("INDEX"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : editions.Count + 1;
            var name = (string?)image.Element("DISPLAYNAME") ?? (string?)image.Element("NAME") ?? $"Edition {index}";
            var description = (string?)image.Element("DISPLAYDESCRIPTION") ?? (string?)image.Element("DESCRIPTION") ?? "";
            var bytes = long.TryParse((string?)image.Element("TOTALBYTES"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var total) ? total : 0;
            if (int.TryParse((string?)image.Element("WINDOWS")?.Element("VERSION")?.Element("BUILD"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var imageBuild))
            {
                build = Math.Max(build, imageBuild);
            }

            editions.Add(new WindowsEdition(index, name, description, bytes));
        }

        return (editions, build);
    }
}
