using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using PRISM.Web.Data;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace PRISM.Tests.TestHelpers;

public sealed class TempPrismEnvironment : IDisposable
{
    public string RootDirectory { get; }
    public string UploadDirectory { get; }
    public string DatabasePath { get; }
    public PrismDbContext DbContext { get; }
    public IWebHostEnvironment WebHostEnvironment { get; }

    public TempPrismEnvironment()
    {
        RootDirectory = Path.Combine(Path.GetTempPath(), "PRISM_Tests_" + Guid.NewGuid().ToString("N"));
        UploadDirectory = Path.Combine(RootDirectory, "Uploads");
        Directory.CreateDirectory(RootDirectory);
        Directory.CreateDirectory(UploadDirectory);

        DatabasePath = Path.Combine(RootDirectory, "test_prism.db");
        var options = new DbContextOptionsBuilder<PrismDbContext>()
            .UseSqlite($"Data Source={DatabasePath}")
            .Options;

        DbContext = new PrismDbContext(options);
        DbContext.Database.EnsureCreated();
        WebHostEnvironment = new FakeWebHostEnvironment(RootDirectory);
    }

    public string CreateSamplePdf(string fileName, params string[] pageTexts)
    {
        var path = Path.Combine(RootDirectory, fileName);
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);

        foreach (var text in pageTexts)
        {
            var page = builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
            var y = 760.0;
            foreach (var line in text.Split('\n'))
            {
                page.AddText(line.Trim(), 12, new PdfPoint(36, y), font);
                y -= 18;
            }
        }

        File.WriteAllBytes(path, builder.Build());
        return path;
    }

    public string CreateSampleDocx(string fileName, params string[] paragraphs)
    {
        var path = Path.Combine(RootDirectory, fileName);
        using (var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document))
        {
            var mainPart = doc.AddMainDocumentPart();
            mainPart.Document = new Document(new Body());
            var body = mainPart.Document.Body!;

            foreach (var text in paragraphs)
            {
                body.AppendChild(new Paragraph(new Run(new Text(text))));
            }

            mainPart.Document.Save();
        }
        return path;
    }

    public string CreateSampleTxt(string fileName, string content)
    {
        var path = Path.Combine(RootDirectory, fileName);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        DbContext.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(RootDirectory))
        {
            try
            {
                Directory.Delete(RootDirectory, recursive: true);
            }
            catch
            {
                // Ignore transient file lock cleanup in temp folder
            }
        }
    }

    private sealed class FakeWebHostEnvironment : IWebHostEnvironment
    {
        public FakeWebHostEnvironment(string contentRootPath)
        {
            ContentRootPath = contentRootPath;
            WebRootPath = Path.Combine(contentRootPath, "wwwroot");
            ContentRootFileProvider = new NullFileProvider();
            WebRootFileProvider = new NullFileProvider();
        }

        public string ApplicationName { get; set; } = "PRISM.Tests";
        public IFileProvider WebRootFileProvider { get; set; }
        public string WebRootPath { get; set; }
        public string EnvironmentName { get; set; } = "Testing";
        public string ContentRootPath { get; set; }
        public IFileProvider ContentRootFileProvider { get; set; }
    }
}
