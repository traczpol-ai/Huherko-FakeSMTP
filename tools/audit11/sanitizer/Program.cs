// Stage 11: writes [input, sanitised output] pairs for check.js. The samples are known parser tricks plus random token soup
// (HTML and CSS). One seed gives one fixed set, so a failure can be repeated.
//   dotnet run --project tools/audit11/sanitizer -p:AppDir=<published application> -- <seed> <count> <out.json>
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Huherko.FakeSmtp.Server.Html;

const string P = "<img src=x onerror=alert(1)>";
var samples = new List<string>
{
 "<title><p title=\"</title>"+P+"\">","<textarea><p title=\"</textarea>"+P+"\">",
 "<noscript><p title=\"</noscript>"+P+"\"></noscript>","<style><p title=\"</style>"+P+"\"></style>",
 "<div style=a:url(x)&#32;onmouseover=alert(1)>x</div>","<div style=a:url(http://e.example/)&#32;onmouseover=alert(1)&#32;b=>x</div>",
 "<div style=a:url(http://e.example/)&Tab;onmouseover=alert(1)>x</div>",
 "<div style=a:url(http://e.example/)&#62;"+P.Replace("<","&#60;").Replace(">","&#62;").Replace(" ","&#32;")+">x</div>",
 "<div style=\"a:url(http://e.example/)&quot; onmouseover=alert(1) b=&quot;\">x</div>",
 "<div style='a:url(http://e.example/)&#39; onmouseover=alert(1) b=&#39;'>x</div>",
 "<div style='a:url(http://e.example/)&apos; onmouseover=alert(1) b=&apos;'>x</div>",
 "<img src=&#32;data:image/png;base64,AAAA&#32;onerror=alert(1)>","<img src=data:image/png;,&#32;onerror=alert(1)>","<img src=&#32;data:image/png;,x&#32;onerror=alert(1)&#32;>",
 "<img src=&#9;data:image/png;,x&#32;onerror=alert(1)>",
 "<img src=\"&#9;data:image/png;,x&quot; onerror=alert(1) b=&quot;\">",
 "<!--><img src=x onerror=alert(1)>-->","<!--a--!><img src=x onerror=alert(1)>-->","<!-- --!>"+P,"<!->"+P,"<!-->"+P,"<!--->"+P,
 "<?xml "+P+"?>"+P,"<![CDATA["+P+"]]>","<!x "+P,"<!DOCTYPE x [<!ENTITY a \""+P+"\">]>","</p "+P,"</"+P,"</ "+P,"<%"+P+"%>",
 "<style><!--</style>"+P+"--></style>","<style>/*</style>"+P+"*/</style>","<style><\\/style>"+P+"</style>",
 "<style>a{content:'<\\/style>"+P+"'}</style>","<style>a{color:red}</style "+P,"<style>x</styleX>"+P+"</style>","<style>x</style\n>"+P,
 "<title><!--</title>"+P+"--></title>","<textarea><!--</textarea>"+P+"--></textarea>","<title></titlex>"+P+"</title>",
 "<select><style></select>"+P+"</style>","<select><textarea></select>"+P+"</textarea></select>","<select><option><style></option></select>"+P+"</style></option></select>",
 "<xmp><p title=\"</xmp>"+P+"\"></xmp>","<iframe><p title=\"</iframe>"+P+"\"></iframe>","<noembed><p title=\"</noembed>"+P+"\"></noembed>","<noframes><p title=\"</noframes>"+P+"\">","<plaintext>"+P,
 "<svg><style><img src=x onerror=alert(1)></style></svg>","<math><mtext><table><mglyph><style><!--</style><img title=\"--&gt;&lt;img src=1 onerror=alert(1)&gt;\">",
 "<img/src=x/onerror=alert(1)>","<img \u0000onerror=alert(1) src=x>","<img src=x \"onerror=alert(1)>","<img src=x 'a'onerror=alert(1)>","<img title=a\"onerror=alert(1) src=x>","<img title=\"a\"onerror=alert(1) src=x>","<img title=a/onerror=alert(1) src=x>",
 "<img title=`a onerror=alert(1) ` src=x>","<img =title=\"a\" onerror=alert(1) src=x>","<img title = 'x' onerror = alert(1) src=x>","<p title='\"><img src=x onerror=alert(1)>'>",
 "<p title=\"&quot;><img src=x onerror=alert(1)>\">","<p title=a&gt;<img src=x onerror=alert(1)>","<a href=\"jav&#x09;ascript:alert(1)\">x</a>","<a href=\"&#1;javascript:alert(1)\">x</a>","<a href=\"javascript&colon;alert(1)\">x</a>","<a href=\"java&NewLine;script:alert(1)\">x</a>","<a href=\"java&Tab;script&colon;alert(1)\">x</a>","<a href=\"javascript&#58alert(1)\">x</a>","<a href=\"&#x6A&#x61vascript:alert(1)\">x</a>","<a href=\"&#x6a;avascript:alert(1)\">x</a>","<a href=\"data:text/html,<script>alert(1)</script>\">x</a>","<area href=\"&#14;javascript:alert(1)\">",
 "<scr\u0000ipt>alert(1)</scr\u0000ipt>","<script/x>alert(1)</script>","<scr<script>ipt>alert(1)</script>","<x:script>alert(1)</x:script>","<img<img src=x onerror=alert(1)>","<img src=x onerror=alert(1)//","<img src=x onerror=alert(1)",
 "<div><meta http-equiv=\"refr&#101;sh\" content=\"0;url=http://e.example/\"></div>","<meta http-equiv=refresh content=0>","<meta http-equiv=\"refresh\" http-equiv=\"content-type\" content=\"0;url=http://e.example/\">","<meta http-equiv=\"&#x72efresh\" content=\"0;url=//e.example/\">","<a href=\"http://ok.example/\" href=\"javascript:alert(1)\">x</a>","<a href=\"javascript:alert(1)\" href=\"http://ok.example/\">x</a>",
 "<img src=\"http://e.example/x.png\">","<table background=\"//e.example/x.png\">","<div style=\"background:url(//e.example/a)\">","<div style=\"background:u&#114;l(//e.example/a)\">","<style>a{background:url(\"//e.example/a)\\\"\")}</style>","<style>a{b:url(//e.example/a}</style>","<style>*{b:url(//e.example/a</style>","<div style=\"background:url(//e.example/a\">","<style>@import'//e.example/a';</style>","<style>@import url(//e.example/a)</style>","<style>*{background:url('//e.example/a</style>","<style>*{background:url( '//e.example/a' x)}</style>","<style>*{background:url(//e.example/'a)}</style>","<style>*{background:url(\"//e.example/a'\")}</style>","<style>*{background:url(\"//e.example/a\n\")}</style>",
 "<style>*{background:url(&quot;//e.example/a&quot;)}</style>","<style>*{background-image:image-set('//e.example/a' 1x)}</style>","<style>/**/@charset 'x';@im/**/port '//e.example/a';</style>","<style>@namespace url(//e.example/);*{background:url(//e.example/a)/**/}</style>","<style>@font-face{font-family:x;src:url(//e.example/f)}*{font-family:x}</style>","<style>*{background:url('/*');background:url(//e.example/a);x:'*/'}</style>","<style>*{x:'/*';background:url(//e.example/a);y:'*/'}</style>","<style>*{--a:'\\'/*';background:url(//e.example/a)}/*'*/</style>",
};
samples.AddRange(new[]{"<div style=\"background:url&lpar;//e.example/a&rpar;\">","<div style=\"background:url&lpar;//e.example/a)\">","<div style=\"background:u&bsol;72l(//e.example/a)\">","<meta http-equiv=\"content-type\" http-equiv=\"refresh\" content=\"0;url=http://e.example/\">","<a href=\"https://ok.example/?a=1&copy=2&b=&amp;amp;\">x</a>"});

string[] html = {
    "<", ">", "\"", "'", "`", "/", "=", "&", "&#32;", "&quot;", "&#39;", "&gt;", "&lt;", "&colon;", "<!--", "-->", "--!>", "<%", "%>", "<?", "?>",
    "<![CDATA[", "]]>", "</", " ", "\n", "\t", "\0", "<style>", "</style>", "<title>", "</title>", "<textarea>", "</textarea>", "<select>", "</select>",
    "<option>", "<noscript>", "</noscript>", "<svg>", "</svg>", "<math>", "<table>", "<td>", "<form>", "</form>", "<p title=", "<a href=",
    "<div style=", "style=", "a", "x", "onerror=alert(1)", "<img src=x onerror=alert(1)>", "<img src=x ", "javascript:alert(1)", "java", "script:",
    "url(", "//e.example/a", ")", "@import ", "/*", "*/", "\\", "\\75 ", "rl(", ";", "{", "}", "*{", "background:", "image-set(",
    "<meta http-equiv=refresh content=0>", "<script>", "</script>", "<xmp>", "</xmp>", "<iframe>", "data:image/png;,x", "<x:y>",
    "<base href=//e.example/>",
};
string[] css = {
    "url(", "URL(", "//e.example/a", ")", "(", "'", "\"", "\n", " ", ";", "{", "}", "*{", "background:", "/*", "*/", "\\", "\\75 ", "\\72", "rl(", "u",
    "@import ", "@import", "\\0", "data:image/png;,x", "x", "image-set(", "none", "<!--", "-->", "content:", "&quot;", "\f", "\0",
};

var random = new Random(int.Parse(args[0]));
int count = int.Parse(args[1]);
for (int i = 0; i < count; i++)
{
    bool isCss = i % 2 == 0;
    var tokens = isCss ? css : html;
    var text = new StringBuilder();
    for (int left = random.Next(3, 14); left > 0; left--)
    {
        text.Append(tokens[random.Next(tokens.Length)]);
    }

    samples.Add(!isCss ? text.ToString()
        : i % 4 == 0 ? $"<style>*{{background:{text}</style><p>x</p>"
        : $"<div style=\"background:{text.Replace("\"", "&quot;")}\">x</div>");
}

var pairs = new List<string[]>();
foreach (var sample in samples)
{
    string output;
    try
    {
        output = MessageHtmlSanitizer.Sanitize(sample).Html;
    }
    catch (Exception ex)
    {
        output = "EXCEPTION " + ex.GetType().Name + ": " + ex.Message;
    }

    pairs.Add([sample, output]);
}

File.WriteAllText(args[2], JsonSerializer.Serialize(pairs));
Console.WriteLine($"seed {args[0]}: {pairs.Count} samples");
