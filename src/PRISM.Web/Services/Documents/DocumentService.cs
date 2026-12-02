using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PRISM.Web.Data;
using PRISM.Web.Models;
using PRISM.Web.Options;
using PRISM.Web.Services.Extraction;

namespace PRISM.Web.Services.Documents;

public record UploadDocumentResult(bool Success, Document? Document, string Message);

public interface IDocumentService
{
    Task<UploadDocumentResult> UploadAndProcessAsync(
        string originalFileName,
        Stream fileStream,
        long fileLength,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DocumentSummaryDto>> GetAllSummariesAsync(CancellationToken cancellationToken = default);
    Task<DocumentDetailDto?> GetDetailAsync(int documentId, CancellationToken cancellationToken = default);
    Task<DashboardStatsDto> GetDashboardStatsAsync(CancellationToken cancellationToken = default);
    Task<(Stream Stream, string ContentType, string DownloadName)?> OpenImagePreviewAsync(int documentId, CancellationToken cancellationToken = default);
    Task<UploadDocumentResult> ReindexAsync(int documentId, CancellationToken cancellationToken = default);
    Task<bool> DeleteAsync(int documentId, CancellationToken cancellationToken = default);
    bool IsImageExtension(string extension);
}

public record DocumentSummaryDto(
    int Id,
    string OriginalFileName,
    string FileExtension,
    long FileSize,
    ProcessingStatus ProcessingStatus,
    string ProcessingMessage,
    int? PageCount,
    int ChunkCount,
    DateTime UploadedAt);

public record DocumentChunkDto(int Id, int ChunkIndex, int? PageNumber, int WordCount, string Content);

public record DocumentDetailDto(
    int Id,
    string OriginalFileName,
    string FileExtension,
    string ContentType,
    long FileSize,
    ProcessingStatus ProcessingStatus,
    string ProcessingMessage,
    int? PageCount,
    string ExtractedText,
    DateTime UploadedAt,
    bool IsImage,
    IReadOnlyList<DocumentChunkDto> Chunks);

public record DashboardStatsDto(
    int TotalDocuments,
    int ProcessedDocuments,
    int FailedDocuments,
    int TextUnavailableDocuments,
    int TotalChunks,
    long TotalStorageBytes,
    IReadOnlyList<DocumentSummaryDto> RecentDocuments);

public class DocumentService : IDocumentService
{
    private readonly PrismDbContext _db;
    private readonly IFileValidationService _validationService;
    private readonly IPdfTextExtractor _pdfExtractor;
    private readonly IDocxTextExtractor _docxExtractor;
    private readonly IPlainTextExtractor _plainTextExtractor;
    private readonly IOcrService _ocrService;
    private readonly ITextChunker _textChunker;
    private readonly string _uploadRootPath;

    public DocumentService(
        PrismDbContext db,
        IFileValidationService validationService,
        IPdfTextExtractor pdfExtractor,
        IDocxTextExtractor docxExtractor,
        IPlainTextExtractor plainTextExtractor,
        IOcrService ocrService,
        ITextChunker textChunker,
        IOptions<StorageOptions> storageOptions,
        IWebHostEnvironment environment)
    {
        _db = db;
        _validationService = validationService;
        _pdfExtractor = pdfExtractor;
        _docxExtractor = docxExtractor;
        _plainTextExtractor = plainTextExtractor;
        _ocrService = ocrService;
        _textChunker = textChunker;

        var configuredPath = storageOptions.Value.UploadDirectory;
        var root = Path.IsPathRooted(configuredPath)
            ? configuredPath
            : Path.Combine(environment.ContentRootPath, configuredPath);
        _uploadRootPath = Path.GetFullPath(root);
        Directory.CreateDirectory(_uploadRootPath);
    }

    public async Task<UploadDocumentResult> UploadAndProcessAsync(
        string originalFileName,
        Stream fileStream,
        long fileLength,
        CancellationToken cancellationToken = default)
    {
        var safeDisplayName = Path.GetFileName(originalFileName)?.Trim() ?? string.Empty;
        if (safeDisplayName.Length > 250)
        {
            safeDisplayName = safeDisplayName[..250];
        }

        // Copy to a seekable memory/temp stream if needed so signature checks and saving share the exact bytes
        using var bufferedStream = new MemoryStream();
        await fileStream.CopyToAsync(bufferedStream, cancellationToken);
        bufferedStream.Position = 0;

        var validation = await _validationService.ValidateUploadAsync(
            safeDisplayName,
            bufferedStream,
            bufferedStream.Length,
            cancellationToken);

        if (!validation.IsValid)
        {
            return new UploadDocumentResult(false, null, validation.ErrorMessage ?? "Invalid file upload.");
        }

        var storedFileName = $"{Guid.NewGuid():N}{validation.NormalizedExtension}";
        var fullStoragePath = ResolveSafeStoragePath(storedFileName);

        await using (var targetStream = new FileStream(
            fullStoragePath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            useAsync: true))
        {
            bufferedStream.Position = 0;
            await bufferedStream.CopyToAsync(targetStream, cancellationToken);
        }

        var extraction = validation.NormalizedExtension switch
        {
            ".pdf" => await _pdfExtractor.ExtractAsync(fullStoragePath, cancellationToken),
            ".docx" => await _docxExtractor.ExtractAsync(fullStoragePath, cancellationToken),
            ".txt" => await _plainTextExtractor.ExtractAsync(fullStoragePath, cancellationToken),
            ".jpg" or ".jpeg" or ".png" => await _ocrService.ExtractTextFromImageAsync(fullStoragePath, cancellationToken),
            _ => ExtractionResult.Failed("Unsupported file format.")
        };

        var document = new Document
        {
            OriginalFileName = safeDisplayName,
            StoredFileName = storedFileName,
            FileExtension = validation.NormalizedExtension,
            ContentType = validation.SafeContentType,
            FileSize = bufferedStream.Length,
            StoragePath = storedFileName, // Store relative safe filename only
            ExtractedText = extraction.ExtractedText,
            PageCount = extraction.PageCount,
            UploadedAt = DateTime.UtcNow
        };

        if (extraction.Success)
        {
            var chunks = _textChunker.ChunkPages(extraction.Pages);
            if (chunks.Count == 0)
            {
                document.ProcessingStatus = ProcessingStatus.Failed;
                document.ProcessingMessage = "No indexable text passages could be generated from this file.";
            }
            else
            {
                document.ProcessingStatus = ProcessingStatus.Processed;
                document.ProcessingMessage = $"{extraction.Message} Indexed {chunks.Count} passage(s).";
                foreach (var chunk in chunks)
                {
                    document.Chunks.Add(new DocumentChunk
                    {
                        Content = chunk.Content,
                        ChunkIndex = chunk.ChunkIndex,
                        PageNumber = chunk.PageNumber,
                        WordCount = chunk.WordCount,
                        CreatedAt = DateTime.UtcNow
                    });
                }
            }
        }
        else if (extraction.IsTextUnavailable)
        {
            document.ProcessingStatus = ProcessingStatus.TextUnavailable;
            document.ProcessingMessage = extraction.Message;
        }
        else
        {
            document.ProcessingStatus = ProcessingStatus.Failed;
            document.ProcessingMessage = extraction.Message;
        }

        _db.Documents.Add(document);
        await _db.SaveChangesAsync(cancellationToken);

        return new UploadDocumentResult(true, document, document.ProcessingMessage);
    }

    public async Task<IReadOnlyList<DocumentSummaryDto>> GetAllSummariesAsync(CancellationToken cancellationToken = default)
    {
        return await _db.Documents
            .AsNoTracking()
            .OrderByDescending(d => d.UploadedAt)
            .Select(d => new DocumentSummaryDto(
                d.Id,
                d.OriginalFileName,
                d.FileExtension,
                d.FileSize,
                d.ProcessingStatus,
                d.ProcessingMessage,
                d.PageCount,
                d.Chunks.Count,
                d.UploadedAt))
            .ToListAsync(cancellationToken);
    }

    public async Task<DocumentDetailDto?> GetDetailAsync(int documentId, CancellationToken cancellationToken = default)
    {
        var doc = await _db.Documents
            .AsNoTracking()
            .Include(d => d.Chunks.OrderBy(c => c.ChunkIndex))
            .FirstOrDefaultAsync(d => d.Id == documentId, cancellationToken);

        if (doc is null)
        {
            return null;
        }

        return new DocumentDetailDto(
            doc.Id,
            doc.OriginalFileName,
            doc.FileExtension,
            doc.ContentType,
            doc.FileSize,
            doc.ProcessingStatus,
            doc.ProcessingMessage,
            doc.PageCount,
            doc.ExtractedText,
            doc.UploadedAt,
            IsImageExtension(doc.FileExtension),
            doc.Chunks.Select(c => new DocumentChunkDto(
                c.Id,
                c.ChunkIndex,
                c.PageNumber,
                c.WordCount,
                c.Content)).ToList());
    }

    public async Task<DashboardStatsDto> GetDashboardStatsAsync(CancellationToken cancellationToken = default)
    {
        var totalDocuments = await _db.Documents.CountAsync(cancellationToken);
        var processedDocuments = await _db.Documents
            .CountAsync(d => d.ProcessingStatus == ProcessingStatus.Processed, cancellationToken);
        var failedDocuments = await _db.Documents
            .CountAsync(d => d.ProcessingStatus == ProcessingStatus.Failed, cancellationToken);
        var textUnavailableDocuments = await _db.Documents
            .CountAsync(d => d.ProcessingStatus == ProcessingStatus.TextUnavailable, cancellationToken);
        var totalChunks = await _db.DocumentChunks.CountAsync(cancellationToken);
        var totalStorageBytes = await _db.Documents
            .Select(d => (long?)d.FileSize)
            .SumAsync(cancellationToken) ?? 0L;

        var recent = await _db.Documents
            .AsNoTracking()
            .OrderByDescending(d => d.UploadedAt)
            .Take(5)
            .Select(d => new DocumentSummaryDto(
                d.Id,
                d.OriginalFileName,
                d.FileExtension,
                d.FileSize,
                d.ProcessingStatus,
                d.ProcessingMessage,
                d.PageCount,
                d.Chunks.Count,
                d.UploadedAt))
            .ToListAsync(cancellationToken);

        return new DashboardStatsDto(
            totalDocuments,
            processedDocuments,
            failedDocuments,
            textUnavailableDocuments,
            totalChunks,
            totalStorageBytes,
            recent);
    }

    public async Task<(Stream Stream, string ContentType, string DownloadName)?> OpenImagePreviewAsync(
        int documentId,
        CancellationToken cancellationToken = default)
    {
        var doc = await _db.Documents
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == documentId, cancellationToken);

        if (doc is null || !IsImageExtension(doc.FileExtension))
        {
            return null;
        }

        var path = ResolveSafeStoragePath(doc.StoredFileName);
        if (!File.Exists(path))
        {
            return null;
        }

        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        return (stream, doc.ContentType, doc.OriginalFileName);
    }

    public async Task<UploadDocumentResult> ReindexAsync(int documentId, CancellationToken cancellationToken = default)
    {
        var doc = await _db.Documents
            .Include(d => d.Chunks)
            .FirstOrDefaultAsync(d => d.Id == documentId, cancellationToken);

        if (doc is null)
        {
            return new UploadDocumentResult(false, null, "The selected document could not be found.");
        }

        string fullStoragePath;
        try
        {
            fullStoragePath = ResolveSafeStoragePath(doc.StoredFileName);
        }
        catch (InvalidOperationException)
        {
            return new UploadDocumentResult(false, doc, "Document storage path could not be resolved safely.");
        }

        if (!File.Exists(fullStoragePath))
        {
            return new UploadDocumentResult(false, doc, "Stored source file is missing from disk and cannot be re-indexed.");
        }

        var extraction = doc.FileExtension.ToLowerInvariant() switch
        {
            ".pdf" => await _pdfExtractor.ExtractAsync(fullStoragePath, cancellationToken),
            ".docx" => await _docxExtractor.ExtractAsync(fullStoragePath, cancellationToken),
            ".txt" => await _plainTextExtractor.ExtractAsync(fullStoragePath, cancellationToken),
            ".jpg" or ".jpeg" or ".png" => await _ocrService.ExtractTextFromImageAsync(fullStoragePath, cancellationToken),
            _ => ExtractionResult.Failed("Unsupported file format.")
        };

        var oldChunkIds = doc.Chunks.Select(c => c.Id).ToList();
        if (oldChunkIds.Count > 0)
        {
            await _db.QuerySources
                .Where(s => s.DocumentChunkId.HasValue && oldChunkIds.Contains(s.DocumentChunkId.Value))
                .ExecuteUpdateAsync(s => s.SetProperty(q => q.DocumentChunkId, (int?)null), cancellationToken);

            _db.DocumentChunks.RemoveRange(doc.Chunks);
            doc.Chunks.Clear();
        }

        doc.FileSize = new FileInfo(fullStoragePath).Length;
        doc.ExtractedText = extraction.ExtractedText;
        doc.PageCount = extraction.PageCount;

        if (extraction.Success)
        {
            var chunks = _textChunker.ChunkPages(extraction.Pages);
            if (chunks.Count == 0)
            {
                doc.ProcessingStatus = ProcessingStatus.Failed;
                doc.ProcessingMessage = "No indexable text passages could be generated during re-indexing.";
            }
            else
            {
                doc.ProcessingStatus = ProcessingStatus.Processed;
                doc.ProcessingMessage = $"{extraction.Message} Re-indexed {chunks.Count} passage(s).";
                foreach (var chunk in chunks)
                {
                    doc.Chunks.Add(new DocumentChunk
                    {
                        Content = chunk.Content,
                        ChunkIndex = chunk.ChunkIndex,
                        PageNumber = chunk.PageNumber,
                        WordCount = chunk.WordCount,
                        CreatedAt = DateTime.UtcNow
                    });
                }
            }
        }
        else if (extraction.IsTextUnavailable)
        {
            doc.ProcessingStatus = ProcessingStatus.TextUnavailable;
            doc.ProcessingMessage = extraction.Message;
        }
        else
        {
            doc.ProcessingStatus = ProcessingStatus.Failed;
            doc.ProcessingMessage = extraction.Message;
        }

        await _db.SaveChangesAsync(cancellationToken);
        return new UploadDocumentResult(true, doc, doc.ProcessingMessage);
    }

    public async Task<bool> DeleteAsync(int documentId, CancellationToken cancellationToken = default)
    {
        var doc = await _db.Documents
            .Include(d => d.Chunks)
            .FirstOrDefaultAsync(d => d.Id == documentId, cancellationToken);

        if (doc is null)
        {
            return false;
        }

        var chunkIds = doc.Chunks.Select(c => c.Id).ToList();
        if (chunkIds.Count > 0)
        {
            // Explicitly detach historical citations while preserving their snapshot metadata
            await _db.QuerySources
                .Where(s => s.DocumentChunkId.HasValue && chunkIds.Contains(s.DocumentChunkId.Value))
                .ExecuteUpdateAsync(s => s.SetProperty(q => q.DocumentChunkId, (int?)null), cancellationToken);
        }

        var storedFileName = doc.StoredFileName;
        _db.Documents.Remove(doc);
        await _db.SaveChangesAsync(cancellationToken);

        TryDeletePhysicalFile(storedFileName);
        return true;
    }

    public bool IsImageExtension(string extension) =>
        extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".png", StringComparison.OrdinalIgnoreCase);

    private string ResolveSafeStoragePath(string storedFileName)
    {
        var fileNameOnly = Path.GetFileName(storedFileName);
        if (string.IsNullOrWhiteSpace(fileNameOnly) || !string.Equals(fileNameOnly, storedFileName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Invalid storage filename.");
        }

        var combined = Path.GetFullPath(Path.Combine(_uploadRootPath, fileNameOnly));
        var rootWithSeparator = _uploadRootPath.EndsWith(Path.DirectorySeparatorChar)
            ? _uploadRootPath
            : _uploadRootPath + Path.DirectorySeparatorChar;

        if (!combined.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Resolved path escapes the upload directory.");
        }

        return combined;
    }

    private void TryDeletePhysicalFile(string storedFileName)
    {
        try
        {
            var path = ResolveSafeStoragePath(storedFileName);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Database deletion already succeeded; avoid crashing if file was already absent
        }
    }
}
