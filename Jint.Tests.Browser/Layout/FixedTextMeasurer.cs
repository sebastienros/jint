#nullable enable

using System.Globalization;
using Jint.Browser;

namespace Jint.Tests.Browser.Layout;

/// <summary>
/// A measurer without a font: a character is half its font size wide, or five eighths of it in bold, so 8px and 10px at
/// 16px, and a line is 20px high. It collapses white space and breaks lines at spaces.
/// </summary>
internal sealed class FixedTextMeasurer : TextMeasurer
{
    /// <summary>What it was asked, in order.</summary>
    internal List<(TextRun[] Runs, double Available)> Calls { get; } = [];

    /// <summary>Answers instead of the measurer when set.</summary>
    internal Func<TextSize>? Answer { get; set; }

    public override TextSize Measure(ReadOnlySpan<TextRun> runs, double availableWidth)
    {
        Calls.Add((runs.ToArray(), availableWidth));
        if (Answer is not null)
        {
            return Answer();
        }

        double widest = 0, line = 0, word = 0, space = 0;
        var lines = 1;
        foreach (var run in runs)
        {
            var collapses = run.Style.WhiteSpace is "normal" or "nowrap" or "pre-line";
            var wraps = run.Style.WhiteSpace is not ("nowrap" or "pre");
            var weight = double.Parse(run.Style.FontWeight, CultureInfo.InvariantCulture);
            var advance = run.Style.FontSize * (weight >= 600 ? 0.625 : 0.5);
            foreach (var character in run.Text)
            {
                if (character == '\n' && run.Style.WhiteSpace is not ("normal" or "nowrap"))
                {
                    EndWord();
                    EndLine();
                }
                else if (character is ' ' or '\n' or '\t' && wraps)
                {
                    EndWord();
                    if (!collapses) space += advance;
                    else if (line > 0) space = advance;
                }
                else if (character is ' ' or '\n' or '\t' && collapses)
                {
                    if (line + word > 0 && space == 0) space = advance;
                }
                else
                {
                    word += wraps ? advance : advance + space;
                    if (!wraps) space = 0;
                }
            }
        }

        EndWord();
        EndLine();
        return new TextSize(widest, (lines - 1) * 20);

        void EndWord()
        {
            if (word == 0) return;
            if (line > 0 && line + space + word > availableWidth) EndLine();
            line += (line > 0 ? space : 0) + word;
            word = space = 0;
        }

        void EndLine()
        {
            widest = Math.Max(widest, line);
            line = space = 0;
            lines++;
        }
    }
}
