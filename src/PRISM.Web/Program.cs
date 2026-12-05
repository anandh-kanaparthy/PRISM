using Microsoft.AspNetCore.Http.Features;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PRISM.Web.Data;
using PRISM.Web.Options;
using PRISM.Web.Services.AI;
using PRISM.Web.Services.Documents;
using PRISM.Web.Services.Extraction;
using PRISM.Web.Services.Search;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorPages();
builder.Services.AddDataProtection();

builder.Services.Configure<StorageOptions>(
    builder.Configuration.GetSection(StorageOptions.SectionName));
builder.Services.Configure<OcrOptions>(
    builder.Configuration.GetSection(OcrOptions.SectionName));
builder.Services.Configure<AiSettingsOptions>(
    builder.Configuration.GetSection(AiSettingsOptions.SectionName));
builder.Services.Configure<AiProviderOptions>(
    builder.Configuration.GetSection(AiProviderOptions.SectionName));

builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = 25 * 1024 * 1024;
});

var configuredConnection = builder.Configuration.GetConnectionString("PrismDatabase")
    ?? "Data Source=App_Data/prism.db";
var sqliteBuilder = new SqliteConnectionStringBuilder(configuredConnection);
if (!Path.IsPathRooted(sqliteBuilder.DataSource) && sqliteBuilder.DataSource != ":memory:")
{
    sqliteBuilder.DataSource = Path.GetFullPath(
        Path.Combine(builder.Environment.ContentRootPath, sqliteBuilder.DataSource));
}

var dbDirectory = Path.GetDirectoryName(sqliteBuilder.DataSource);
if (!string.IsNullOrWhiteSpace(dbDirectory))
{
    Directory.CreateDirectory(dbDirectory);
}

builder.Services.AddDbContext<PrismDbContext>(options =>
    options.UseSqlite(sqliteBuilder.ToString()));

builder.Services.AddScoped<IFileValidationService, FileValidationService>();
builder.Services.AddScoped<IPdfTextExtractor, PdfTextExtractor>();
builder.Services.AddScoped<IDocxTextExtractor, DocxTextExtractor>();
builder.Services.AddScoped<IPlainTextExtractor, PlainTextExtractor>();
builder.Services.AddSingleton<IOcrService, TesseractOcrService>();
builder.Services.AddSingleton<ITextChunker, TextChunker>();
builder.Services.AddScoped<IDocumentService, DocumentService>();
builder.Services.AddSingleton<ISearchReranker, LexicalOnlySearchReranker>();
builder.Services.AddScoped<IKnowledgeSearchService, Bm25SearchService>();
builder.Services.AddScoped<ISearchHistoryService, SearchHistoryService>();

builder.Services.AddSingleton<IAiSettingsStore, ProtectedAiSettingsStore>();
builder.Services.AddSingleton<IProviderHealthTracker, ProviderHealthTracker>();
builder.Services.AddHttpClient<GroqProviderAdapter>();
builder.Services.AddHttpClient<GeminiProviderAdapter>();
builder.Services.AddTransient<IAiProviderAdapter>(sp => sp.GetRequiredService<GroqProviderAdapter>());
builder.Services.AddTransient<IAiProviderAdapter>(sp => sp.GetRequiredService<GeminiProviderAdapter>());
builder.Services.AddScoped<IDualProviderAnswerService, DualProviderAnswerService>();
builder.Services.AddScoped<IAnswerGenerationService>(sp => sp.GetRequiredService<IDualProviderAnswerService>());
builder.Services.AddScoped<IAskKnowledgeService, AskKnowledgeService>();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<PrismDbContext>();
    await PrismDatabaseMigrator.EnsureInitializedAndMigratedAsync(db);

    // Safe startup configuration check (never logs secret keys)
    var settingsStore = scope.ServiceProvider.GetRequiredService<IAiSettingsStore>();
    var aiSettings = settingsStore.GetEffectiveSettings();
    var startupLogger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("PRISM.Startup");
    if (aiSettings.ResolvedProvider.HasValue)
    {
        var activeCfg = aiSettings.ResolvedProvider == AiProviderKind.Groq ? aiSettings.Groq : aiSettings.Gemini;
        startupLogger.LogInformation(
            "AI synthesis active: {Provider} ({Model}) via {KeySource}.",
            activeCfg.Kind,
            activeCfg.Model,
            activeCfg.KeySource);
    }
    else
    {
        startupLogger.LogInformation(
            "AI synthesis is not yet configured (Selection={Selection}). Grounded evidence retrieval remains active.",
            aiSettings.ActiveSelection);
    }
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.Use(async (context, next) =>
{
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "same-origin";
    context.Response.Headers["X-Frame-Options"] = "SAMEORIGIN";
    await next();
});

app.UseStaticFiles();
app.UseRouting();
app.UseAuthorization();

app.MapGet("/documents/{id:int}/preview", async (
    int id,
    IDocumentService documentService,
    HttpContext httpContext,
    CancellationToken cancellationToken) =>
{
    var preview = await documentService.OpenImagePreviewAsync(id, cancellationToken);
    if (preview is null)
    {
        return Results.NotFound();
    }

    httpContext.Response.Headers.XContentTypeOptions = "nosniff";
    return Results.File(preview.Value.Stream, preview.Value.ContentType);
});

app.MapRazorPages();

app.Run();
