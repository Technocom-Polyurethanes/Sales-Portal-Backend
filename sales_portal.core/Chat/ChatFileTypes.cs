using System.Globalization;
using sales_portal.domain.Enums;

namespace sales_portal.core.Chat;/// <summary>
/// Allowed chat files, validated by their magic bytes (never by the declared content type).
/// SVG is deliberately not allowed; zip-based office files are accepted only for their
/// documented extension because they share the ZIP header.
/// </summary>
public static class ChatFileTypes
{
    public const int MaxFileBytes = 10 * 1024 * 1024;
    public const int MaxThumbnailBytes = 60 * 1024;
    public const int HeaderBytes = 512;

    public readonly record struct Detected(ChatAttachmentKind Kind, string ContentType);

    private const string Docx = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    private const string Xlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private const string Pptx = "application/vnd.openxmlformats-officedocument.presentationml.presentation";

    public static Detected? Detect(ReadOnlySpan<byte> header, string fileName)
    {
        if (IsJpeg(header)) return new(ChatAttachmentKind.Image, "image/jpeg");
        if (IsPng(header)) return new(ChatAttachmentKind.Image, "image/png");
        if (IsGif(header)) return new(ChatAttachmentKind.Image, "image/gif");
        if (IsWebp(header)) return new(ChatAttachmentKind.Image, "image/webp");

        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (IsPdf(header)) return new(ChatAttachmentKind.Document, "application/pdf");

        if (IsZip(header))
        {
            return extension switch
            {
                ".docx" => new(ChatAttachmentKind.Document, Docx),
                ".xlsx" => new(ChatAttachmentKind.Document, Xlsx),
                ".pptx" => new(ChatAttachmentKind.Document, Pptx),
                ".zip" => new(ChatAttachmentKind.Document, "application/zip"),
                _ => null
            };
        }

        // Text formats have no magic bytes: the extension plus "no binary content" is the check.
        if (extension is ".csv" or ".txt" && IsText(header))
        {
            return new(ChatAttachmentKind.Document, extension == ".csv" ? "text/csv" : "text/plain");
        }

        return null;
    }

    public static Detected? DetectImage(ReadOnlySpan<byte> header)
    {
        if (IsJpeg(header)) return new(ChatAttachmentKind.Image, "image/jpeg");
        if (IsPng(header)) return new(ChatAttachmentKind.Image, "image/png");
        if (IsGif(header)) return new(ChatAttachmentKind.Image, "image/gif");
        if (IsWebp(header)) return new(ChatAttachmentKind.Image, "image/webp");
        return null;
    }

    /// <summary>Strips any path, control characters and excess length from a user supplied name.</summary>
    public static string SanitizeFileName(string fileName)
    {
        var name = (fileName ?? string.Empty).Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];
        // Control and format characters: an RLO would make "invoice<RLO>gnp.exe" look like a PDF.
        var cleaned = new string(name
            .Where(c => !char.IsControl(c) && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format)
            .ToArray()).Trim();
        if (cleaned.Length == 0) return "file";

        if (cleaned.Length > 150)
        {
            var extension = Path.GetExtension(cleaned);
            var keep = Math.Max(1, 150 - extension.Length);
            cleaned = cleaned[..Math.Min(cleaned.Length, keep)] + (extension.Length < 20 ? extension : string.Empty);
            if (cleaned.Length > 150) cleaned = cleaned[..150];
        }

        return cleaned;
    }

    private static bool IsJpeg(ReadOnlySpan<byte> header) =>
        header.Length >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF;

    private static bool IsPng(ReadOnlySpan<byte> header) =>
        header.Length >= 8 && header[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

    private static bool IsGif(ReadOnlySpan<byte> header) =>
        header.Length >= 6 &&
        (header[..6].SequenceEqual("GIF87a"u8) || header[..6].SequenceEqual("GIF89a"u8));

    private static bool IsWebp(ReadOnlySpan<byte> header) =>
        header.Length >= 12 && header[..4].SequenceEqual("RIFF"u8) && header[8..12].SequenceEqual("WEBP"u8);

    private static bool IsPdf(ReadOnlySpan<byte> header) =>
        header.Length >= 4 && header[..4].SequenceEqual("%PDF"u8);

    private static bool IsZip(ReadOnlySpan<byte> header) =>
        header.Length >= 4 && header[0] == 0x50 && header[1] == 0x4B &&
        header[2] is 0x03 or 0x05 or 0x07 && header[3] is 0x04 or 0x06 or 0x08;

    private static bool IsText(ReadOnlySpan<byte> header) => !header.Contains((byte)0);
}
