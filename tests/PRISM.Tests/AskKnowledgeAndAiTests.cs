using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using PRISM.Tests.TestHelpers;
using PRISM.Web.Models;
using PRISM.Web.Options;
using PRISM.Web.Services.AI;
using PRISM.Web.Services.Documents;
using PRISM.Web.Services.Extraction;
using PRISM.Web.Services.Search;

namespace PRISM.Tests;

public class AskKnowledgeAndAiTests
{
    [Fact]
    public void AiProviderConfiguration_DetectsMissingAndValidConfigs()
    {
        var unconfigured = new OpenAiCompatibleAnswerService(
            new HttpClient(),
            Microsoft.Extensions.Options.Options.Create(new AiProviderOptions
            {
                Enabled = true,
                BaseUrl = "",
                Model = "",
                ApiKey = ""
            }));
        Assert.False(unconfigured.IsAiConfigured());
        Assert.Null(unconfigured.ConfiguredModelName);

        var placeholderKey = new OpenAiCompatibleAnswerService(
            new HttpClient(),
            Microsoft.Extensions.Options.Options.Create(new AiProviderOptions
            {
                Enabled = true,
                BaseUrl = "https://api.openai.com/v1",
                Model = "gpt-4o-mini",
                ApiKey = "YOUR_API_KEY_HERE"
            }));
        Assert.False(placeholderKey.IsAiConfigured());

        var valid = new OpenAiCompatibleAnswerService(
            new HttpClient(),
            Microsoft.Extensions.Options.Options.Create(new AiProviderOptions
            {
                Enabled = true,
                BaseUrl = "https://api.openai.com/v1",
                Model = "gpt-4o-mini",
                ApiKey = "test-key-value"
            }));
        Assert.True(valid.IsAiConfigured());
        Assert.Equal("gpt-4o-mini", valid.ConfiguredModelName);
    }

    [Fact]
    public async Task AskKnowledge_RetrievesGenuineSourcesAndFallsBackWhenNoAiConfigured()
    {
        using var env = new TempPrismEnvironment();
        var storageOptions = Microsoft.Extensions.Options.Options.Create(new StorageOptions
        {
            UploadDirectory = env.UploadDirectory,
            MaxFileSizeBytes = 10 * 1024 * 1024
        });
        var docService = new DocumentService(
            env.DbContext,
            new FileValidationService(storageOptions),
            new PdfTextExtractor(),
            new DocxTextExtractor(),
            new PlainTextExtractor(),
            new TesseractOcrService(Microsoft.Extensions.Options.Options.Create(new OcrOptions { Enabled = false })),
            new TextChunker(),
            storageOptions,
            env.WebHostEnvironment);

        var pdfPath = env.CreateSamplePdf(
            "operating_systems.pdf",
            "Virtual memory separates logical memory perceived by processes from physical RAM.",
            "Page tables translate virtual page numbers into physical frame numbers.");

        await using (var s = File.OpenRead(pdfPath))
        {
            await docService.UploadAndProcessAsync("operating_systems.pdf", s, s.Length);
        }

        var aiOptions = Microsoft.Extensions.Options.Options.Create(new AiProviderOptions
        {
            Enabled = false
        });
        var searchService = new Bm25SearchService(env.DbContext);
        var answerService = new OpenAiCompatibleAnswerService(new HttpClient(), aiOptions);
        var askService = new AskKnowledgeService(env.DbContext, searchService, answerService, aiOptions);

        var response = await askService.AskAsync("How do page tables work with virtual memory?");

        Assert.True(response.Success);
        Assert.NotNull(response.Entry);
        Assert.Equal(AnswerMode.RetrievalOnly, response.Entry!.AnswerMode);
        Assert.Contains("Grounded evidence summary", response.Entry.Answer);
        Assert.NotEmpty(response.Entry.Sources);
        Assert.All(response.Entry.Sources, src =>
        {
            Assert.Equal("operating_systems.pdf", src.DocumentName);
            Assert.True(src.PageNumber is 1 or 2);
            Assert.True(src.DocumentChunkId > 0);
        });

        // Verify persisted in SQLite
        var savedHistory = await env.DbContext.QueryHistories
            .Include(q => q.Sources)
            .FirstOrDefaultAsync();
        Assert.NotNull(savedHistory);
        Assert.Equal(response.Entry.Sources.Count, savedHistory!.Sources.Count);
    }

    [Fact]
    public async Task OpenAiCompatibleAnswerService_UsesConfiguredMockEndpointAndFallsBackOnError()
    {
        var passages = new[]
        {
            new RetrievedPassage(1, 10, 1, "notes.txt", 0, null, 2.5, "PRISM uses BM25 ranking locally.")
        };

        // Success mock
        var successHandler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"choices":[{"message":{"content":"PRISM ranks passages locally using BM25 [Source 1]."}}]}""",
                Encoding.UTF8,
                "application/json")
        });

        var options = Microsoft.Extensions.Options.Options.Create(new AiProviderOptions
        {
            Enabled = true,
            BaseUrl = "https://example.invalid/v1",
            Model = "demo-model",
            ApiKey = "demo-secret"
        });

        var successService = new OpenAiCompatibleAnswerService(new HttpClient(successHandler), options);
        var aiResult = await successService.GenerateAnswerAsync("What ranking does PRISM use?", passages);
        Assert.Equal(AnswerMode.AiGenerated, aiResult.Mode);
        Assert.Equal("demo-model", aiResult.ModelUsed);
        Assert.Contains("[Source 1]", aiResult.Answer);

        // Failure mock -> clean fallback
        var failHandler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var failService = new OpenAiCompatibleAnswerService(new HttpClient(failHandler), options);
        var fallbackResult = await failService.GenerateAnswerAsync("What ranking does PRISM use?", passages);
        Assert.Equal(AnswerMode.RetrievalOnly, fallbackResult.Mode);
        Assert.Null(fallbackResult.ModelUsed);
        Assert.Contains("HTTP 401", fallbackResult.Answer);

        // Malformed JSON mock -> clean fallback
        var badJsonHandler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{not-json", Encoding.UTF8, "application/json")
        });
        var badJsonService = new OpenAiCompatibleAnswerService(new HttpClient(badJsonHandler), options);
        var badJsonResult = await badJsonService.GenerateAnswerAsync("What ranking does PRISM use?", passages);
        Assert.Equal(AnswerMode.RetrievalOnly, badJsonResult.Mode);
        Assert.Contains("invalid JSON", badJsonResult.Answer);
    }

    [Fact]
    public void CitationValidator_FlagsOutOfRangeSourceCitations()
    {
        var check = CitationValidator.ValidateAndSanitize(
            "Confirmed by [Source 1], whereas [Source 7] does not exist.",
            availableSourceCount: 2);

        Assert.True(check.HadInvalidCitations);
        Assert.Contains(7, check.InvalidSourceNumbers);
        Assert.Contains("[Source 1]", check.ValidatedAnswer);
        Assert.DoesNotContain("[Source 7]", check.ValidatedAnswer);
        Assert.Contains("[Unverified Source]", check.ValidatedAnswer);
    }

    [Fact]
    public async Task AskKnowledge_NoResultAndDeletedDocumentPreserveIntegrity()
    {
        using var env = new TempPrismEnvironment();
        var storageOptions = Microsoft.Extensions.Options.Options.Create(new StorageOptions
        {
            UploadDirectory = env.UploadDirectory,
            MaxFileSizeBytes = 10 * 1024 * 1024
        });
        var docService = new DocumentService(
            env.DbContext,
            new FileValidationService(storageOptions),
            new PdfTextExtractor(),
            new DocxTextExtractor(),
            new PlainTextExtractor(),
            new TesseractOcrService(Microsoft.Extensions.Options.Options.Create(new OcrOptions { Enabled = false })),
            new TextChunker(),
            storageOptions,
            env.WebHostEnvironment);

        var txtPath = env.CreateSampleTxt("leave_policy.txt", "Employees receive 24 days of paid annual leave per calendar year.");
        await using (var s = File.OpenRead(txtPath))
        {
            await docService.UploadAndProcessAsync("leave_policy.txt", s, s.Length);
        }

        var aiOptions = Microsoft.Extensions.Options.Options.Create(new AiProviderOptions { Enabled = false });
        var askService = new AskKnowledgeService(
            env.DbContext,
            new Bm25SearchService(env.DbContext),
            new OpenAiCompatibleAnswerService(new HttpClient(), aiOptions),
            aiOptions);

        // 1. Question with absent answer
        var absent = await askService.AskAsync("What is the Mars mining budget?");
        Assert.True(absent.Success);
        Assert.Empty(absent.Entry!.Sources);
        Assert.Contains("No matching passages were found", absent.Entry.Answer);

        // 2. Question with answer, then delete source document -> snapshot citation must remain!
        var answered = await askService.AskAsync("How many days of annual leave do employees receive?");
        Assert.True(answered.Success);
        var src = Assert.Single(answered.Entry!.Sources);
        Assert.True(src.IsSourceAvailable);
        Assert.Equal("leave_policy.txt", src.DocumentName);

        var docId = src.DocumentId;
        Assert.True(await docService.DeleteAsync(docId));

        var history = await askService.GetRecentHistoryAsync();
        var savedEntry = history.First(h => h.Id == answered.Entry.Id);
        var preservedSrc = Assert.Single(savedEntry.Sources);
        Assert.False(preservedSrc.IsSourceAvailable);
        Assert.Null(preservedSrc.DocumentChunkId);
        Assert.Equal("leave_policy.txt", preservedSrc.DocumentName);
        Assert.Contains("24 days of paid annual leave", preservedSrc.Excerpt);
    }

    [Fact]
    public async Task AskKnowledge_QuestionAboutPrismExcludesWeakUnrelatedCompanyPolicyNoise()
    {
        using var env = new TempPrismEnvironment();
        var storageOptions = Microsoft.Extensions.Options.Options.Create(new StorageOptions
        {
            UploadDirectory = env.UploadDirectory,
            MaxFileSizeBytes = 10 * 1024 * 1024
        });
        var docService = new DocumentService(
            env.DbContext,
            new FileValidationService(storageOptions),
            new PdfTextExtractor(),
            new DocxTextExtractor(),
            new PlainTextExtractor(),
            new TesseractOcrService(Microsoft.Extensions.Options.Options.Create(new OcrOptions { Enabled = false })),
            new TextChunker(),
            storageOptions,
            env.WebHostEnvironment);

        var prismDoc = env.CreateSampleTxt(
            "PRISM KNOWLEDGE DOCUMENT.txt",
            "PRISM is an AI-powered document intelligence hub built with .NET 8 and SQLite. Its document intelligence workflow handles upload, extraction, chunking, BM25 indexing, and Gemini synthesis.");
        var policyDoc = env.CreateSampleTxt(
            "COMPANY POLICY.txt",
            "COMPANY POLICY DOCUMENT. Employees receive 18 days of paid annual leave and must submit requests 3 working days in advance.");

        await using (var s1 = File.OpenRead(prismDoc)) await docService.UploadAndProcessAsync("PRISM KNOWLEDGE DOCUMENT.txt", s1, s1.Length);
        await using (var s2 = File.OpenRead(policyDoc)) await docService.UploadAndProcessAsync("COMPANY POLICY.txt", s2, s2.Length);

        var aiOptions = Microsoft.Extensions.Options.Options.Create(new AiProviderOptions { Enabled = false });
        var askService = new AskKnowledgeService(
            env.DbContext,
            new Bm25SearchService(env.DbContext),
            new OpenAiCompatibleAnswerService(new HttpClient(), aiOptions),
            aiOptions);

        var prismQuery = await askService.AskAsync("What is PRISM, what are its main capabilities, and how does its document intelligence workflow operate?");
        Assert.True(prismQuery.Success);
        var onlyPrismSource = Assert.Single(prismQuery.Entry!.Sources);
        Assert.Equal("PRISM KNOWLEDGE DOCUMENT.txt", onlyPrismSource.DocumentName);

        var policyQuery = await askService.AskAsync("Summarize the company policies documented in my uploaded Company Policy document.");
        Assert.True(policyQuery.Success);
        var onlyPolicySource = Assert.Single(policyQuery.Entry!.Sources);
        Assert.Equal("COMPANY POLICY.txt", onlyPolicySource.DocumentName);

        var absentQuery = await askService.AskAsync("What is the exact capital city of Atlantis according to my documents?");
        Assert.True(absentQuery.Success);
        Assert.Empty(absentQuery.Entry!.Sources);
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_responder(request));
    }
}
