using System.Diagnostics;
using Microsoft.Extensions.Options;
using PRISM.Web.Options;

namespace PRISM.Web.Services.Extraction;

public interface IOcrService
{
    bool IsAvailable();
    string? ResolveExecutablePath();
    Task<ExtractionResult> ExtractTextFromImageAsync(string imagePath, CancellationToken cancellationToken = default);
}

public class TesseractOcrService : IOcrService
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

    public async Task<ExtractionResult> ExtractTextFromImageAsync(string imagePath, CancellationToken cancellationToken = default)
    {
        var executable = ResolveExecutablePath();
        if (executable is null)
        {
            return ExtractionResult.TextUnavailable(
                "Image saved with preview. Text was not extracted because Tesseract OCR is not installed or configured.");
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            startInfo.ArgumentList.Add(imagePath);
            startInfo.ArgumentList.Add("stdout");
            startInfo.ArgumentList.Add("-l");
            startInfo.ArgumentList.Add(string.IsNullOrWhiteSpace(_options.Language) ? "eng" : _options.Language.Trim());

            if (!string.IsNullOrWhiteSpace(_options.TessdataPath) && Directory.Exists(_options.TessdataPath))
            {
                startInfo.ArgumentList.Add("--tessdata-dir");
                startInfo.ArgumentList.Add(_options.TessdataPath);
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

            await process.WaitForExitAsync(timeoutCts.Token);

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
}
