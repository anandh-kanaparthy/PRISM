# Changelog

All notable changes to PRISM are documented in this file.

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
