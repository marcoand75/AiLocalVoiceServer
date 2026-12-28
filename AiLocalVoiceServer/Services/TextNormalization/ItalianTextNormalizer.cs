using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace AiLocalVoiceServer.Services.TextNormalization;

/// <summary>
/// Italian normalization (regole-tts-italiano.md): numbers, dates, times, currencies, units,
/// ordinals, abbreviations, accents and acronyms. Applied only when the language is Italian.
/// </summary>
internal sealed class ItalianTextNormalizer : GenericTextNormalizer
{
public static readonly ItalianTextNormalizer Instance = new();

private static readonly Regex Email = new(@"\b[\w.+-]+@[\w-]+\.[\w.-]+\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
private static readonly Regex Url = new(@"\b(?:https?://|www\.)\S+", RegexOptions.Compiled | RegexOptions.IgnoreCase);
private static readonly Regex DateNumeric = new(@"\b(\d{1,2})[/\-.](\d{1,2})[/\-.](\d{2,4})\b", RegexOptions.Compiled);
private static readonly Regex IsoDate = new(@"\b(\d{4})-(\d{2})-(\d{2})\b", RegexOptions.Compiled);
private static readonly Regex Time = new(@"\b([01]?\d|2[0-3])[:.]([0-5]\d)\b", RegexOptions.Compiled);
private static readonly Regex AlnumCode = new(@"\b(?=[A-Z0-9]*\d)(?=[A-Z0-9]*[A-Z])[A-Z0-9]{2,}\b", RegexOptions.Compiled);
private static readonly Regex Phone = new(@"\+\d{1,3}[\s\d]{6,}\d", RegexOptions.Compiled);
private static readonly Regex NumberToken = new(@"\d{1,3}(?:\.\d{3})+(?:,\d+)?|\d+(?:[.,]\d+)?", RegexOptions.Compiled);
private static readonly Regex Percent = new(@"(\d+(?:[.,]\d+)?)\s*%", RegexOptions.Compiled);
private static readonly Regex Currency = new(@"(?:€|EUR)\s?(\d[\d.,]*)|(\d[\d.,]*)\s?(?:€|EUR)", RegexOptions.Compiled);
private static readonly Regex Ordinal = new(@"\b(\d{1,2})\s*[°º]([CFK])?", RegexOptions.Compiled);
private static readonly Regex Units = new(@"\b(\d+(?:[.,]\d+)?)\s*(km/h|m/s|km|cm|mm|kg|mg|kW|kWh|mAh|MB|GB|KB|TB|Mbps|GHz|MHz|kHz|Hz|km²|m²|cm³|m³|°C|°F|rpm|bpm|px|dB|ms|min|h|s|l|ml|cl|t|ha|bar|Pa|N|W|V|A|J|cal|kcal)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
private static readonly Regex AbbrevNumber = new(@"\b(n|nn|pag|pagg|pp|pagina|cap|capp|art|artt|par|vol|voll|ed|sez|fig|figg|tab|tav|lett|num)\.\s*(\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
private static readonly Regex AbbrevTitle = new(@"\b(sig\.ra|sig\.na|sigg\.|sig\.|dott\.ssa|dott\.|dr\.ssa|dr\.|prof\.ssa|prof\.|ing\.|arch\.|avv\.|geom\.|rag\.|on\.|sen\.|pres\.|gen\.|col\.|mons\.|spett\.le|gent\.mo|gent\.ma|ill\.mo|chiar\.mo|preg\.mo|egr\.)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
private static readonly Regex AbbrevOther = new(@"\b(pag|pagg|pp|cap|capp|art|artt|par|vol|voll|ed|sez|fig|figg|tab|tav|lett|n|nn|es|p.es|ecc|etc|NB|PS|vs|ca|cfr|vd|ibid|op)\.", RegexOptions.Compiled | RegexOptions.IgnoreCase);
private static readonly Regex Acronym = new(@"\b[A-Z]{2,6}\b", RegexOptions.Compiled);
private static readonly Regex AccentFix = new(@"\b(perche|poiche|beniche|finche|affinke|nonche|cioe|caffe|cosi|piu|puo|gia|citta|universita|qualita|liberta|possibilita|attivita|verita|eta|felicita|facolta|societa|necessita|difficolta|responsabilita|realta|novita|identita|giu|gioventu|virtu|tribu|laggiu|cioe)'?", RegexOptions.Compiled | RegexOptions.IgnoreCase);
private static readonly Regex Domain = new(@"\b(?:[a-z0-9](?:[a-z0-9-]*)\.)+(?:it|com|org|net|edu|gov|info|eu|us|uk|de|fr|es|ru|cn|io|dev|app|xyz|online|site|tech)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
private static readonly Regex StandaloneApostrophe = new(@"\b(a|e|i|o|u)'", RegexOptions.Compiled | RegexOptions.IgnoreCase);
private static readonly Regex Symbols = new(@"&|\+|@|=|<|>|±|×|÷|~|≈|→|§|©|®|™", RegexOptions.Compiled);
private static readonly Regex HtmlEntity = new(@"&[a-zA-Z]+;|&#\d+;", RegexOptions.Compiled);
private static readonly Regex RomanSecolo = new(@"\b(X{0,3}(?:IX|IV|V?I{0,3}))\s+secolo\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

private static readonly Dictionary<string, string> UnitNames = new(StringComparer.OrdinalIgnoreCase)
{
["km"] = "chilometri", ["cm"] = "centimetri", ["mm"] = "millimetri",
["kg"] = "chilogrammi", ["mg"] = "milligrammi", ["t"] = "tonnellate",
["kw"] = "chilowatt", ["kwh"] = "chilowattora", ["w"] = "watt",
["v"] = "volt", ["a"] = "ampere", ["mah"] = "milliampere ora",
["hz"] = "hertz", ["khz"] = "chilohertz", ["mhz"] = "megahertz", ["ghz"] = "gigahertz",
["ms"] = "millisecondi", ["min"] = "minuti", ["h"] = "ore", ["s"] = "secondi",
["l"] = "litri", ["ml"] = "millilitri", ["cl"] = "centilitri",
["mb"] = "megabyte", ["gb"] = "gigabyte", ["kb"] = "chilobyte", ["tb"] = "terabyte",
["mbps"] = "megabit al secondo", ["px"] = "pixel", ["db"] = "decibel",
["km/h"] = "chilometri orari", ["m/s"] = "metri al secondo",
["rpm"] = "giri al minuto", ["bpm"] = "battiti al minuto",
["m²"] = "metri quadrati", ["km²"] = "chilometri quadrati", ["m³"] = "metri cubi",
["°c"] = "gradi Celsius", ["°f"] = "gradi Fahrenheit",
["ha"] = "ettari", ["bar"] = "bar", ["pa"] = "pascal", ["n"] = "newton",
["j"] = "joule", ["cal"] = "calorie", ["kcal"] = "chilocalorie",
};

private static readonly Dictionary<string, string> LetterNames = new(StringComparer.Ordinal)
{
["A"] = "a", ["B"] = "bi", ["C"] = "ci", ["D"] = "di", ["E"] = "e", ["F"] = "effe",
["G"] = "gi", ["H"] = "acca", ["I"] = "i", ["J"] = "i lunga", ["K"] = "cappa",
["L"] = "elle", ["M"] = "emme", ["N"] = "enne", ["O"] = "o", ["P"] = "pi", ["Q"] = "cu",
["R"] = "erre", ["S"] = "esse", ["T"] = "ti", ["U"] = "u", ["V"] = "vu",
["W"] = "doppia vu", ["X"] = "ics", ["Y"] = "ipsilon", ["Z"] = "zeta",
};

private static readonly Dictionary<string, string> SpelledAcronyms = new(StringComparer.Ordinal)
{
["NATO"] = "Nato", ["ONU"] = "Onu", ["INPS"] = "Inps", ["INAIL"] = "Inail", ["ISTAT"] = "Istat",
["UNESCO"] = "Unesco", ["UNICEF"] = "Unicef", ["FIAT"] = "Fiat", ["NASA"] = "Nasa",
["COVID"] = "Covid", ["LASER"] = "Laser", ["RADAR"] = "Radar", ["IVA"] = "Iva", ["PIN"] = "Pin",
["IBAN"] = "Iban", ["SPID"] = "Spid", ["RAM"] = "Ram", ["ROM"] = "Rom", ["ENEL"] = "Enel",
["ENI"] = "Eni", ["RAI"] = "Rai", ["CONI"] = "Coni", ["FIFA"] = "Fifa", ["UEFA"] = "Uefa",
["OPEC"] = "Opec", ["USA"] = "Usa",
};

private static readonly HashSet<string> FeminineEndings = new(StringComparer.OrdinalIgnoreCase)
{ "a", "à", "ione", "tà", "ù", "i" };

private static readonly HashSet<string> MasculineExceptions = new(StringComparer.OrdinalIgnoreCase)
{ "problema", "sistema", "programma", "tema", "schema", "dieta", "poeta", "giornalista", "artista", "dentista", "studente", "insegnante", "genitore", "direttore", "professore", "signore" };

public override string Normalize(string text)
{
string s = base.Normalize((text ?? string.Empty).Replace("&", " e "));
if (string.IsNullOrWhiteSpace(s)) return s;

// 1) emails and URLs -> words (before numbers)
s = Email.Replace(s, m => SpeakEmail(m.Value));
s = Url.Replace(s, m => SpeakUrl(m.Value));

// 1b) bare domains (esempio.it) -> words
if (!s.Contains('@')) s = Domain.Replace(s, m => m.Value.Replace(".", " punto "));

// 2) HTML entities
s = HtmlEntity.Replace(s, m => WebUtility.HtmlDecode(m.Value));

// 3) dates
s = IsoDate.Replace(s, m => DateWords(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value)));
s = DateNumeric.Replace(s, m => DateWords(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value)));

// 4) times
s = Time.Replace(s, m => TimeWords(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)));

// 5) alphanumeric codes (A4, MP3, 5G, H2O, CO2, COVID-19)
s = AlnumCode.Replace(s, m => SpeakAlnum(m.Value));

// 6) phone numbers
s = Phone.Replace(s, m => SpeakPhone(m.Value));

// 7) percentages
s = Percent.Replace(s, m => NumberToWords(m.Groups[1].Value, string.Empty, 0) + " per cento");

// 8) currencies
s = Currency.Replace(s, m => CurrencyWords(m));

// 9) units
s = Units.Replace(s, m => UnitWords(m));

// 10) ordinals
s = Ordinal.Replace(s, m => OrdinalWords(m));

// 11) abbreviations with numbers (n. 5, pag. 12) before numbers
s = AbbrevNumber.Replace(s, m => SpeakAbbrevNumber(m));

// 11b) n. + ordinal word (n. 1° -> n. primo)
s = Regex.Replace(s, @"\b(n|nn|num)\.\s+(primo|secondo|terzo|quarto|quinto|sesto|settimo|ottavo|nono|decimo|ventesimo)\b", m => (m.Groups[1].Value.Equals("nn", StringComparison.OrdinalIgnoreCase) ? "numeri" : "numero") + " " + m.Groups[2].Value, RegexOptions.IgnoreCase);

// 12) remaining numbers
s = NumberToken.Replace(s, m => NumberToWords(m.Value, s, m.Index + m.Length));

// 13) roman numerals (secolo)
s = RomanSecolo.Replace(s, m => NumberToWordsIt.Ordinale(RomanToInt(m.Groups[1].Value)) + " secolo");

// 14) abbreviations
s = AbbrevTitle.Replace(s, m => SpeakTitle(m.Value));
s = AbbrevOther.Replace(s, m => SpeakOther(m.Value.ToLowerInvariant()));

// 14) accents
s = Regex.Replace(s, @"\bqual'", "qual ", RegexOptions.IgnoreCase);
s = FixAccents(s);

// 2) acronyms
s = Acronym.Replace(s, m => SpeakAcronym(m.Value));

// 16) symbols
s = Symbols.Replace(s, m => Symbol(m.Value));

// 17) punctuation cleanup
s = Regex.Replace(s, @"\s+([,.;:!?])", "$1");
s = Regex.Replace(s, @",\s*\.", ".");
s = Regex.Replace(s, @"\.\s*,", ",");
s = Regex.Replace(s, @"([,;:])\1+", "$1");

s = s.Trim();
if (s.Length > 0 && char.IsLetterOrDigit(s[^1])) s += ".";
return s;
}

private static string NumberToWords(string token, string text, int position)
{
string t = token.Trim();

// thousands: 1.234.567
if (t.Contains('.') && !t.Contains(','))
{
var parts = t.Split('.');
if (parts.Length > 1 && parts.Skip(1).All(p => p.Length == 3))
{
long value = long.TryParse(string.Concat(parts), out var parsed) ? parsed : 0;
return NumberToWordsIt.Cardinale(value);
}
}

if (t.Contains(','))
{
var parts = t.Split(',');
long integer = long.TryParse(parts[0], out var i) ? i : 0;
string dec = parts[1];
if (dec.Length <= 2 && dec[0] != '0') return NumberToWordsIt.Cardinale(integer) + " virgola " + NumberToWordsIt.Cardinale(long.Parse(dec));
var sb = new StringBuilder(NumberToWordsIt.Cardinale(integer) + " virgola");
foreach (char c in dec) sb.Append(' ').Append(NumberToWordsIt.Cardinale(c - '0'));
return sb.ToString();
}

if (t.Contains('.') && t.Split('.').Length == 2)
{
var parts = t.Split('.');
if (parts[1].Length is 1 or 2 && long.TryParse(parts[0], out var i2))
return NumberToWordsIt.Cardinale(i2) + " virgola " + NumberToWordsIt.Cardinale(long.Parse(parts[1]));
}

if (long.TryParse(t, out var n))
{
if (n == 1) return UnoBefore(text, position);
return NumberToWordsIt.Cardinale(n);
}
return t;
}

private static string UnoBefore(string text, int position)
{
if (position >= text.Length) return "uno";
System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(text[position..], "^\\s*(\\p{L}+)");
if (!m.Success) return "uno";
string next = m.Groups[1].Value.ToLowerInvariant();
if (MasculineExceptions.Contains(next)) return "un";
if (next.EndsWith('a') || next.EndsWith("ione") || next.EndsWith("tà") || next.EndsWith('ù')) return "una";
if (next.Length > 1 && ((next[0] == 's' && char.IsLetter(next[1])) || next.StartsWith("z") || next.StartsWith("gn") || next.StartsWith("ps") || next.StartsWith('x') || next.StartsWith('y'))) return "uno";
return "un";
}

private static string DateWords(int day, int month, int year)
{
if (month is < 1 or > 12) return $"{day}/{month}/{year}";
string y = year < 100 ? (year <= 49 ? 2000 + year : 1900 + year).ToString() : year.ToString();
string giorno = day == 1 ? "primo" : NumberToWordsIt.Cardinale(day);
return $"{giorno} {NumberToWordsIt.Mese(month)} {NumberToWordsIt.Cardinale(long.Parse(y))}";
}

private static string TimeWords(int hour, int minute)
{
if (minute == 0)
{
if (hour == 0) return "mezzanotte";
if (hour == 12) return "dodici";
return NumberToWordsIt.Cardinale(hour);
}
return $"{NumberToWordsIt.Cardinale(hour)} e {NumberToWordsIt.Cardinale(minute)}";
}

private static string CurrencyWords(Match m)
{
string amount = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
string normalized = amount.Replace(".", string.Empty).Replace(',', '.');
var parts = normalized.Split('.');
long integer = long.TryParse(parts[0], out var i) ? i : 0;
int cents = parts.Length > 1 && int.TryParse(parts[1].PadRight(2, '0')[..2], out var c) ? c : 0;

string euro = integer == 1 ? "un euro" : NumberToWordsIt.Cardinale(integer) + " euro";
if (cents == 0) return euro;
if (integer == 0 && cents > 0) return $"{NumberToWordsIt.Cardinale(cents)} centesimi";
return $"{euro} e {NumberToWordsIt.Cardinale(cents)}";
}

private static string UnitWords(Match m)
{
string amount = m.Groups[1].Value;
string unit = m.Groups[2].Value.ToLowerInvariant();
string name = UnitNames.TryGetValue(unit, out var n) ? n : unit;
bool singular = amount.Trim().EndsWith(",0") || amount.Trim() == "1";
string unitName = singular ? Singular(name) : name;
if (amount.Trim() == "1") return $"un {unitName}";
return $"{NumberToWords(amount, string.Empty, 0)} {unitName}";
}

private static string Singular(string name) => name switch
{
"chilometri" => "chilometro",
"centimetri" => "centimetro",
"millimetri" => "millimetro",
"chilogrammi" => "chilogrammo",
"milligrammi" => "milligramma",
"tonnellate" => "tonnellata",
"chilowatt" => "chilowatt",
"chilowattora" => "chilowattora",
"watt" => "watt",
"volt" => "volt",
"ampere" => "ampere",
"hertz" => "hertz",
"millisecondi" => "millisecondo",
"minuti" => "minuto",
"ore" => "ora",
"secondi" => "secondo",
"litri" => "litro",
"millilitri" => "millilitro",
"centilitri" => "centilitro",
"megabyte" => "megabyte",
"gigabyte" => "gigabyte",
"chilobyte" => "chilobyte",
"terabyte" => "terabyte",
"pixel" => "pixel",
"decibel" => "decibel",
"metri quadrati" => "metro quadrato",
"chilometri quadrati" => "chilometro quadrato",
"metri cubi" => "metro cubo",
"ettari" => "ettaro",
"pascal" => "pascal",
"newton" => "newton",
"joule" => "joule",
"calorie" => "caloria",
"chilocalorie" => "chilocaloria",
"chilometri orari" => "chilometro orario",
"metri al secondo" => "metro al secondo",
"giri al minuto" => "giri al minuto",
"battiti al minuto" => "battito al minuto",
"gradi Celsius" => "grado Celsius",
"gradi Fahrenheit" => "grado Fahrenheit",
_ => name,
};

private static string OrdinalWords(Match m)
{
int n = int.Parse(m.Groups[1].Value);
string unit = m.Groups[2].Value;
if (!string.IsNullOrEmpty(unit))
{
string u = unit.ToUpperInvariant();
string nome = u switch { "C" => "gradi Celsius", "F" => "gradi Fahrenheit", "K" => "kelvin", _ => "gradi" };
return $"{NumberToWordsIt.Cardinale(n)} {nome}";
}
return NumberToWordsIt.Ordinale(n);
}

private static string SpeakAbbrevNumber(Match m)
{
string key = m.Groups[1].Value.ToLowerInvariant();
string word = key switch
{
"n" or "num" => "numero",
"nn" => "numeri",
"pag" or "pagina" => "pagina",
"pagg" or "pp" => "pagine",
"cap" => "capitolo",
"capp" => "capitoli",
"art" => "articolo",
"artt" => "articoli",
"par" => "paragrafo",
"vol" => "volume",
"voll" => "volumi",
"ed" => "edizione",
"sez" => "sezione",
"fig" => "figura",
"figg" => "figure",
"tab" => "tabella",
"tav" => "tavola",
"lett" => "lettera",
_ => key,
};
return $"{word} {NumberToWords(m.Groups[2].Value, string.Empty, 0)}";
}

private static string SpeakTitle(string value)
{
string key = value.ToLowerInvariant();
if (key.StartsWith("sig.ra")) return "signora";
if (key.StartsWith("sig.na")) return "signorina";
if (key.StartsWith("sigg.")) return "signori";
if (key.StartsWith("sig.")) return "signor";
if (key.StartsWith("dott.ssa")) return "dottoressa";
if (key.StartsWith("dott.")) return "dottore";
if (key.StartsWith("dr.ssa")) return "dottoressa";
if (key.StartsWith("dr.")) return "dottore";
if (key.StartsWith("prof.ssa")) return "professoressa";
if (key.StartsWith("prof.")) return "professore";
if (key.StartsWith("ing.")) return "ingegnere";
if (key.StartsWith("arch.")) return "architetto";
if (key.StartsWith("avv.")) return "avvocato";
if (key.StartsWith("geom.")) return "geometra";
if (key.StartsWith("rag.")) return "ragioniere";
if (key.StartsWith("on.")) return "onorevole";
if (key.StartsWith("sen.")) return "senatore";
if (key.StartsWith("pres.")) return "presidente";
if (key.StartsWith("gen.")) return "generale";
if (key.StartsWith("col.")) return "colonnello";
return value;
}

private static string SpeakOther(string key)
{
string word = key.TrimEnd('.');
string mapped = word switch
{
"pag" => "pagina", "pagg" => "pagine", "pp" => "pagine",
"cap" => "capitolo", "capp" => "capitoli",
"art" => "articolo", "artt" => "articoli",
"par" => "paragrafo", "§" => "paragrafo",
"vol" => "volume", "voll" => "volumi",
"ed" => "edizione", "sez" => "sezione",
"fig" => "figura", "figg" => "figure",
"tab" => "tabella", "tav" => "tavola",
"lett" => "lettera",
"n" => "numero", "nn" => "numeri",
"es" => "per esempio", "p.es" => "per esempio",
"ecc" => "eccetera", "etc" => "eccetera",
"nb" => "nota bene", "ps" => "post scriptum",
"vs" => "contro", "ca" => "circa",
"cfr" => "confronta", "vd" => "vedi", "ibid" => "ibidem",
_ => word,
};
return mapped;
}

private static string SpeakAcronym(string value)
{
if (SpelledAcronyms.TryGetValue(value, out var spelled)) return spelled;
var sb = new StringBuilder();
foreach (char c in value)
{
if (LetterNames.TryGetValue(c.ToString(), out var name)) sb.Append(name).Append(' ');
else sb.Append(c);
}
return sb.ToString().Trim();
}

private static string SpeakAlnum(string value)
{
// A4 -> "a quattro", MP3 -> "emme pi tre", 5G -> "cinque gi", H2O -> "acca due o"
var sb = new StringBuilder();
foreach (char c in value)
{
if (char.IsDigit(c)) sb.Append(NumberToWordsIt.Cardinale(c - '0')).Append(' ');
else if (LetterNames.TryGetValue(c.ToString(), out var name)) sb.Append(name).Append(' ');
else sb.Append(c);
}
return sb.ToString().Trim();
}

private static string SpeakPhone(string value)
{
var digits = new StringBuilder();
foreach (char c in value) if (char.IsDigit(c)) digits.Append(c);
var sb = new StringBuilder();
for (int i = 0; i < digits.Length; i++)
{
if (i > 0 && i % 3 == 0) sb.Append(", ");
sb.Append(NumberToWordsIt.Cardinale(digits[i] - '0')).Append(' ');
}
return sb.ToString().Trim();
}

private static string SpeakEmail(string value)
{
var sb = new StringBuilder();
foreach (char c in value)
{
switch (c)
{
case '@': sb.Append(" chiocciola "); break;
case '.': sb.Append(" punto "); break;
case '-': sb.Append(" trattino "); break;
case '_': sb.Append(" trattino basso "); break;
default: sb.Append(c); break;
}
}
return sb.ToString().Trim();
}

private static string SpeakUrl(string value)
{
string s = value;
s = System.Text.RegularExpressions.Regex.Replace(s, @"^https?://", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
s = s.Replace("www.", "");
s = s.Replace("/", " barra ").Replace(".", " punto ").Replace("-", " trattino ").Replace("?", " ").Replace("=", " ").Replace("&", " e ");
return System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
}

private static int RomanToInt(string roman)
{
int total = 0;
for (int i = 0; i < roman.Length; i++)
{
int value = roman[i] switch { 'I' => 1, 'V' => 5, 'X' => 10, 'L' => 50, 'C' => 100, _ => 0 };
if (value == 0) continue;
int next = i + 1 < roman.Length ? roman[i + 1] switch { 'I' => 1, 'V' => 5, 'X' => 10, 'L' => 50, 'C' => 100, _ => 0 } : 0;
total += next > value ? -value : value;
}
return total;
}

private static string Symbol(string value) => value switch
{
"&" => "e",
"+" => "più",
"@" => "chiocciola",
"=" => "uguale",
"<" => "minore di",
">" => "maggiore di",
"±" => "più o meno",
"×" => "per",
"÷" => "diviso",
"~" => "circa",
"≈" => "circa",
"→" => "poi",
"§" => "paragrafo",
"©" or "®" or "™" => string.Empty,
_ => value,
};

private static string FixAccents(string text)
{
string s = AccentFix.Replace(text, m => AccentWord(m.Value));
s = StandaloneApostrophe.Replace(s, m => AccentWord(m.Value));
return s;
}

private static string AccentWord(string raw)
{
bool upper = char.IsUpper(raw[0]);
string w = raw.ToLowerInvariant().TrimEnd('\'');
if (w == "perche") return upper ? "Perché" : "perché";
var sb = new StringBuilder(w);
for (int i = w.Length - 1; i >= 0; i--)
{
char c = w[i];
if (c is 'a' or 'e' or 'i' or 'o' or 'u')
{
char accent = c switch { 'a' => 'à', 'e' => 'è', 'i' => 'ì', 'o' => 'ò', 'u' => 'ù', _ => c };
sb[i] = accent;
break;
}
}
string result = sb.ToString();
return upper && result.Length > 0 ? char.ToUpperInvariant(result[0]) + result[1..] : result;
}
}

public static class TextNormalizer
{
private static readonly GenericTextNormalizer Generic = new();

public static string Normalize(string text, string? language)
{
string lang = (language ?? string.Empty).Trim().ToLowerInvariant();
if (lang.StartsWith("it", StringComparison.Ordinal)) return ItalianTextNormalizer.Instance.Normalize(text);
return Generic.Normalize(text);
}
}