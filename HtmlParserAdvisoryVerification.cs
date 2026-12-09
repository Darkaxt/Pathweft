#if DEBUG
namespace FileExplorer;

using System.Diagnostics;
using System.IO;
using System.Text;
using Ganss.Xss;

// PREVIEW-54: AngleSharp advisory GHSA-h5fx-ppwm-hhh5 (a start tag with many unique attributes made the tokenizer's
// duplicate check quadratic, about 3 s of CPU per parse on 1.8.1). The shipped parser must be 1.8.2 or later, and
// the advisory's own input must parse quickly on both of Pathweft's untrusted-HTML paths: the ebook reader and the
// sanitized HTML preview.
public partial class MainWindow
{
    static void VerifyHtmlParserAdvisory155(Action<bool,string> check)
    {
        var angle=typeof(AngleSharp.Html.Parser.HtmlParser).Assembly.GetName().Version!;
        var css=typeof(AngleSharp.Css.Dom.ICssStyleSheet).Assembly.GetName().Version!;
        var sanitizer=typeof(HtmlSanitizer).Assembly.GetName().Version!;
        check(angle>=new Version(1,8,2)&&css>=new Version(1,6,0)&&sanitizer>=new Version(11,0),
            $"PREVIEW-54 the HTML parser is AngleSharp {angle} (1.8.2 or later), AngleSharp.Css {css}, HtmlSanitizer {sanitizer}");

        var tag=new StringBuilder("<!doctype html><html><body><p");
        for(int i=0;i<32000;i++)tag.Append(" a").Append(i).Append("=x");
        string html=tag.Append(">advisory</p></body></html>").ToString();

        var clock=Stopwatch.StartNew();
        using(var book=Preview.Ebook.Markup.Parse(html))
        {
            clock.Stop();
            check(clock.ElapsedMilliseconds<1000&&book.QuerySelector("p")?.Attributes.Length==32000,
                $"PREVIEW-54 the ebook reader parses the advisory's 32,000-attribute tag ({html.Length:N0} bytes) in {clock.ElapsedMilliseconds} ms");
        }

        var html2=new HtmlSanitizer();
        clock.Restart();
        using var input=new MemoryStream(Encoding.UTF8.GetBytes(html),false);
        using var document=html2.HtmlParserFactory().ParseDocument(input);
        long parsed=clock.ElapsedMilliseconds;
        html2.SanitizeDom(document);
        clock.Stop();
        check(parsed<1000&&clock.ElapsedMilliseconds<5000&&document.QuerySelector("p")?.Attributes.Length==0,
            $"PREVIEW-54 the HTML preview parses the same tag in {parsed} ms and removes its attributes in {clock.ElapsedMilliseconds-parsed} ms");
    }
}
#endif
