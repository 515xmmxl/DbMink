using System.Globalization;
using System.Text;
using System.Text.Json;

namespace DbMink.Services;

public static class RedisValueCodec
{
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static (string Text, bool IsBinary) DecodeText(byte[] bytes)
    {
        if (bytes is null || bytes.Length == 0) return ("", false);
        bool isBinary = bytes.Contains((byte)0);
        string text = "";
        if (!isBinary)
        {
            try { text = StrictUtf8.GetString(bytes); }
            catch (DecoderFallbackException) { isBinary = true; }
        }
        if (!isBinary) return (text, false);
        var builder = new StringBuilder(bytes.Length * 2);
        foreach (var b in bytes)
        {
            if (b is >= 0x20 and <= 0x7E) builder.Append((char)b);
            else builder.Append("\\x").Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return (builder.ToString(), true);
    }

    // 二进制行展示文本由 DecodeText 生成（\xNN 转义）；binaryEscaped=true 时按同一规则还原原始字节，避免保存时破坏二进制值
    public static byte[] EncodeText(string text, bool binaryEscaped = false)
    {
        if (string.IsNullOrEmpty(text)) return Array.Empty<byte>();
        if (!binaryEscaped) return Encoding.UTF8.GetBytes(text);
        var bytes = new List<byte>(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\\' && i + 3 < text.Length && text[i + 1] == 'x'
                && Uri.IsHexDigit(text[i + 2]) && Uri.IsHexDigit(text[i + 3]))
            {
                bytes.Add(Convert.ToByte(text.Substring(i + 2, 2), 16));
                i += 3;
            }
            else if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                bytes.AddRange(Encoding.UTF8.GetBytes(text.Substring(i, 2)));
                i++;
            }
            else bytes.AddRange(Encoding.UTF8.GetBytes(c.ToString()));
        }
        return bytes.ToArray();
    }

    public static string ToHex(byte[] bytes) => Convert.ToHexString(bytes ?? Array.Empty<byte>());

    public static byte[] FromHex(string hex)
    {
        if (hex is null) throw new ArgumentException("HEX 字符串不能为空。");
        var clean = new string(hex.Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (clean.Length % 2 != 0) throw new ArgumentException("HEX 字符串长度必须为偶数。");
        try { return Convert.FromHexString(clean); }
        catch (FormatException) { throw new ArgumentException("HEX 字符串包含无效字符。"); }
    }

    public static bool TryFormatJson(string text, out string formatted, out string? error)
    {
        try
        {
            using var doc = JsonDocument.Parse(text ?? "");
            formatted = JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            formatted = "";
            error = "当前值不是有效的 JSON";
            return false;
        }
    }
}