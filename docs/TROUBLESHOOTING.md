# PRISM Troubleshooting Guide

## 1. Upload Rejected ("File content does not match the format")
- **Cause:** `FileValidationService` inspects file magic bytes/signatures rather than trusting the filename extension alone.
- **Fix:** Upload a genuine `.pdf` (`%PDF-`), `.docx` (ZIP containing `word/document.xml`), `.png`, `.jpg`/`.jpeg`, or UTF-8/ASCII `.txt` file. Binary executables or renamed files are intentionally rejected.

## 2. PDF Shows "No selectable text was found" or "Text Not Extracted"
- **Cause:** The PDF is a scanned/image-only document without an embedded text layer, and Tesseract OCR is not installed or configured on the machine.
- **Fix:** Install Tesseract OCR (see [README Section 6](../README.md#6-optional-tesseract-ocr-setup-windows)) and ensure `tesseract.exe` is on `PATH` or configured under `Ocr:TesseractExecutablePath` in `src/PRISM.Web/appsettings.json`.

## 3. Image Upload Shows "No OCR Text"
- **Cause:** Image previews work out of the box, but text extraction from `.png`/`.jpg`/`.jpeg` requires Tesseract OCR. PRISM never fabricates text when OCR is unavailable.
- **Fix:** Configure Tesseract OCR and click **Re-index** (or re-upload) if searchable text is needed.

## 4. Ask Knowledge Shows "Document Evidence" Instead of AI Synthesis
- **Cause:** Neither Google Gemini nor Groq has a valid API key configured, or the active provider returned an authentication error (HTTP 401/403), model-not-found error (HTTP 404), rate limit (HTTP 429), timeout, or empty output.
- **Fix:** Open **AI & System Settings** (`/Settings`) from localhost (`http://localhost:5148/Settings`), enter a valid **Google AI Studio** key (starts with `AIza...`) or **Groq** key (`gsk_...`), select a valid model ID (e.g., `gemini-3.5-flash-lite` or `openai/gpt-oss-20b`), click **Test Connection** / **Test Sample Generation**, and click **Save Settings**.

## 5. Port 5148 Already in Use
- **Cause:** Another instance of `PRISM.Web` is already running.
- **Fix:** Stop the existing process or specify another port:
  `dotnet run --project src/PRISM.Web/PRISM.Web.csproj --urls http://localhost:5199`
