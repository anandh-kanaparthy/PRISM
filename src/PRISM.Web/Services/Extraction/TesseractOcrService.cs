using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using PRISM.Web.Options;

namespace PRISM.Web.Services.Extraction;

public interface IOcrService
{
    bool IsAvailable();
    string? ResolveExecutablePath();
    Task<ExtractionResult> ExtractTextFromImageAsync(string imagePath, CancellationToken cancellationToken = default);
    Task<ExtractionResult> ExtractTextFromImageBytesAsync(byte[] imageBytes, string fileExtension, CancellationToken cancellationToken = default);
}

public partial class TesseractOcrService : IOcrService
{
    private readonly OcrOptions _options;

    public TesseractOcrService(IOptions<OcrOptions> options)
    {
        _options = options.Value;
    }

    public bool IsAvailable() => _options.Enabled && ResolveExecutablePath() is not null;

    public string? ResolveExecutablePath()
    {
        if (!_options.Enabled)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(_options.TesseractExecutablePath))
        {
            return File.Exists(_options.TesseractExecutablePath)
                ? _options.TesseractExecutablePath
                : null;
        }

        var commonPaths = new[]
        {
            @"C:\Program Files\Tesseract-OCR\tesseract.exe",
            @"C:\Program Files (x86)\Tesseract-OCR\tesseract.exe",
            "/usr/bin/tesseract",
            "/usr/local/bin/tesseract"
        };

        foreach (var path in commonPaths)
        {
            if (File.Exists(path))
            {
                return path;
            }
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        var exeName = OperatingSystem.IsWindows() ? "tesseract.exe" : "tesseract";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir.Trim(), exeName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    public async Task<ExtractionResult> ExtractTextFromImageBytesAsync(
        byte[] imageBytes,
        string fileExtension,
        CancellationToken cancellationToken = default)
    {
        if (imageBytes == null || imageBytes.Length == 0)
        {
            return ExtractionResult.TextUnavailable("Image payload is empty.");
        }

        if (!IsAvailable())
        {
            return ExtractionResult.TextUnavailable(
                "Image saved with preview. Text was not extracted because Tesseract OCR is not installed or configured.");
        }

        var safeExt = fileExtension.ToLowerInvariant() switch
        {
            ".png" => ".png",
            ".jpg" => ".jpg",
            ".jpeg" => ".jpeg",
            _ => ".png"
        };

        var tempFile = Path.Combine(Path.GetTempPath(), $"prism_ocr_{Guid.NewGuid():N}{safeExt}");
        try
        {
            await File.WriteAllBytesAsync(tempFile, imageBytes, cancellationToken);
            return await ExtractTextFromImageAsync(tempFile, cancellationToken);
        }
        finally
        {
            try
            {
                if (File.Exists(tempFile))
                {
                    File.Delete(tempFile);
                }
            }
            catch
            {
                // Best-effort temp cleanup
            }
        }
    }

    public async Task<ExtractionResult> ExtractTextFromImageAsync(string imagePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
        {
            return ExtractionResult.TextUnavailable("Image file was not found for OCR.");
        }

        var executable = ResolveExecutablePath();
        if (executable is null)
        {
            return ExtractionResult.TextUnavailable(
                "Image saved with preview. Text was not extracted because Tesseract OCR is not installed or configured.");
        }

        try
        {
            var fullImagePath = Path.GetFullPath(imagePath);
            var language = SanitizeLanguage(_options.Language);

            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            startInfo.ArgumentList.Add(fullImagePath);
            startInfo.ArgumentList.Add("stdout");
            startInfo.ArgumentList.Add("-l");
            startInfo.ArgumentList.Add(language);

            if (!string.IsNullOrWhiteSpace(_options.TessdataPath) && Directory.Exists(_options.TessdataPath))
            {
                startInfo.ArgumentList.Add("--tessdata-dir");
                startInfo.ArgumentList.Add(Path.GetFullPath(_options.TessdataPath));
            }

            using var process = new Process { StartInfo = startInfo };
            if (!process.Start())
            {
                return ExtractionResult.TextUnavailable(
                    "Image saved with preview. OCR process could not be started.");
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 5, 120)));

            var outputTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var errorTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                TryTerminateProcessTree(process);
                throw;
            }

            var stdout = (await outputTask).Trim();
            _ = await errorTask;

            if (process.ExitCode != 0)
            {
                return ExtractionResult.TextUnavailable(
                    "Image saved with preview. OCR could not extract text from this image.");
            }

            if (string.IsNullOrWhiteSpace(stdout))
            {
                return ExtractionResult.TextUnavailable(
                    "Image saved with preview. OCR ran, but no readable text was detected in the image.");
            }

            return ExtractionResult.Succeeded(
                new[] { new ExtractedPage(null, stdout) },
                null,
                "Extracted text from image using Tesseract OCR.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ExtractionResult.TextUnavailable(
                "Image saved with preview. OCR timed out before completing text extraction.");
        }
        catch (Exception)
        {
            return ExtractionResult.TextUnavailable(
                "Image saved with preview. OCR was unable to process this image.");
        }
    }

    private static void TryTerminateProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Best-effort cleanup on OCR timeout or cancellation
        }
    }

    private static string SanitizeLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return "eng";
        }

        var trimmed = language.Trim();
        return ValidLanguageRegex().IsMatch(trimmed) ? trimmed : "eng";
    }

    [GeneratedRegex(@"^[a-zA-Z0-9_+\-]+$")]
    private static partial Regex ValidLanguageRegex();
}
