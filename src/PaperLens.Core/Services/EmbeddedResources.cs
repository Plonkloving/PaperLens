using System.Reflection;
using System.Text;

namespace PaperLens.Core.Services;

/// <summary>读取 PaperLens.Core 内嵌资源（默认模板、追问提示词、CCFA 清单与发布公钥等）。</summary>
public static class EmbeddedResources
{
    public static string? ReadText(string suffix)
    {
        var bytes = ReadBytes(suffix);
        return bytes is null ? null : Encoding.UTF8.GetString(bytes);
    }

    public static byte[]? ReadBytes(string suffix)
    {
        var asm = Assembly.GetExecutingAssembly();
        var name = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        if (name is null) return null;
        using var stream = asm.GetManifestResourceStream(name);
        if (stream is null) return null;
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    public static IReadOnlyList<string> AllNames()
        => Assembly.GetExecutingAssembly().GetManifestResourceNames();
}
