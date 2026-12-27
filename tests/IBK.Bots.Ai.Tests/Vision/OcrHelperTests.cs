using IBK.Bots.Ai.Vision;

namespace IBK.Bots.Ai.Tests.Vision;

/// <summary>The pure parts of the pipeline, moved from the lifted Expenses tests with the code they test (plan/11 §5).</summary>
public sealed class TesseractTsvParserTests
{
    private const string Header = "level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext";

    [Fact]
    public void RebuildsLinesAndParagraphsAndAveragesWordConfidence()
    {
        string tsv = string.Join(
            "\n",
            Header,
            "1\t1\t0\t0\t0\t0\t0\t0\t800\t1200\t-1\t",
            "2\t1\t1\t0\t0\t0\t10\t10\t700\t100\t-1\t",
            "5\t1\t1\t1\t1\t1\t10\t10\t120\t30\t91.5\tЦемент",
            "5\t1\t1\t1\t1\t2\t140\t10\t80\t30\t88.5\tМ500",
            "5\t1\t1\t1\t2\t1\t10\t50\t120\t30\t70\t1850,00",
            "5\t1\t1\t1\t2\t2\t140\t50\t20\t30\t-1\t",
            "5\t1\t2\t1\t1\t1\t10\t200\t120\t30\t60\tСУМА",
            "5\t1\t2\t1\t1\t2\t140\t200\t120\t30\t50\t1850,00");

        TesseractTsvPage page = TesseractTsvParser.Parse(tsv);

        Assert.Equal(["Цемент М500", "1850,00", "", "СУМА 1850,00"], page.Text.Split(Environment.NewLine));
        Assert.Equal(5, page.WordCount);
        Assert.Equal(72.0, page.MeanWordConfidence);
    }

    [Fact]
    public void EmptyOrMalformedOutputYieldsAnEmptyPage()
    {
        Assert.Equal(TesseractTsvPage.Empty, TesseractTsvParser.Parse(null));
        Assert.Equal(TesseractTsvPage.Empty, TesseractTsvParser.Parse("garbage without tabs"));
        Assert.Null(TesseractTsvParser.Parse(Header + "\n1\t1\t0\t0\t0\t0\t0\t0\t800\t1200\t-1\t").MeanWordConfidence);
    }
}

public sealed class TesseractOrientationParserTests
{
    [Theory]
    [InlineData("Page number: 0\nOrientation in degrees: 90\nRotate: 270\nOrientation confidence: 10.33\nScript: Cyrillic\n", 270, 10.33, 270)]
    [InlineData("Orientation in degrees: 180\r\nRotate: 180\r\nOrientation confidence: 11.12\r\n", 180, 11.12, 180)]
    [InlineData("Orientation in degrees: 0\nRotate: 0\nOrientation confidence: 12.47\n", 0, 12.47, 0)]
    [InlineData("Orientation in degrees: 270\nRotate: 90\nOrientation confidence: 0.27\n", 90, 0.27, 0)]
    public void ParsesRotationAndAppliesTheConfidenceThreshold(string output, int rotate, double confidence, int applied)
    {
        TesseractOrientation orientation = TesseractOrientationParser.Parse(output);

        Assert.Equal(rotate, orientation.RotateDegrees);
        Assert.Equal(confidence, orientation.Confidence);
        Assert.Equal(applied, orientation.RotationToApply(DocumentProfile.MinimumOrientationConfidence));
    }

    [Fact]
    public void UnparseableOutputMeansUpright()
    {
        Assert.Equal(TesseractOrientation.Upright, TesseractOrientationParser.Parse("Too few characters. Skipping this page"));
        Assert.Equal(TesseractOrientation.Upright, TesseractOrientationParser.Parse(null));
    }
}

public sealed class ImageTilingTests
{
    [Fact]
    public void WideOrModeratelyTallImagesAreNotTiled()
    {
        Assert.Equal([new ImageTile(0, 1200)], ImageTiling.Compute(800, 1200, 2.5, 10, 3));
        Assert.Equal([new ImageTile(0, 2000)], ImageTiling.Compute(800, 2000, 2.5, 10, 3));
        Assert.Equal([new ImageTile(0, 3000)], ImageTiling.Compute(800, 3000, 2.5, 10, maxTiles: 1));

        // The invoice profile never tiles, however tall the page.
        Assert.Equal([new ImageTile(0, 9000)], ImageTiling.Compute(800, 9000, DocumentProfile.Invoice.TileWhenAspectAbove, 0, DocumentProfile.Invoice.MaxTiles));
    }

    [Fact]
    public void TallReceiptsAreCutIntoOverlappingBandsThatCoverTheImage()
    {
        IReadOnlyList<ImageTile> tiles = ImageTiling.Compute(800, 2400, 2.5, 10, 3);

        Assert.Equal(2, tiles.Count);
        Assert.Equal(0, tiles[0].Top);
        Assert.Equal(2400, tiles[^1].Top + tiles[^1].Height);

        int overlap = tiles[0].Top + tiles[0].Height - tiles[1].Top;
        Assert.InRange(overlap, (int)(tiles[0].Height * 0.09), (int)(tiles[0].Height * 0.11));
    }

    [Fact]
    public void VeryTallReceiptsAreCappedAtMaxTiles()
    {
        IReadOnlyList<ImageTile> tiles = ImageTiling.Compute(600, 6000, 2.5, 10, 3);

        Assert.Equal(3, tiles.Count);
        Assert.Equal(6000, tiles[^1].Top + tiles[^1].Height);
        for (int index = 1; index < tiles.Count; index++)
        {
            Assert.True(tiles[index].Top < tiles[index - 1].Top + tiles[index - 1].Height, "bands must overlap");
        }
    }

    [Fact]
    public void MergeDropsLinesRepeatedInTheOverlap()
    {
        string merged = ImageTiling.MergeTexts(
        [
            "БУДМАРКЕТ\nЦемент М500 1850,00\nГвіздки 320,50\nФарба біла 1245,00",
            "Гвіздки  320,50\nФарба біла 1245,00\nСтрічка 90,00\nСУМА 3505,50",
            "СУМА 3505,50\nДякуємо!"
        ]);

        Assert.Equal(
            ["БУДМАРКЕТ", "Цемент М500 1850,00", "Гвіздки 320,50", "Фарба біла 1245,00", "Стрічка 90,00", "СУМА 3505,50", "Дякуємо!"],
            merged.Split(Environment.NewLine));
    }

    [Fact]
    public void MergeKeepsEverythingWhenTilesDoNotOverlapAndIgnoresShortSeparators()
    {
        string merged = ImageTiling.MergeTexts(["A 1,00\n----", "----\nB 2,00"]);

        Assert.Equal(["A 1,00", "----", "----", "B 2,00"], merged.Split(Environment.NewLine));
        Assert.Equal("only", ImageTiling.MergeTexts(["only"]));
        Assert.Equal(string.Empty, ImageTiling.MergeTexts([null, ""]));
    }
}

public sealed class OcrTotalParserTests
{
    [Fact]
    public void FindsTheGrandTotalAndIgnoresVatCashAndChangeLines()
    {
        const string text = """
            Цемент М500 25кг 1 850,00
            Гвіздки 320,50
            СУМА 2170,50
            ПДВ А 20% 361,75
            Готівка 2500,00
            Решта 329,50
            """;

        Assert.Equal(2170.50m, OcrTotalParser.TryParseTotal(text));
        Assert.Equal(6, OcrTotalParser.CountPriceLikeLines(text));
    }

    [Theory]
    [InlineData("ВСЬОГО: 1245.00", 1245.00)]
    [InlineData("РАЗОМ ДО СПЛАТИ 99,90 грн", 99.90)]
    [InlineData("ИТОГО 3 505,50", 3505.50)]
    [InlineData("TOTAL                 12.30", 12.30)]
    [InlineData("СУМА\n4000,00", 4000.00)]
    [InlineData("ВСЬОГО ПОЗИЦІЙ: 5\nГотівка 2000,00", null)]
    [InlineData("СУМА ПДВ 20% 200,00\nСУМА ЗНИЖКИ 50,00", null)]
    [InlineData("Цемент 1850,00\nДякуємо за покупку", null)]
    [InlineData("", null)]
    public void HandlesLabelVariants(string text, double? expected)
    {
        decimal? total = OcrTotalParser.TryParseTotal(text);

        Assert.Equal(expected is null ? null : (decimal)expected.Value, total);
    }

    [Fact]
    public void TakesTheLargestCandidateWhenSeveralTotalLinesExist()
    {
        Assert.Equal(3505.50m, OcrTotalParser.TryParseTotal("СУМА 1850,00\nСУМА 3505,50"));
    }
}

public sealed class TextQualityTests
{
    private const string ReceiptText = """
        БУДМАРКЕТ ТОВ
        Цемент М500 25кг x10
        1 850,00
        Гвіздки 100мм 5кг
        320,50
        Фарба біла 10л 1245,00
        --------------------------
        СУМА 3415,50
        ПДВ А 20% 569,25
        Готівка 4000,00
        Решта 584,50
        """;

    [Fact]
    public void TheReceiptRuleUsesConfidencePriceLinesAndTheTotalLine()
    {
        TextQuality strong = TextQualityEvaluator.Evaluate(ReceiptText, DocumentProfile.Receipt, meanConfidence: 78.5);
        Assert.True(strong.IsUsable);
        Assert.Equal(78.5, strong.MeanConfidence);
        Assert.Equal(7, strong.PriceLikeLines);
        Assert.Equal(3415.50m, strong.Total);

        Assert.False(TextQualityEvaluator.Evaluate(ReceiptText, DocumentProfile.Receipt, meanConfidence: 42).IsUsable);

        TextQuality noTotal = TextQualityEvaluator.Evaluate("Цемент М500 25кг 1850,00\nГвіздки 320,50\nФарба 1245,00\nДякуємо за покупку", DocumentProfile.Receipt, 90);
        Assert.False(noTotal.IsUsable);
        Assert.Null(noTotal.Total);

        Assert.False(TextQualityEvaluator.Evaluate("БУДМАРКЕТ Цемент та інші товари СУМА 3415,50", DocumentProfile.Receipt, 90).IsUsable);
        Assert.False(TextQualityEvaluator.Evaluate("Цемент мішки грн", DocumentProfile.Receipt, 90).IsUsable);
    }

    [Fact]
    public void TheInvoiceRuleWantsThreeRowsWithTwoNumbersEach()
    {
        const string table = """
            ВИДАТКОВА НАКЛАДНА № РН-4512 від 05.08.2026
            Цемент ПЦ І-500, мішок 25 кг   шт   40   215,00   8600,00
            Арматура А500С Ø12             м   200    38,50   7700,00
            Суміш ЦПС М150, 25 кг          шт   20    95,00   1900,00
            Разом                                             18200,00
            """;

        TextQuality usable = TextQualityEvaluator.Evaluate(table, DocumentProfile.Invoice, meanConfidence: 66);
        Assert.True(usable.IsUsable);
        Assert.True(usable.TableRows >= 3, $"table rows {usable.TableRows}");

        // Two rows read, the rest lost: a table that did not survive OCR.
        TextQuality weak = TextQualityEvaluator.Evaluate("Цемент ПЦ І-500 шт 40 215,00\nАрматура м 200 38,50\nРазом 18200,00", DocumentProfile.Invoice, 66);
        Assert.False(weak.IsUsable);

        // A receipt without a total is fine for an invoice profile — the rule differs per document.
        Assert.False(DocumentProfile.Invoice.RequireTotalLine);
    }
}

public sealed class DocumentProfileTests
{
    [Fact]
    public void ProfilesAreFoundByCodeAndUnknownOnesAreRefused()
    {
        Assert.Same(DocumentProfile.Receipt, DocumentProfile.For("receipt"));
        Assert.Same(DocumentProfile.Invoice, DocumentProfile.For("invoice"));
        Assert.Throws<ArgumentException>(() => DocumentProfile.For("passport"));
    }

    [Fact]
    public void ConfigurationOverridesTheFallbackOnlyWhenItSaysSomething()
    {
        Core.Abstractions.Configuration.VisionOptions options = new();
        Assert.Equal(ImageFallbackMode.WhenOcrLooksWeak, DocumentProfile.Receipt.Fallback(options));
        Assert.Equal(ImageFallbackMode.Always, DocumentProfile.Invoice.Fallback(options));

        options.ReceiptImageFallbackMode = "always";
        options.InvoiceImageFallbackMode = "Never";
        Assert.Equal(ImageFallbackMode.Always, DocumentProfile.Receipt.Fallback(options));
        Assert.Equal(ImageFallbackMode.Never, DocumentProfile.Invoice.Fallback(options));
    }

    [Fact]
    public void ThePhotoGateAppliesConservativeThresholds()
    {
        Assert.Null(PhotoQualityGate.Evaluate(0.70, 0.0100));
        Assert.Null(PhotoQualityGate.Evaluate(0.14, 0.0104)); // dark but readable
        Assert.Null(PhotoQualityGate.Evaluate(0.70, 0.0059)); // the "hard" synthetic receipt
        Assert.Equal(Core.Abstractions.Ai.VisionCodes.PhotoTooDark, PhotoQualityGate.Evaluate(0.05, 0.0100));
        Assert.Equal(Core.Abstractions.Ai.VisionCodes.PhotoBlurry, PhotoQualityGate.Evaluate(0.70, 0.0030));
    }
}
