using Jint.Browser;

namespace Documentation.Samples;

public static class BrowserSamples
{
    public static async Task BrowserLandingPage()
    {
        #region docs:package-browser-first-page

        await using var browser = new Browser();
        var page = await browser.NewPageAsync();

        await page.NavigateAsync("https://example.org/");
        Console.WriteLine(await page.MarkdownAsync());

        #endregion
    }

    public static async Task BrowserTextMeasurer()
    {
        #region docs:browser-text-measurer

        await using var browser = new Browser(new BrowserOptions
        {
            TextMeasurer = new FixedWidthMeasurer(),
        });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<a href='/' id=home>Home</a>");

        Console.WriteLine((await page.BoundingBoxAsync("#home"))?.Width); // 38.4

        #endregion
    }

    #region docs:browser-text-measurer-class

    public sealed class FixedWidthMeasurer : TextMeasurer
    {
        public override TextSize Measure(ReadOnlySpan<TextRun> runs, double availableWidth)
        {
            double widest = 0, line = 0, word = 0, space = 0, lineHeight = 0;
            var lines = 1;
            foreach (var run in runs)
            {
                var advance = run.Style.FontSize * 0.6;
                lineHeight = Math.Max(lineHeight, run.Style.FontSize * 1.2);
                foreach (var character in run.Text)
                {
                    if (character is ' ' or '\t' or '\r' or '\n')
                    {
                        EndWord();
                        space = advance;
                    }
                    else
                    {
                        word += advance;
                    }
                }
            }

            EndWord();
            return new TextSize(widest, lines * lineHeight);

            void EndWord()
            {
                if (word == 0) return;
                if (line > 0 && line + space + word > availableWidth)
                {
                    lines++;
                    line = 0;
                }

                line += (line > 0 ? space : 0) + word;
                widest = Math.Max(widest, line);
                word = 0;
            }
        }
    }

    #endregion
}
