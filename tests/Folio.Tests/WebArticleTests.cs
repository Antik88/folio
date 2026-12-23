using Folio.Formats;
using Folio.Text;

namespace Folio.Tests;

public class WebArticleTests
{
    const string Long = "The river is wide here, slow and brown, and the ferry needs ten minutes to cross it when the wind is low. ";

    const string Page = $"""
        <!DOCTYPE html><html><head>
        <title>The ferry | Travel | Example Site</title>
        <meta property="og:title" content="The ferry | Travel | Example Site">
        <script type="application/ld+json">{"{"}"@type":"Article","author":[{"{"}"@type":"Person","name":"Jana Nov\u00e1"{"}"}]{"}"}</script>
        </head><body class="has-sidebar cookie-open">
        <div id="cookie-banner"><p>JUNK We use cookies, and we ask for your consent, on every page.</p></div>
        <nav><ul><li><a href="/">JUNK Home</a></li></ul></nav>
        <main><article>
          <header><h1>The ferry<span hidden> JUNK copy</span></h1></header>
          <div class="share-buttons"><a href="#">JUNK Share</a></div>
          <div class="lead"><p>Abstract: {Long}</p></div>
          <div class="text">
            <p>First {Long}<p>Second {Long}{Long}
            <h2 class="font-extrabold section-header"><a href="#a">Timetable</a></h2>
            <ul><li>Morning<li><a href="/noon">Noon</a></ul>
            <blockquote><p>Quote {Long}</p><footer>Old captain</footer></blockquote>
            <pre><code><span class="comment">// a comment</span>
        if (a &lt; b) go();</code></pre>
            <div class="related-posts"><h3>JUNK Related</h3><p>JUNK {Long}</p></div>
            <div><h3>JUNK Read more</h3><ul><li><a href="/x">JUNK Another article</a></li></ul></div>
            <figure><img src="data:image/gif;base64,AAAA" data-src="/img/ferry.jpg"><figcaption>The boat</figcaption></figure>
            <img src="/blank.gif"><noscript><img src="/img/pier.jpg"></noscript>
            <p>See the <a href="/map">map</a>. {Long}{Long}</p>
            <aside class="sidebar"><h2>Side text</h2><p>{Long}{Long}{Long}{Long}{Long}</p></aside>
          </div>
          <section id="comments"><h2>JUNK 2 comments</h2><article><p>JUNK {Long}{Long}{Long}</p></article></section>
        </article></main>
        <aside class="sidebar"><p>JUNK {Long}</p></aside>
        <footer>JUNK Imprint</footer></body></html>
        """;

    [Fact]
    public void Extract_keeps_the_article_and_removes_the_junk()
    {
        var (html, title, author) = WebArticle.Extract(Page);
        var text = HtmlToDocument.Parse(html).PlainText();
        Assert.DoesNotContain("JUNK", text);
        foreach (var part in new[] { "The ferry", "Abstract:", "First", "Second", "Timetable", "Morning", "Noon", "Quote", "Old captain",
                                     "// a comment\nif (a < b) go();", "The boat", "See the map.", "Side text" })
            Assert.Contains(part, text.ReplaceLineEndings("\n"));
        Assert.Contains("src=\"/img/ferry.jpg\"", html);
        Assert.Contains("src=\"/img/pier.jpg\"", html);
        Assert.DoesNotContain("blank.gif", html);
        Assert.Contains("<a href=\"/map\">map</a>", html);
        Assert.Equal("The ferry", title);
        Assert.Equal("Jana Nová", author);
    }

    [Fact]
    public void Extract_joins_an_article_in_sections()
    {
        var sections = string.Concat(Enumerable.Range(1, 6).Select(i => $"<section><h2>Part {i}</h2><p>Text {i} {Long}{Long}</p></section>"));
        var text = HtmlToDocument.Parse(WebArticle.Extract($"<title>T</title><div>{sections}</div><footer>JUNK</footer>").Html).PlainText();
        for (int i = 1; i <= 6; i++) Assert.Contains($"Text {i} ", text);
        Assert.DoesNotContain("JUNK", text);
    }

    [Fact]
    public void Extract_ignores_a_misleading_class_name() =>
        Assert.Contains("Text", WebArticle.Extract($"<div class=\"social\"><p>Text {string.Concat(Enumerable.Repeat(Long, 6))}</p></div><nav>JUNK</nav>").Html);

    [Theory]
    [InlineData("")]
    [InlineData("<p>Short</p><nav>Menu</nav>")]
    [InlineData("<b><div></b></p></div></table><li><td>x")]
    public void Extract_returns_the_whole_page_without_an_article(string html) => Assert.Equal(html, WebArticle.Extract(html).Html);
}
