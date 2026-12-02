# PRISM Demonstration Guide

This guide walks through a complete end-to-end demonstration of **PRISM (Personal Research & Information Synthesis Manager)** from a fresh start without requiring paid APIs or external services.

## 1. Launch PRISM

From the repository root (`C:\Users\DELL\PRISM`):

```powershell
dotnet run --project src/PRISM.Web/PRISM.Web.csproj --launch-profile http
```

Open `http://localhost:5148` in your browser.

## 2. Walkthrough Scenario

1. **Dashboard (`/`)**:
   - Inspect live repository metrics sourced from SQLite (`Total Documents`, `Processed & Indexed`, `Indexed Passages`, `Collection Size`).
   - Observe the **System Runtime Status** card showing `Local BM25 Active`, `Retrieval-Only Fallback` (or your configured AI model), `Image & Scanned PDF OCR` availability, and `SQLite Connected`.
2. **Upload Sample Document (`/Documents`)**:
   - Drag and drop or browse for `samples/PRISM_Sample_Knowledge_Base.txt` (or any `.pdf`, `.docx`, `.txt`, `.png`, `.jpg` file).
   - Click **Upload & Process**.
   - Inspect the Document Inspector to verify `Processed` status and generated passage chunks.
3. **Search (`/Search`)**:
   - Search for `BM25 probabilistic ranking`.
   - Inspect the BM25 relevance score, highlighted `<mark>` terms, matched term badges, and click **Inspect Source** to jump directly to the anchored passage (`#chunk-...`).
4. **Ask Knowledge (`/Ask`) — Answered Question**:
   - Submit: `How does BM25 handle term frequency and document length?`
   - Verify the **Retrieval-Only Evidence** response (or AI-generated answer if configured) and confirm `[Source 1]` matches the **Retrieved Source References** card below.
   - Click **Open Source Passage** to navigate back to the exact chunk in the Document Inspector.
5. **Ask Knowledge (`/Ask`) — Unanswered / Absent Information**:
   - Submit: `What is the quarterly revenue of Mars Space Mining Corp?`
   - Verify PRISM clearly reports that no matching passages were found rather than fabricating an answer or citation.
6. **Verify Persistence Across Restart**:
   - Stop the server (`Ctrl+C`) and start it again with the same `dotnet run` command.
   - Refresh `/` and `/Ask` to confirm documents, chunks, search history, and Q&A history persist in `src/PRISM.Web/App_Data/prism.db`.
7. **Citation Snapshot on Document Deletion**:
   - On `/Documents`, delete a document via the confirmation modal.
   - Return to `/Ask` and observe that previous Q&A citations preserve their document name, page/passage snapshot, and excerpt with a `Source removed from collection` badge instead of breaking or disappearing.
