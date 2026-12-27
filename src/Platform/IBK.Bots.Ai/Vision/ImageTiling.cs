namespace IBK.Bots.Ai.Vision;

/// <summary>One horizontal band of a tall receipt image (full width, <see cref="Height"/> rows starting at <see cref="Top"/>).</summary>
internal readonly record struct ImageTile(int Top, int Height);

/// <summary>
/// Long receipts photographed as one tall image lose small print twice (the invoice profile never tiles): Tesseract handles very tall pages poorly and
/// vision models downscale the long side. Splitting into overlapping bands keeps every line legible.
/// </summary>
internal static class ImageTiling
{
    /// <summary>Returns the bands to cut; a single band covering the whole image when tiling is not needed.</summary>
    public static IReadOnlyList<ImageTile> Compute(
        int width,
        int height,
        double tileWhenAspectAbove,
        int overlapPercent,
        int maxTiles)
    {
        if (width <= 0 || height <= 0)
        {
            return [new ImageTile(0, Math.Max(height, 0))];
        }

        double aspect = (double)height / width;
        if (tileWhenAspectAbove <= 0 || aspect <= tileWhenAspectAbove || maxTiles < 2)
        {
            return [new ImageTile(0, height)];
        }

        // Aim for bands roughly twice as tall as wide — comfortably inside what OCR and vision models handle well.
        int tileCount = Math.Clamp((int)Math.Ceiling(aspect / 2.0), 2, maxTiles);
        double overlapFraction = Math.Clamp(overlapPercent, 0, 50) / 100d;

        // tileCount bands of height h with (tileCount - 1) overlaps of size h * overlap cover the image exactly:
        // height = tileCount * h - (tileCount - 1) * h * overlap.
        double tileHeight = height / (tileCount - (tileCount - 1) * overlapFraction);
        double step = tileHeight * (1 - overlapFraction);

        List<ImageTile> tiles = new(tileCount);
        for (int index = 0; index < tileCount; index++)
        {
            int top = (int)Math.Round(index * step);
            int bottom = index == tileCount - 1 ? height : (int)Math.Round(index * step + tileHeight);
            tiles.Add(new ImageTile(top, Math.Max(1, bottom - top)));
        }

        return tiles;
    }

    /// <summary>
    /// Joins OCR text of consecutive tiles, dropping the lines at the start of a tile that already appeared at the end of
    /// the previous one (the overlap region). Matching is whitespace-insensitive to survive slightly different segmentation.
    /// </summary>
    public static string MergeTexts(IReadOnlyList<string?> tileTexts, int maxOverlapLines = 12)
    {
        List<string> merged = [];
        foreach (string? tileText in tileTexts)
        {
            string[] lines = (tileText ?? string.Empty)
                .Split('\n')
                .Select(line => line.TrimEnd('\r'))
                .ToArray();

            int skip = 0;
            if (merged.Count > 0)
            {
                skip = FindOverlap(merged, lines, maxOverlapLines);
            }

            merged.AddRange(lines.Skip(skip));
        }

        return string.Join(Environment.NewLine, merged).Trim();
    }

    /// <summary>Number of leading lines of <paramref name="next"/> that repeat the end of <paramref name="merged"/>.</summary>
    private static int FindOverlap(List<string> merged, string[] next, int maxOverlapLines)
    {
        string[] tail = merged
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .TakeLast(maxOverlapLines)
            .Select(Normalize)
            .ToArray();

        int[] headIndices = next
            .Select((line, index) => (line, index))
            .Where(pair => !string.IsNullOrWhiteSpace(pair.line))
            .Take(maxOverlapLines)
            .Select(pair => pair.index)
            .ToArray();
        string[] head = headIndices.Select(index => Normalize(next[index])).ToArray();

        // Longest run of leading non-empty lines of `next` that equals a suffix of the merged text.
        for (int length = Math.Min(tail.Length, head.Length); length > 0; length--)
        {
            bool matches = true;
            for (int offset = 0; offset < length && matches; offset++)
            {
                matches = tail[tail.Length - length + offset] == head[offset];
            }

            // A single repeated line must carry real content: separators ("----", "***") and lone digits repeat by chance.
            if (matches && (length > 1 || (head[0].Length > 3 && head[0].Any(char.IsLetterOrDigit))))
            {
                return headIndices[length - 1] + 1;
            }
        }

        return 0;
    }

    private static string Normalize(string line) =>
        string.Concat(line.Where(character => !char.IsWhiteSpace(character))).ToUpperInvariant();
}
