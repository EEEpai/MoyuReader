using System.IO;
using System.Text;

namespace MoyuReader.Core;

/// <summary>
/// 文本加载器：BOM 检测 → UTF-8 严格解码 → 失败回退 GB18030。
/// </summary>
public static class TextLoader
{
    static TextLoader()
    {
        // net6 默认不带 GB18030，需要注册 CodePages 提供器
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static string Load(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        Encoding enc = DetectEncoding(bytes, out int bomLen);
        return enc.GetString(bytes, bomLen, bytes.Length - bomLen);
    }

    private static Encoding DetectEncoding(byte[] b, out int bomLen)
    {
        bomLen = 0;
        if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF)
        {
            bomLen = 3;
            return Encoding.UTF8;
        }
        if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE)
        {
            bomLen = 2;
            return Encoding.Unicode; // UTF-16 LE
        }
        if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF)
        {
            bomLen = 2;
            return Encoding.BigEndianUnicode;
        }

        // 无 BOM：先严格 UTF-8 尝试，失败回退 GB18030
        try
        {
            var strictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
            strictUtf8.GetCharCount(b);
            return strictUtf8;
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding("GB18030");
        }
    }
}
