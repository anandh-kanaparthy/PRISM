# Security and Privacy Policy

## Local-First Design

- **Private Storage**: Uploaded documents are validated by content signature (`FileValidationService`) and stored with generated GUID filenames inside `App_Data/Uploads/` outside `wwwroot`.
- **Path Traversal Protection**: Stored filenames and image preview requests are canonicalized and verified to remain inside the configured upload root.
- **No Unsolicited External Calls**: Document uploads, text extraction, chunking, and BM25 search run completely offline. External HTTP requests occur only if the user explicitly configures `AiProvider` credentials and submits a question on **Ask Knowledge**.
- **No Committed Secrets**: AI provider credentials are supplied via environment variables or `dotnet user-secrets` and never stored in source files.

## Reporting a Vulnerability

Please report security issues privately through GitHub Security Advisories at:

`https://github.com/anandh-kanaparthy/PRISM/security/advisories`
