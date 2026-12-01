# PRISM — Personal Research & Information Synthesis Manager

[![CI Build & Test](https://github.com/anandh-kanaparthy/PRISM/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/anandh-kanaparthy/PRISM/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![.NET 8.0](https://img.shields.io/badge/.NET-8.0%20LTS-purple.svg)](https://dotnet.microsoft.com/)

**Official Academic Project Title:** AI-Powered Multimodal Personal Knowledge Discovery Hub

## 1. Project Overview

**PRISM** is a local-first, full-stack C# / ASP.NET Core Razor Pages application designed to help students, researchers, and individual users organize personal reference materials, extract readable knowledge from multiple file formats, search across their document collection, and ask natural-language questions grounded in retrieved source passages.

PRISM runs as a modular monolithic web application backed by SQLite and Entity Framework Core. It works completely offline for document storage, text extraction, BM25 search, and retrieval-only question answering, while optionally supporting an OpenAI-compatible AI provider when configured.

## 2. Problem Statement

Students and researchers collect notes, lecture slides, papers, Word documents, and reference images across scattered folders. Standard operating system file search primarily matches filenames rather than passages inside documents, making it hard to locate specific explanations or synthesize answers across multiple files with verifiable citations.

## 3. Objectives

- Provide a unified personal workspace to upload and manage multi-format study and research files (`.pdf`, `.docx`, `.txt`, `.jpg`, `.jpeg`, `.png`).
- Validate uploaded files by content signature and store them safely outside publicly served web directories.
- Extract real text content from PDF, DOCX, and TXT files (and images via optional Tesseract OCR) and split text into overlapping passages stored in SQLite.
- Implement a genuine local C# BM25 search engine with stop-word filtering, phrase matching boosts, and highlighted snippets.
- Provide an **Ask Knowledge** interface that retrieves top matching passages, generates either an AI-synthesized answer (when configured) or a deterministic retrieval-only summary, and attaches genuine source citations linking back to exact document passages.

## 4. Main Features

1. **Dashboard (`/`)**: Live repository statistics from SQLite (total documents, processed documents, indexed passages, collection size), recent uploads table, quick actions, getting-started workflow, and runtime status for Search, AI mode, and OCR.
2. **My Documents (`/Documents`)**: Drag-and-drop and file-picker upload with type/signature/size validation, document collection table, inline Document Inspector (`?viewId={id}`) with image preview and passage anchors, and delete confirmation modal that removes files, records, and chunks.
3. **Search (`/Search`)**: Local BM25 search across all indexed chunks with relevance scores, matched term badges, highlighted snippets, and direct `Inspect Source` links.
4. **Ask Knowledge (`/Ask`)**: Source-grounded Q&A pipeline with optional OpenAI-compatible synthesis, automatic deterministic retrieval-only fallback, persistent `QueryHistory` and `QuerySource` citations, and usable starter prompt chips.

## 5. Technology Stack

| Layer | Technology |
|---|---|
| Language | C# (.NET 8) |
| Web Framework | ASP.NET Core Razor Pages |
| UI | HTML5, CSS3 (`prism.css`), Bootstrap 5, lightweight vanilla JavaScript (`prism.js`) |
| Database & ORM | SQLite + Entity Framework Core (`Microsoft.EntityFrameworkCore.Sqlite` 8.0.11) |
| PDF Extraction | PdfPig (`0.1.16`) |
| DOCX Extraction | DocumentFormat.OpenXml (`3.5.1`) |
| Optional Image OCR | Tesseract OCR CLI (via isolated `TesseractOcrService`, optional) |
| Search Engine | Custom C# BM25 scorer + phrase proximity boost + snippet highlighter |
| Optional AI Provider | OpenAI-compatible `/chat/completions` endpoint via `HttpClient` |
| Automated Testing | xUnit (`PRISM.Tests`) |

## 6. System Architecture

```mermaid
flowchart LR
    UI["Razor Pages UI<br/>(Dashboard, Documents, Search, Ask)"]
    DocSvc["DocumentService &<br/>FileValidationService"]
    Extract["Extractors<br/>(PdfPig, OpenXML, PlainText, Optional OCR)"]
    Chunker["TextChunker<br/>(~450 words, 60-word overlap)"]
    Search["Bm25SearchService<br/>(Normalize, Tokenize, BM25 + Phrase Boost)"]
    AskSvc["AskKnowledgeService"]
    AI["OpenAiCompatibleAnswerService<br/>or RetrievalOnlyAnswerBuilder"]
    DB[("SQLite<br/>App_Data/prism.db")]
    Files[("Local Storage<br/>App_Data/Uploads")]

    UI --> DocSvc
    DocSvc --> Files
    DocSvc --> Extract --> Chunker --> DB
    UI --> Search <--> DB
    UI --> AskSvc --> Search
    AskSvc --> AI
    AskSvc --> DB
```

### How the Pipeline Works (Evaluation Summary)

1. **Upload & Validation**: `FileValidationService` checks the extension, size limit (default 10 MB), and file header/signature (e.g., `%PDF-`, ZIP `word/document.xml`, PNG/JPEG magic bytes, UTF-8/text check). Files are saved with a generated GUID name inside `App_Data/Uploads` outside `wwwroot`.
2. **Extraction & Chunking**: `PdfTextExtractor` (per-page text with page numbers), `DocxTextExtractor` (paragraphs and tables), `PlainTextExtractor`, or `TesseractOcrService` extract text. `TextChunker` splits text into ~450-word chunks with 60-word overlap while preserving `ChunkIndex` and `PageNumber`.
3. **BM25 Search**: `TextTokenizer` normalizes text, removes English stop-words, and tokenizes queries and passages. `Bm25SearchService` scores every indexed chunk using BM25 ($k_1=1.5, b=0.75$) plus a phrase proximity boost and returns highlighted snippets.
4. **Grounded Q&A**: `AskKnowledgeService` retrieves the top 5 passages using BM25. If an AI provider is configured, `OpenAiCompatibleAnswerService` sends only those retrieved passages with strict grounding instructions. If no AI provider is configured or the request fails, `RetrievalOnlyAnswerBuilder` creates a deterministic evidence summary from the retrieved passages. Every answer and its exact `QuerySource` records are saved in SQLite.

## 7. Database Overview

SQLite database file: `src/PRISM.Web/App_Data/prism.db` (created automatically on startup via `EnsureCreated()`).

- **`Documents`**: File metadata, generated `StoredFileName`, `ExtractedText`, `ProcessingStatus` (`Pending`, `Processed`, `TextUnavailable`, `Failed`), `ProcessingMessage`, `PageCount`, `UploadedAt`.
- **`DocumentChunks`**: `DocumentId` (FK with cascade delete), `Content`, `ChunkIndex`, `PageNumber`, `WordCount`, `CreatedAt`.
- **`QueryHistories`**: `Question`, `Answer`, `AnswerMode` (`RetrievalOnly`, `AiGenerated`), `ModelUsed`, `CreatedAt`.
- **`QuerySources`**: Links `QueryHistoryId` and `DocumentChunkId` (cascade delete) with `RelevanceScore` and `Rank`.

## 8. Installation Prerequisites

- Windows 10/11 (or Linux/macOS)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (verified with .NET SDK `8.0.428`)
- Optional: [Tesseract OCR](https://github.com/UB-Mannheim/tesseract/wiki) for extracting text from `.jpg`/`.jpeg`/`.png` images
- Optional: An OpenAI-compatible API key/endpoint (not required to run or demonstrate PRISM)

## 9. How to Restore, Build, and Run (Windows PowerShell)

```powershell
# 1. Restore dependencies and build the solution
dotnet restore PRISM.sln
dotnet build PRISM.sln

# 2. Run the web application
dotnet run --project src/PRISM.Web/PRISM.Web.csproj --launch-profile http
```

Then open your browser to:

```text
http://localhost:5148
```

*(If running with the `https` profile, the URLs are `https://localhost:7058` and `http://localhost:5148`.)*

## 10. How to Upload, Search, and Ask Knowledge

1. Open **My Documents**, drag and drop (or browse for) `.pdf`, `.docx`, `.txt`, `.jpg`, `.jpeg`, or `.png` files, and click **Upload & Process**.
2. Click **Inspect** on any document to view its processing status, image preview (for images), and indexed passages.
3. Open **Search**, enter keywords or a phrase, and click **Search** to see ranked passages with highlighted terms and **Inspect Source** links.
4. Open **Ask Knowledge**, enter a question (or click a suggested prompt), and submit. Review the grounded answer and click **Open Source Passage** on any cited reference to verify it in the original document.

## 11. Optional AI Configuration

PRISM works out of the box without any API keys using Retrieval-Only mode. To enable AI synthesis with an OpenAI-compatible endpoint, configure credentials via `dotnet user-secrets` or environment variables (never hardcode keys in `appsettings.json`):

```powershell
# Option A: Using environment variables in the current PowerShell session
$env:AiProvider__Enabled = "true"
$env:AiProvider__BaseUrl = "https://api.openai.com/v1"
$env:AiProvider__Model = "gpt-4o-mini"
$env:AiProvider__ApiKey = "<your-api-key>"

dotnet run --project src/PRISM.Web/PRISM.Web.csproj --launch-profile http
```

Or using .NET User Secrets:

```powershell
dotnet user-secrets init --project src/PRISM.Web/PRISM.Web.csproj
dotnet user-secrets set "AiProvider:BaseUrl" "https://api.openai.com/v1" --project src/PRISM.Web/PRISM.Web.csproj
dotnet user-secrets set "AiProvider:Model" "gpt-4o-mini" --project src/PRISM.Web/PRISM.Web.csproj
dotnet user-secrets set "AiProvider:ApiKey" "<your-api-key>" --project src/PRISM.Web/PRISM.Web.csproj
```

## 12. OCR Configuration and Limitations

- Image upload and preview work out of the box for `.jpg`, `.jpeg`, and `.png`.
- Text extraction from images uses **Tesseract OCR** via `TesseractOcrService`. It automatically checks `Ocr:TesseractExecutablePath`, `C:\Program Files\Tesseract-OCR\tesseract.exe`, `C:\Program Files (x86)\Tesseract-OCR\tesseract.exe`, and `PATH`.
- If Tesseract OCR is not installed, PRISM preserves the uploaded image and preview and honestly marks the document status as `Image · No OCR` (`TextUnavailable`), never pretending text was extracted.
- To configure a custom Tesseract path, set `Ocr:TesseractExecutablePath` (and optionally `Ocr:TessdataPath`) in `src/PRISM.Web/appsettings.json`.

## 13. Testing Methodology & Automated Verification

PRISM includes an xUnit test suite (`tests/PRISM.Tests`) using isolated temporary directories and temporary SQLite databases (`TempPrismEnvironment`) so developer data is never modified:

- **Extraction & Validation (`ExtractionAndValidationTests`)**: Verifies multi-page PDF text & page-number extraction, DOCX paragraph extraction, UTF-8 TXT extraction, rejection of unsupported/empty/oversized/spoofed files, and 450-word overlapping chunk generation.
- **Persistence, Images & Search (`DocumentPersistenceAndSearchTests`)**: Verifies SQLite persistence and cascade deletion, BM25 relevance ranking and snippet highlighting, image upload preview without OCR text fabrication, and duplicate/path-traversal filename sanitization.
- **Grounded Q&A & Fallback (`AskKnowledgeAndAiTests`)**: Verifies retrieval of real document chunks with citations, automatic fallback to deterministic retrieval-only mode when AI is unconfigured or errors occur, and OpenAI-compatible response parsing via HTTP test handlers.

```powershell
dotnet test PRISM.sln -c Release
```

## 14. Security & Privacy

- Uploaded files are validated by content signature (`FileValidationService`) and saved under GUID filenames inside `App_Data/Uploads/` outside `wwwroot`.
- Image previews resolve canonicalized paths and enforce directory-boundary containment to prevent path traversal.
- Search and document indexing run completely offline; external HTTP requests occur only when `AiProvider` credentials are explicitly configured and a question is submitted.
- Local databases (`App_Data/`), user uploads, and `appsettings.Development.json` are excluded via `.gitignore`.

## 15. Academic Demonstration Workflow

1. Start the application with `dotnet run --project src/PRISM.Web/PRISM.Web.csproj --launch-profile http` and open `http://localhost:5148`.
2. Show the **Dashboard** with live SQLite metrics and runtime status (BM25 active, Retrieval-Only mode, OCR availability).
3. Open **My Documents**, upload a multi-page `.pdf` or `.docx`, and open the Document Inspector to show extracted text and indexed passages.
4. Open **Search**, query a keyword or phrase from the uploaded file, show highlighted snippets and BM25 scores, and click **Inspect Source**.
5. Open **Ask Knowledge**, submit a question, show the Retrieval-Only Evidence response with `[Source N]` citations, and click **Open Source Passage** to trace back to the exact chunk.
6. Delete the document via the confirmation modal to show cascade cleanup of chunks and physical files.

## 16. Current Limitations & Future Enhancements

- **Current Limitations**:
  - Scanned image-only PDFs without embedded selectable text do not run automatic page OCR (direct `.jpg`/`.jpeg`/`.png` uploads invoke optional Tesseract OCR).
  - BM25 search is lexical (normalized token and phrase matching) rather than semantic vector embedding search, keeping memory usage suitable for 4 GB RAM laptops without external vector databases.
  - Designed as a single-user local academic prototype without multi-user authentication.
- **Future Enhancements**:
  - Optional OCR fallback for scanned image-only PDF pages.
  - Lightweight hybrid semantic reranking when local hardware permits.
  - Exportable citation summaries for academic study notes.

## 17. License

PRISM is released under the [MIT License](LICENSE).
