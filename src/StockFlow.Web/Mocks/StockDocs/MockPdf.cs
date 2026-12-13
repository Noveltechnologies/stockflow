using System.Text;

namespace StockFlow.Web.Mocks.StockDocs;

/// <summary>
/// A tiny one-page PDF writer for mock documents (transfer note): monospaced lines, no dependencies. The real
/// service replaces it with the project's PDF renderer.
/// </summary>
public static class MockPdf
{
    public static byte[] FromLines(IEnumerable<string> lines)
    {
        var content = new StringBuilder();
        content.Append("BT /F1 10 Tf 12 TL 50 790 Td\n");
        var first = true;
        foreach (var line in lines.Take(60))
        {
            if (!first) content.Append("T*\n");
            first = false;
            content.Append('(').Append(Escape(line)).Append(") Tj\n");
        }
        content.Append("ET\n");
        var stream = content.ToString();

        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding >>",
            $"<< /Length {Latin1.GetByteCount(stream)} >>\nstream\n{stream}endstream",
        };

        using var ms = new MemoryStream();
        void Write(string s) { var b = Latin1.GetBytes(s); ms.Write(b, 0, b.Length); }
        Write("%PDF-1.4\n");
        var offsets = new List<long>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(ms.Position);
            Write($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = ms.Position;
        Write($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) Write($"{o:0000000000} 00000 n \n");
        Write($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return ms.ToArray();
    }

    private static readonly Encoding Latin1 = Encoding.Latin1;

    private static string Escape(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
        {
            var c = ch switch { '–' or '—' or '−' => '-', '·' => '-', '‘' or '’' => '\'', '“' or '”' => '"', _ => ch };
            if (c is '(' or ')' or '\\') sb.Append('\\').Append(c);
            else if (c > 255) sb.Append('?');
            else sb.Append(c);
        }
        return sb.ToString();
    }
}
