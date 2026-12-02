# PRISM Troubleshooting Guide

## 1. Upload Rejected ("File content does not match the format")
- **Cause:** `FileValidationService` inspects file magic bytes/signatures rather than trusting the filename extension alone.
- **Fix:** Upload a genuine `.pdf` (`%PDF-`), `.docx` (ZIP containing `word/document.xml`), `.png`, `.jpg`/`.jpeg`, or UTF-8/ASCII `.txt` file. Binary executables or renamed files are intentionally rejected.

## 2. PDF Shows "No selectable text was found" or "Text Not Extracted"
- **Cause:** The PDF is a scanned/image-only document without an embedded text layer, and Tesseract OCR is not installed or configured on the machine.
- **Fix:** Install Tesseract OCR (see README Section 12) and ensure `tesseract.exe` is on `PATH` or configured under `Ocr:TesseractExecutablePath` in `src/PRISM.Web/appsettings.json`.

## 3. Image Upload Shows "Image · No OCR"
- **Cause:** Image previews work out of the box, but text extraction from `.png`/`.jpg`/`.jpeg` requires Tesseract OCR. PRISM never fabricates text when OCR is unavailable.
- **Fix:** Configure Tesseract OCR and re-upload the image if searchable text is needed.

## 4. Ask Knowledge Uses "Retrieval-Only Mode" Instead of AI Synthesis
- **Cause:** `AiProvider:BaseUrl`, `AiProvider:Model`, or `AiProvider:ApiKey` is unset, or the AI endpoint returned an HTTP error/timeout.
- **Fix:** Retrieval-Only mode is the intentional free baseline. To enable AI synthesis, set `AiProvider__Enabled=true`, `AiProvider__BaseUrl`, `AiProvider__Model`, and `AiProvider__ApiKey` via environment variables or `dotnet user-secrets`.

## 5. Port 5148 Already in Use
- **Cause:** Another instance of `PRISM.Web` is already running.
- **Fix:** Stop the existing process or specify another port:
  `dotnet run --project src/PRISM.Web/PRISM.Web.csproj --urls http://localhost:5199`
