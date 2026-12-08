using System.IO.Compression;
using System.Net;
using System.Text;
using System.Xml.Linq;

namespace IPPingMonitor.Core;

public sealed record IpImportResult(IReadOnlyList<DeviceConfig> Devices, int InvalidCount, int DuplicateCount);

public static class IpFileImporter
{
    public static IpImportResult Import(string path, IEnumerable<string> existingAddresses)
    {
        var addresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var address in existingAddresses)
            if (IPAddress.TryParse(address, out var ip)) addresses.Add(ip.ToString());

        var devices = new List<DeviceConfig>();
        var invalid = 0;
        var duplicates = 0;
        var lines = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".txt" or ".csv" => File.ReadLines(path),
            ".docx" => ReadWordLines(path),
            _ => throw new NotSupportedException("Choose a .txt, .csv, or .docx file.")
        };

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var fields = SplitFields(line.Trim());
            if (IsHeader(fields)) continue;
            if (fields.Count is < 1 or > 2)
            {
                invalid++;
                continue;
            }

            IPAddress? ip = null;
            string name;
            if (fields.Count == 1)
            {
                if (IPAddress.TryParse(fields[0], out ip)) name = ip.ToString();
                else { invalid++; continue; }
            }
            else if (IPAddress.TryParse(fields[0], out ip))
                name = fields[1];
            else if (IPAddress.TryParse(fields[1], out ip))
                name = fields[0];
            else { invalid++; continue; }

            if (string.IsNullOrWhiteSpace(name)) name = ip.ToString();
            var address = ip.ToString();
            if (!addresses.Add(address)) { duplicates++; continue; }
            devices.Add(new DeviceConfig { Name = name.Trim(), Address = address });
        }

        return new IpImportResult(devices, invalid, duplicates);
    }

    private static IReadOnlyList<string> SplitFields(string line)
    {
        var separator = line.Contains('\t') ? '\t' : line.Contains(';') ? ';' : ',';
        var fields = new List<string>();
        var value = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch == '"')
            {
                if (quoted && i + 1 < line.Length && line[i + 1] == '"') { value.Append('"'); i++; }
                else quoted = !quoted;
            }
            else if (ch == separator && !quoted)
            {
                fields.Add(value.ToString().Trim());
                value.Clear();
            }
            else value.Append(ch);
        }
        fields.Add(value.ToString().Trim());
        return quoted ? [] : fields;
    }

    private static bool IsHeader(IReadOnlyList<string> fields)
    {
        if (fields.Count != 2) return false;
        static bool IsName(string value) => value.Equals("name", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("device name", StringComparison.OrdinalIgnoreCase);
        static bool IsAddress(string value) => value.Equals("ip", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("ip address", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("address", StringComparison.OrdinalIgnoreCase);
        return IsName(fields[0]) && IsAddress(fields[1]) || IsAddress(fields[0]) && IsName(fields[1]);
    }

    private static IEnumerable<string> ReadWordLines(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var entry = archive.GetEntry("word/document.xml") ??
            throw new InvalidDataException("This Word document has no document content.");
        using var stream = entry.Open();
        var xml = XDocument.Load(stream);
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var body = xml.Descendants(w + "body").FirstOrDefault() ??
            throw new InvalidDataException("This Word document has no document body.");
        static string Paragraph(XElement element, XNamespace ns) =>
            string.Concat(element.Descendants(ns + "t").Select(text => text.Value));

        foreach (var element in body.Elements())
        {
            if (element.Name == w + "p") yield return Paragraph(element, w);
            else if (element.Name == w + "tbl")
                foreach (var row in element.Elements(w + "tr"))
                    yield return string.Join('\t', row.Elements(w + "tc")
                        .Select(cell => string.Join(" ", cell.Descendants(w + "p")
                            .Select(p => Paragraph(p, w)))));
        }
    }
}
