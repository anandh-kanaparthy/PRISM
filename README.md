# PRISM — Smart Document Intelligence & AI Knowledge Retrieval

[![CI Build & Test](https://github.com/anandh-kanaparthy/PRISM/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/anandh-kanaparthy/PRISM/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![.NET 8.0](https://img.shields.io/badge/.NET-8.0%20LTS-purple.svg)](https://dotnet.microsoft.com/)

**Official Academic Project Title:** AI-Powered Multimodal Personal Knowledge Discovery Hub

## 1. Overview

**PRISM** (Personal Research & Information Synthesis Manager) is a lightweight, local-first C# / ASP.NET Core 8 Razor Pages document intelligence platform. Users upload PDFs, Word documents, plain text files, and images; PRISM extracts and indexes passages in SQLite, retrieves relevant evidence via BM25, synthesizes answers using **Google Gemini** (native `generateContent` API) or **Groq** (OpenAI-compatible API), and attaches independently validated citations linking directly to source passages.

## 2. Architecture

```mermaid
flowchart LR
    UI["Razor Pages UI<br/>(Ask, Dashboard, Documents, Search, Protected Settings)"]
    DocSvc["DocumentService &<br/>FileValidationService"]
    Extract["Extractors<br/>(PdfPig + Mixed-Page OCR, OpenXML, PlainText, Tesseract)"]
    Chunker["TextChunker<br/>(~450 words, 60-word overlap)"]
    Search["Bm25SearchService<br/>(Multi-term coordination, phrase boost, dedup, ISearchReranker)"]
    AskSvc["AskKnowledgeService<br/>(Bounded Evidence + CitationValidator)"]
    Router["DualProviderAnswerService<br/>(ProtectedAiSettingsStore + Retry/Fallback)"]
    Gemini["Google Gemini<br/>(Native generateContent)"]
    Groq["Groq<br/>(OpenAI-compatible chat/completions)"]
    DB[("SQLite<br/>App_Data/prism.db")]
    Files[("Private Storage<br/>App_Data/Uploads")]

    UI --> DocSvc
    DocSvc --> Files
    DocSvc --> Extract --> Chunker --> DB
    UI --> Search <--> DB
    UI --> AskSvc --> Search
    AskSvc --> Router
    Router --> Gemini
    Router --> Groq
    AskSvc --> DB
```

### Core Capabilities

- **AI-First Ask Knowledge (`/Ask`)**: Bounded multi-document evidence retrieval, prompt-injection neutralization (`GroundedPromptBuilder`), dual-provider synthesis (**Google Gemini** or **Groq**), independent `[Source N]` validation (`CitationValidator`), clickable source cards, and graceful fallback to grounded document evidence on outages.
- **Document Intelligence (`/Documents`)**: Upload `.pdf`, `.docx`, `.txt`, `.jpg`, `.jpeg`, and `.png` files with content-signature validation, GUID storage outside `wwwroot`, inline Document Inspector, image previews, **Re-index** support, filename/status filtering, and cascade cleanup that preserves historical citation snapshots.
- **Mixed PDF & Image OCR**: Prefers native selectable text for PDFs; invokes optional **Tesseract OCR** on image files and scanned PDF pages when installed, and reports `No OCR Text` (`TextUnavailable`) honestly when unavailable.
- **Knowledge Search (`/Search`)**: Local C# BM25 scorer ($k_1 = 1.5, b = 0.75$) with stop-word removal, multi-term coordination weighting, phrase proximity bonus, near-duplicate passage suppression, file-type filter, highlighted snippets, and `SearchHistories` persistence.
- **Protected AI & System Settings (`/Settings`)**: Restricted to local loopback requests (`127.0.0.1` / `::1`), stores browser-entered keys encrypted via ASP.NET Core Data Protection (`App_Data/ai-settings.protected.json`), never exposes saved keys, supports provider/model switching, live connectivity tests, and OCR diagnostics.

## 3. Technology Stack

| Layer | Technology |
|---|---|
| Language & Runtime | C# / .NET 8 (`net8.0`) |
| Web Framework | ASP.NET Core Razor Pages |
| UI | HTML5, CSS3 (`prism.css`), Bootstrap 5, vanilla JS (`prism.js`) |
| Database & ORM | SQLite (WAL mode) + Entity Framework Core 8.0.11 |
| Document Extraction | PdfPig (`0.1.16`), DocumentFormat.OpenXml (`3.5.1`), optional Tesseract CLI |
| Retrieval Engine | Custom C# BM25 + near-duplicate suppression + `ISearchReranker` hook |
| AI Providers | Google Gemini (`generateContent` API) & Groq (OpenAI-compatible `chat/completions`) |
| Credential Protection | Environment variables, `dotnet user-secrets`, or ASP.NET Core `IDataProtectionProvider` |
| Automated Testing | xUnit (`PRISM.Tests`) |

## 4. Prerequisites, Build & Run (Windows PowerShell)

### Prerequisites
- [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (verified with `8.0.428`).
- Optional: **Google Gemini** API key (`GEMINI_API_KEY`) and/or **Groq** API key (`GROQ_API_KEY`).
- Optional: [Tesseract OCR](https://github.com/UB-Mannheim/tesseract/wiki) for image and scanned-PDF OCR.

### Restore, Build & Launch
```powershell
dotnet restore PRISM.sln
dotnet build PRISM.sln -c Release --no-restore
dotnet run --project src/PRISM.Web/PRISM.Web.csproj -c Release --launch-profile http
```

Open `http://localhost:5148`.

## 5. AI Provider Configuration (Groq & Google Gemini)

PRISM reads provider credentials in order of precedence:
1. Encrypted local store saved via `/Settings` (loopback-only, encrypted via `IDataProtectionProvider` in `App_Data/ai-settings.protected.json`)
2. App configuration / `.NET User Secrets` (`Ai:Gemini:ApiKey`, `Ai:Groq:ApiKey`)
3. Environment variables (`GEMINI_API_KEY` or `GOOGLE_API_KEY`, `GROQ_API_KEY`)

### Option A: Environment Variables (Recommended for Local Runs)
```powershell
# Google Gemini
$env:Ai__ActiveProvider = "Gemini"
$env:GEMINI_API_KEY = "<your-gemini-api-key>"

# Groq
$env:Ai__ActiveProvider = "Groq"
$env:GROQ_API_KEY = "<your-groq-api-key>"
```

### Option B: `.NET User Secrets`
```powershell
dotnet user-secrets set "Ai:ActiveProvider" "Gemini" --project src/PRISM.Web/PRISM.Web.csproj
dotnet user-secrets set "Ai:Gemini:Model" "gemini-3.5-flash-lite" --project src/PRISM.Web/PRISM.Web.csproj
dotnet user-secrets set "Ai:Gemini:ApiKey" "<your-gemini-api-key>" --project src/PRISM.Web/PRISM.Web.csproj

dotnet user-secrets set "Ai:Groq:Model" "openai/gpt-oss-20b" --project src/PRISM.Web/PRISM.Web.csproj
dotnet user-secrets set "Ai:Groq:ApiKey" "<your-groq-api-key>" --project src/PRISM.Web/PRISM.Web.csproj
```

### Option C: Protected `/Settings` Page (Localhost Only)
Navigate to `http://localhost:5148/Settings` to choose `Auto`, `Gemini`, or `Groq`, enter or clear keys safely, and run **Test Connection** or **Test Sample Generation**. Remote non-loopback requests to `/Settings` receive `403 Forbidden`.

## 6. Optional Tesseract OCR Setup (Windows)

1. Install Tesseract OCR (e.g., to `C:\Program Files\Tesseract-OCR\tesseract.exe`) or add `tesseract.exe` to `PATH`.
2. Optionally set `Ocr:TesseractExecutablePath` and `Ocr:TessdataPath` in `src/PRISM.Web/appsettings.json`.
3. Upload PNG/JPEG images or scanned PDFs, or click **Re-index** on an existing document in `/Documents`.

## 7. Database Overview

SQLite file: `src/PRISM.Web/App_Data/prism.db` (initialized and upgraded safely on startup by `PrismDatabaseMigrator`).

- **`Documents`**: File metadata, generated `StoredFileName`, `ExtractedText`, `ProcessingStatus`, `ProcessingMessage`, `PageCount`, `UploadedAt`.
- **`DocumentChunks`**: `DocumentId` (cascade delete), `Content`, `ChunkIndex`, `PageNumber`, `WordCount`, `CreatedAt`.
- **`QueryHistories`**: `Question`, `Answer`, `AnswerMode`, `ModelUsed`, `CreatedAt`.
- **`QuerySources`**: Nullable `DocumentChunkId` (`ON DELETE SET NULL`) plus snapshot fields (`DocumentIdSnapshot`, `DocumentNameSnapshot`, `ChunkIndexSnapshot`, `PageNumberSnapshot`, `ExcerptSnapshot`) so historical citations remain readable if source documents are deleted.
- **`SearchHistories`**: Search query, hit count, and timestamp.

## 8. Testing & Demonstration

Run the automated xUnit suite (uses isolated temporary directories/databases):

```powershell
dotnet test PRISM.sln -c Release
```

- Follow the [Demonstration Guide](docs/DEMONSTRATION_GUIDE.md) using [`samples/PRISM_Sample_Knowledge_Base.txt`](samples/PRISM_Sample_Knowledge_Base.txt).
- See [Troubleshooting](docs/TROUBLESHOOTING.md) for common upload, OCR, and provider diagnostics.

## 9. Security & Privacy

- Magic-byte file signature checks, GUID filenames, `App_Data/Uploads` storage outside `wwwroot`, and canonical path-traversal guards.
- Security response headers (`X-Content-Type-Options: nosniff`, `Referrer-Policy: same-origin`, `X-Frame-Options: SAMEORIGIN`).
- Gemini keys are sent via `x-goog-api-key` header (never URL query strings); logs never record API keys or full document contents.
- Retrieved passages are wrapped in `<retrieved_document>` delimiters with tag neutralization to resist prompt injection.

## 10. Current Limitations

- Lexical BM25 retrieval (not dense vector search) is used so PRISM runs comfortably on ~4 GB RAM laptops without external vector databases.
- Tesseract OCR requires local installation for image and scanned-PDF text extraction.
- Single-user local architecture (no multi-tenant user accounts); `/Settings` is restricted to local loopback access.

## 11. License

PRISM is released under the [MIT License](LICENSE).
