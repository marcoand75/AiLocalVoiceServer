using System.Text;
using System.Text.RegularExpressions;

namespace AiLocalVoiceServer.Services.TextNormalization;

/// <summary>
/// Language-agnostic cleanup (G-101..G-212, G-301..G-308): Unicode, HTML/markdown, emoji,
/// whitespace and punctuation. Language-specific rules (numbers, dates, units, abbreviations,
/// accents) live in the language normalizer.
/// </summary>
internal class GenericTextNormalizer
{
protected static readonly Regex HtmlTag = new(@"<[^>]+>", RegexOptions.Compiled | RegexOptions.IgnoreCase);
protected static readonly Regex MarkdownLink = new(@"\[([^\]]+)\]\([^)]*\)", RegexOptions.Compiled);
protected static readonly Regex MarkdownMarker = new(@"[*_~`#>]+", RegexOptions.Compiled);
protected static readonly Regex Emoji = new(
@"[\uD800-\uDBFF][\uDC00-\uDFFF]|[\u2600-\u27BF\uFE0F\u2190-\u21FF\u2B00-\u2BFF]",
RegexOptions.Compiled);
protected static readonly Regex MultiSpace = new(@"[ \t]{2,}", RegexOptions.Compiled);
protected static readonly Regex SpaceBeforePunctuation = new(@"\s+([,.;:!?])", RegexOptions.Compiled);
protected static readonly Regex RepeatedPunctuation = new(@"([,;:])\1+", RegexOptions.Compiled);
protected static readonly Regex CommaDot = new(@",\s*\.", RegexOptions.Compiled);
private static readonly Regex DotComma = new(@"\.\s*,", RegexOptions.Compiled);

public virtual string Normalize(string text)
{
if (string.IsNullOrWhiteSpace(text)) return string.Empty;

string s = text.Normalize(NormalizationForm.FormC);

// G-102: spaces
s = s.Replace(' ', ' ').Replace(' ', ' ').Replace(' ', ' ').Replace('\u202F', ' ');

// G-103: zero-width, BOM, control chars
s = Regex.Replace(s, @"[\u200B-\u200D\uFEFF\u00AD]", string.Empty);

// G-201/G-202: HTML and markdown
s = HtmlTag.Replace(s, " ");
s = MarkdownLink.Replace(s, "$1");
s = MarkdownMarker.Replace(s, " ");

// G-106: ligatures and typographic quotes/dashes
s = s.Replace("ﬁ", "fi").Replace("ﬂ", "fl").Replace("ﬀ", "ff");
s = s.Replace('“', '"').Replace('”', '"').Replace('‘', '\'').Replace('’', '\'');
s = s.Replace('–', '-');
s = s.Replace("—", " - "); // G-207: em dash as parenthetical

// G-208: ellipsis
s = s.Replace("…", "...");
s = Regex.Replace(s, @"\.{4,}", "...");

// G-209/G-210: emoji and symbols
s = Emoji.Replace(s, " ");
s = s.Replace("&", " and ");

// G-104: hyphenated line breaks
s = Regex.Replace(s, @"(\p{L})-\r?\n(\p{Ll})", "$1$2");

// G-105: single newlines inside a sentence -> space
s = Regex.Replace(s, @"(?<!\n)\n(?!\n)", " ");

// G-107: whitespace
s = MultiSpace.Replace(s, " ");
s = s.Replace(" ,", ",").Replace(" .", ".").Replace(" ;", ";").Replace(" :", ":");
s = SpaceBeforePunctuation.Replace(s, "$1");

// G-206/G-306: punctuation artefacts
s = CommaDot.Replace(s, ".");
s = DotComma.Replace(s, ",");
s = RepeatedPunctuation.Replace(s, "$1");

// G-301: sentences end with . ! ?
s = s.Trim();
if (s.Length > 0 && char.IsLetterOrDigit(s[^1])) s += ".";

return s;
}
}
