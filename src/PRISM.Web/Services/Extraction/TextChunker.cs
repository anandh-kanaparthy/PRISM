namespace PRISM.Web.Services.Extraction;

public record TextChunkResult(string Content, int ChunkIndex, int? PageNumber, int WordCount);

public interface ITextChunker
{
    IReadOnlyList<TextChunkResult> ChunkPages(
        IReadOnlyList<ExtractedPage> pages,
        int targetWords = 450,
        int overlapWords = 60);
}

public class TextChunker : ITextChunker
{
    public IReadOnlyList<TextChunkResult> ChunkPages(
        IReadOnlyList<ExtractedPage> pages,
        int targetWords = 450,
        int overlapWords = 60)
    {
        if (targetWords < 50)
        {
            targetWords = 50;
        }

        if (overlapWords < 0 || overlapWords >= targetWords)
        {
            overlapWords = Math.Min(60, targetWords / 5);
        }

        var chunks = new List<TextChunkResult>();
        var chunkIndex = 0;

        foreach (var page in pages)
        {
            if (string.IsNullOrWhiteSpace(page.Text))
            {
                continue;
            }

            var words = page.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0)
            {
                continue;
            }

            if (words.Length <= targetWords + 100)
            {
                chunks.Add(new TextChunkResult(
                    string.Join(' ', words),
                    chunkIndex++,
                    page.PageNumber,
                    words.Length));
                continue;
            }

            var step = Math.Max(1, targetWords - overlapWords);
            for (var start = 0; start < words.Length; start += step)
            {
                var count = Math.Min(targetWords, words.Length - start);
                var slice = new ArraySegment<string>(words, start, count);
                var content = string.Join(' ', slice);

                chunks.Add(new TextChunkResult(
                    content,
                    chunkIndex++,
                    page.PageNumber,
                    count));

                if (start + count >= words.Length)
                {
                    break;
                }
            }
        }

        return chunks;
    }
}
