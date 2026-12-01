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
        Assert.Contains("Retrieval-only", response.Entry.Answer);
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
