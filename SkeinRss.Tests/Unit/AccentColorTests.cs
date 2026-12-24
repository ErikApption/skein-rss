using SkeinRss.Services.Feeds;
using SkiaSharp;
namespace SkeinRss.Tests.Unit;

public class AccentColorTests
{
    private static byte[] Png(int size, Action<SKCanvas> draw)
    {
        using var bitmap = new SKBitmap(size, size);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        draw(canvas);
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }

    private static byte[] Square(SKColor background, SKColor? shape = null) => Png(64, c =>
    {
        c.Clear(background);
        if (shape is { } s)
        {
            using var paint = new SKPaint { Color = s };
            c.DrawRect(16, 16, 32, 32, paint);
        }
    });

    private static (double H, double S) HueSat(string hex)
    {
        var color = SKColor.Parse(hex);
        color.ToHsl(out var h, out var s, out _);
        return (h, s);
    }

    [TestCase("#7c3aed", 262)] // purple
    [TestCase("#e60012", 355)] // red
    [TestCase("#107c10", 120)] // green
    public void A_colored_icon_gives_its_color(string hex, int hue)
    {
        var result = AccentColors.Extract(Square(SKColor.Parse(hex)));
        var (h, s) = HueSat(result!);
        Math.Abs(((h - hue + 540) % 360) - 180).Should().BeLessThan(12);
        s.Should().BeGreaterThan(40);
    }

    [Test]
    public void White_and_black_around_a_color_do_not_win()
    {
        var onBlack = AccentColors.Extract(Square(SKColors.Black, SKColor.Parse("#e60012")));
        var onWhite = AccentColors.Extract(Square(SKColors.White, SKColor.Parse("#107c10")));
        HueSat(onBlack!).H.Should().BeInRange(350, 360);
        HueSat(onWhite!).H.Should().BeInRange(110, 130);
    }

    [Test]
    public void The_largest_colored_area_wins_over_a_small_accent()
    {
        var image = Png(64, c =>
        {
            using var big = new SKPaint { Color = SKColor.Parse("#2563eb") };
            using var small = new SKPaint { Color = SKColor.Parse("#e60012") };
            c.DrawRect(0, 0, 64, 40, big);
            c.DrawRect(0, 48, 16, 16, small);
        });
        HueSat(AccentColors.Extract(image)!).H.Should().BeInRange(200, 240);
    }

    [TestCase("#000000")]
    [TestCase("#ffffff")]
    [TestCase("#808080")]
    [TestCase("#00000000")]
    public void Black_white_gray_and_transparent_icons_have_no_color(string hex) =>
        AccentColors.Extract(Square(SKColor.Parse(hex))).Should().BeNull();

    [Test]
    public void Data_that_is_not_an_image_has_no_color() =>
        AccentColors.Extract([1, 2, 3, 4]).Should().BeNull();

    [TestCase("#ffff00")] // yellow: unreadable on white
    [TestCase("#7c3aed")]
    [TestCase("#e60012")]
    [TestCase("#1e3a8a")] // dark blue: unreadable on dark
    [TestCase("#107c10")]
    public void Colors_meet_text_contrast_on_both_themes(string hex)
    {
        var light = AccentColors.ForTheme(hex, dark: false)!;
        var dark = AccentColors.ForTheme(hex, dark: true)!;
        AccentColors.Contrast(light, dark: false).Should().BeGreaterThanOrEqualTo(AccentColors.MinContrast);
        AccentColors.Contrast(dark, dark: true).Should().BeGreaterThanOrEqualTo(AccentColors.MinContrast);
    }

    [Test]
    public void A_color_that_already_reads_well_is_not_changed() =>
        AccentColors.ForTheme("#7c3aed", dark: false).Should().Be("#7c3aed");

    [TestCase(null)]
    [TestCase("")]
    [TestCase("red")]
    [TestCase("#12345")]
    [TestCase("#12345g")]
    [TestCase("#fff;background:url(x)")]
    public void Anything_but_a_hex_color_is_refused(string? value)
    {
        AccentColors.ForTheme(value, dark: false).Should().BeNull();
        AccentColors.CssVariables(value).Should().BeNull();
    }
}
