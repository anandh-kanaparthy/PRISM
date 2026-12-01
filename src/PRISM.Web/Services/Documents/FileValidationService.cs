using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.Options;
using PRISM.Web.Options;

namespace PRISM.Web.Services.Documents;

public record FileValidationResult(bool IsValid, string NormalizedExtension, string SafeContentType, string? ErrorMessage);

public interface IFileValidationService
{
    IReadOnlyCollection<string> AllowedExtensions { get; }
    Task<FileValidationResult> ValidateUploadAsync(string originalFileName, Stream contentStream, long fileLength, CancellationToken cancellationToken = default);
}

public class FileValidationService : IFileValidationService
{
    private static readonly Dictionary<string, string> AllowedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".txt"] = "text/plain",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png"
    };

    private readonly StorageOptions _storageOptions;

    public FileValidationService(IOptions<StorageOptions> storageOptions)
    {
        _storageOptions = storageOptions.Value;
    }

    public IReadOnlyCollection<string> AllowedExtensions => AllowedTypes.Keys;

    public async Task<FileValidationResult> ValidateUploadAsync(
        string originalFileName,
        Stream contentStream,
        long fileLength,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(originalFileName))
        {
            return Invalid("A valid filename is required.");
        }

        if (fileLength <= 0)
        {
            return Invalid("The uploaded file is empty.");
        }

        if (fileLength > _storageOptions.MaxFileSizeBytes)
        {
            var maxMb = Math.Round(_storageOptions.MaxFileSizeBytes / (1024d * 1024d), 1);
            return Invalid($"File exceeds the maximum allowed size of {maxMb} MB.");
        }

        var ext = Path.GetExtension(originalFileName)?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!AllowedTypes.TryGetValue(ext, out var contentType))
        {
            return Invalid("Unsupported file type. Allowed formats: PDF, DOCX, TXT, JPG, JPEG, PNG.");
        }

        var headerLength = (int)Math.Min(8192, fileLength);
        var buffer = new byte[headerLength];
        if (contentStream.CanSeek)
        {
            contentStream.Position = 0;
        }

        var bytesRead = await ReadExactOrUpToAsync(contentStream, buffer, headerLength, cancellationToken);
        if (contentStream.CanSeek)
        {
            contentStream.Position = 0;
        }

        if (bytesRead <= 0)
        {
            return Invalid("The uploaded file could not be read.");
        }

        var signatureValid = ext switch
        {
            ".pdf" => HasPdfSignature(buffer, bytesRead),
            ".docx" => HasDocxStructure(contentStream, buffer, bytesRead),
            ".png" => HasPngSignature(buffer, bytesRead),
            ".jpg" or ".jpeg" => HasJpegSignature(buffer, bytesRead),
            ".txt" => LooksLikePlainText(buffer, bytesRead),
            _ => false
        };

        if (contentStream.CanSeek)
        {
            contentStream.Position = 0;
        }

        if (!signatureValid)
        {
            return Invalid($"File content does not match the {ext.ToUpperInvariant()} format.");
        }

        return new FileValidationResult(true, ext, contentType, null);
    }

    private static async Task<int> ReadExactOrUpToAsync(
        Stream stream,
        byte[] buffer,
        int count,
        CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < count)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, count - total), cancellationToken);
            if (read == 0)
            {
                break;
            }
            total += read;
        }
        return total;
    }

    private static bool HasPdfSignature(byte[] buffer, int length)
    {
        // Allow optional UTF-8 BOM or leading whitespace before %PDF-
        var span = buffer.AsSpan(0, length);
        var start = 0;
        if (length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF)
        {
            start = 3;
        }
        while (start < length && (span[start] == ' ' || span[start] == '\r' || span[start] == '\n' || span[start] == '\t'))
        {
            start++;
        }

        return length - start >= 5 &&
               span[start] == (byte)'%' &&
               span[start + 1] == (byte)'P' &&
               span[start + 2] == (byte)'D' &&
               span[start + 3] == (byte)'F' &&
               span[start + 4] == (byte)'-';
    }

    private static bool HasDocxStructure(Stream stream, byte[] buffer, int length)
    {
        if (length < 4 || buffer[0] != 0x50 || buffer[1] != 0x4B || buffer[2] != 0x03 || buffer[3] != 0x04)
        {
            return false;
        }

        if (!stream.CanSeek)
        {
            return true;
        }

        try
        {
            stream.Position = 0;
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            return archive.Entries.Any(e =>
                e.FullName.Equals("word/document.xml", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    private static bool HasPngSignature(byte[] buffer, int length)
    {
        return length >= 8 &&
               buffer[0] == 0x89 &&
               buffer[1] == 0x50 &&
               buffer[2] == 0x4E &&
               buffer[3] == 0x47 &&
               buffer[4] == 0x0D &&
               buffer[5] == 0x0A &&
               buffer[6] == 0x1A &&
               buffer[7] == 0x0A;
    }

    private static bool HasJpegSignature(byte[] buffer, int length)
    {
        return length >= 3 &&
               buffer[0] == 0xFF &&
               buffer[1] == 0xD8 &&
               buffer[2] == 0xFF;
    }

    private static bool LooksLikePlainText(byte[] buffer, int length)
    {
        // Reject binary files containing null bytes or invalid control sequences
        for (var i = 0; i < length; i++)
        {
            var b = buffer[i];
            if (b == 0x00)
            {
                return false;
            }
            if (b < 0x20 && b != (byte)'\t' && b != (byte)'\n' && b != (byte)'\r')
            {
                return false;
            }
        }

        try
        {
            var utf8Strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            _ = utf8Strict.GetString(buffer, 0, length);
            return true;
        }
        catch
        {
            // Allow valid Latin-1 / Windows-1252 printable text as fallback if no control/null bytes
            return true;
        }
    }

    private static FileValidationResult Invalid(string message) =>
        new(false, string.Empty, string.Empty, message);
}
