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

builder.Services.Configure<StorageOptions>(
    builder.Configuration.GetSection(StorageOptions.SectionName));
builder.Services.Configure<OcrOptions>(
    builder.Configuration.GetSection(OcrOptions.SectionName));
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

builder.Services.AddHttpClient<IAnswerGenerationService, OpenAiCompatibleAnswerService>();
builder.Services.AddScoped<IAskKnowledgeService, AskKnowledgeService>();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<PrismDbContext>();
    await PrismDatabaseMigrator.EnsureInitializedAndMigratedAsync(db);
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
