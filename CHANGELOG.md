# Changelog

All notable changes to PRISM are documented in this file.

## [2.1.0] - 2026-12-03

### Added
- **XSS-Safe Markdown & Clickable Citations**: Added `MarkdownAnswerRenderer` converting headings, bold/italic, inline/fenced code, lists, blockquotes, tables, and `[Source N]` references into anchored clickable citation pills targeting each answer's source cards.
- **Provider Verification & Sample Generation Diagnostics**: Added `ProviderHealthTracker` (`Configured (Untested)` vs `Verified Connected` / `Last Test Failed`) and **Test Sample Generation** handlers in `/Settings`.
- **Expanded Tests**: Expanded `PRISM.Tests` to 32 tests covering Groq reasoning-model token budgets, malformed/non-JSON/error edge cases, `MarkdownAnswerRenderer` XSS defenses, phrase proximity ranking, and loopback Settings enforcement.

### Fixed
- **Groq Reasoning Connectivity**: Increased `GroqProviderAdapter` connectivity probe budget (`MaxOutputTokens: 512`) and generation budget (`4096`) with structured `finish_reason` and error diagnostics so reasoning models such as `openai/gpt-oss-20b` do not exhaust output tokens before emitting text.
- **OCR Timeout Cleanup & Mobile Responsive Polish**: Ensured timed-out Tesseract subprocess trees terminate cleanly and fixed mobile badge wrapping, select chevrons, and mobile drawer toggle z-index ordering.

## [2.0.0] - 2026-12-02

### Added
- **Dual-Provider AI Engine**: Added native Google Gemini `generateContent` adapter (`GeminiProviderAdapter`), Groq OpenAI-compatible adapter (`GroqProviderAdapter`), bounded transient retry (`TransientRetryExecutor`), prompt-injection delimiter defense (`GroundedPromptBuilder`), and `DualProviderAnswerService` supporting seamless provider/model switching.
- **Protected AI & System Settings (`/Settings`)**: Loopback-restricted settings page backed by ASP.NET Core `IDataProtectionProvider` encrypted storage (`ProtectedAiSettingsStore`), live provider connectivity testing, and OCR diagnostics.
- **Document Re-indexing & Search Metadata Filter**: Added `DocumentService.ReindexAsync`, `Re-index` action in Document Inspector, near-duplicate passage suppression, and file-type filtering in `/Search`.
- **Expanded Test Suite**: Added `DualProviderAiTests`, mixed-PDF OCR tests, and re-index/filter tests (25 total xUnit tests).

### Changed
- **AI-First UI**: Elevated `Ask Knowledge` in navigation and Dashboard, removed permanent developer warning badges (`AI Not Configured`, `Retrieval-Only Mode`, `OCR Not Installed`) from main workspace views, and improved fallback clarity.

## [1.1.0] - 2026-12-02

### Added
- **Citation Snapshot Integrity & Validation**: Added immutable citation snapshot columns to `QuerySource` (`DocumentIdSnapshot`, `DocumentNameSnapshot`, `ChunkIndexSnapshot`, `PageNumberSnapshot`, `ExcerptSnapshot`) with `ON DELETE SET NULL`, `PrismDatabaseMigrator` for backward-compatible SQLite upgrades, bounded evidence selection in `AskKnowledgeService`, and `CitationValidator` to guard against out-of-range `[Source N]` references.
- **Scanned PDF Optional OCR**: Extended `PdfTextExtractor` and `TesseractOcrService` (`ExtractTextFromImageBytesAsync`) to OCR embedded images on PDF pages lacking selectable text when Tesseract is available, while preserving `TextUnavailable` status when OCR is absent.
- **Dashboard Activity & Document Filtering**: Added `SearchHistory` persistence (`SearchHistoryService`), Recent Searches and Recent Questions cards plus Failed/Preview-Only counts on the Dashboard, and filename/type/status filtering on `/Documents`.
- **Hybrid Search Extension Point**: Added `ISearchReranker` (`LexicalOnlySearchReranker` default) and multi-term coordination weighting in `Bm25SearchService`.
- **Sample Document & Guides**: Added `samples/PRISM_Sample_Knowledge_Base.txt`, `docs/DEMONSTRATION_GUIDE.md`, and `docs/TROUBLESHOOTING.md`.
- **Security Headers & Expanded Tests**: Added `X-Content-Type-Options`, `Referrer-Policy`, and `X-Frame-Options` headers plus 6 new xUnit tests covering legacy DB migration, citation preservation on deletion, citation validation, scanned PDF OCR fallback, corrupted files, and search history.

## [1.0.1] - 2026-12-01

### Added
- Added GitHub Actions CI workflow (`.github/workflows/ci.yml`) targeting `main`.
- Added `LICENSE` (MIT), `CONTRIBUTING.md`, `SECURITY.md`, and `CHANGELOG.md`.
- Added automated tests for image upload preview without OCR and duplicate/traversal filename sanitization (`PRISM.Tests`).

### Improved
- Added regex evaluation timeout in `Bm25SearchService.BuildHighlightedSnippet` for defensive snippet highlighting.
- Expanded `README.md` with functional requirements, testing methodology, security/privacy details, demonstration workflow, and future enhancements.

## [1.0.0] - 2026-12-01

### Added
- Full-stack ASP.NET Core 8 Razor Pages application with Dashboard, My Documents, Search, and Ask Knowledge pages.
- SQLite + Entity Framework Core persistence (`Document`, `DocumentChunk`, `QueryHistory`, `QuerySource`).
- File validation by magic-byte signatures and safe storage outside `wwwroot`.
- Text extraction for PDF (`PdfPig`), DOCX (`DocumentFormat.OpenXml`), TXT, and optional Tesseract OCR for images.
- Overlapping word-based text chunking (~450 words, 60-word overlap) preserving page numbers.
- Local BM25 search engine with stop-word filtering, phrase proximity boost, and highlighted snippets.
- Grounded Ask Knowledge pipeline with optional OpenAI-compatible AI synthesis and deterministic retrieval-only fallback.
- Automated xUnit test suite covering extraction, validation, chunking, persistence, search, and Q&A.
