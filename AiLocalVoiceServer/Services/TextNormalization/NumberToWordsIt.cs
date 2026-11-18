using System.Globalization;
using System.Text;

namespace AiLocalVoiceServer.Services.TextNormalization;

/// <summary>
/// Italian number-to-words (IT-101, IT-102, IT-110..IT-125, IT-140..IT-147, IT-150).
/// Deterministic: the same input always gives the same output.
/// </summary>
internal static class NumberToWordsIt
{
private static readonly string[] Unita =
{
"zero", "uno", "due", "tre", "quattro", "cinque", "sei", "sette", "otto", "nove",
"dieci", "undici", "dodici", "tredici", "quattordici", "quindici", "sedici",
"diciassette", "diciotto", "diciannove"
};

private static readonly string[] Decine =
{
"", "", "venti", "trenta", "quaranta", "cinquanta", "sessanta", "settanta", "ottanta", "novanta"
};

private static readonly string[] Ordinali =
{
"", "primo", "secondo", "terzo", "quarto", "quinto", "sesto", "settimo", "ottavo", "nono",
"decimo", "undicesimo", "dodicesimo", "tredicesimo", "quattordicesimo", "quindicesimo",
"sedicesimo", "diciassettesimo", "diciottesimo", "diciannovesimo", "ventesimo"
};

private static readonly string[] Mesi =
{
"gennaio", "febbraio", "marzo", "aprile", "maggio", "giugno",
"luglio", "agosto", "settembre", "ottobre", "novembre", "dicembre"
};

public static string Mese(int numero) =>
numero is >= 1 and <= 12 ? Mesi[numero - 1] : numero.ToString(CultureInfo.InvariantCulture);

public static string Cardinale(long value)
{
if (value < 0) return "meno " + Cardinale(-value);
if (value == 0) return "zero";
if (value < 20) return Unita[(int)value];
if (value < 100) return DecineWords(value);
if (value < 1000) return Centinaia(value);
if (value < 1_000_000) return Migliaia(value);
if (value < 1_000_000_000) return Milioni(value);
return Miliardi(value);
}

private static string DecineWords(long value)
{
int decina = (int)(value / 10);
int unita = (int)(value % 10);
string prefisso = Decine[decina];
if (unita == 0) return prefisso;
if (unita == 1) return prefisso + "uno";
if (unita == 3) return prefisso + "tré";
return prefisso + Unita[unita];
}

private static string Centinaia(long value)
{
if (value < 100) return DecineWords(value);
int centinaia = (int)(value / 100);
long resto = value % 100;
string prefisso = centinaia == 1 ? "cento" : Unita[centinaia] + "cento";
if (resto == 0) return prefisso;
if (resto < 20) return prefisso + Unita[(int)resto];
return prefisso + DecineWords(resto);
}

private static string Migliaia(long value)
{
long migliaia = value / 1000;
long resto = value % 1000;
string prefisso;
if (migliaia == 1) prefisso = "mille";
else if (migliaia < 20) prefisso = Unita[(int)migliaia] + "mila";
else if (migliaia < 100) prefisso = DecineWords(migliaia) + "mila";
else prefisso = Centinaia(migliaia) + "mila";
if (resto == 0) return prefisso;
if (resto < 20) return prefisso + Unita[(int)resto];
return prefisso + Centinaia(resto);
}

private static string Milioni(long value)
{
long milioni = value / 1_000_000;
long resto = value % 1_000_000;
string prefisso = milioni == 1 ? "un milione" : Cardinale(milioni) + " milioni";
return resto == 0 ? prefisso : prefisso + " " + Migliaia(resto);
}

private static string Miliardi(long value)
{
long miliardi = value / 1_000_000_000;
long resto = value % 1_000_000_000;
string prefisso = miliardi == 1 ? "un miliardo" : Cardinale(miliardi) + " miliardi";
return resto == 0 ? prefisso : prefisso + " " + Cardinale(resto);
}

/// <summary>Ordinal (masculine/feminine): 1° → primo, 23° → ventitreesimo.</summary>
public static string Ordinale(long value, bool femminile = false)
{
if (value <= 20)
{
string breve = Ordinali[(int)value];
return femminile ? Femminile(breve) : breve;
}

string baseParola = Cardinale(value);
if (baseParola.EndsWith('é')) baseParola = baseParola[..^1] + "e";
if (baseParola.EndsWith('o') || baseParola.EndsWith('e') || baseParola.EndsWith('i'))
baseParola = baseParola[..^1];
string risultato = baseParola + "esimo";
return femminile ? Femminile(risultato) : risultato;
}

private static string Femminile(string word) => word switch
{
"primo" => "prima",
"secondo" => "seconda",
"terzo" => "terza",
"quarto" => "quarta",
"quinto" => "quinta",
"sesto" => "sesta",
"settimo" => "settima",
"ottavo" => "ottava",
"nono" => "nona",
"decimo" => "decima",
_ => word.EndsWith('o') ? word[..^1] + "a" : word,
};

/// <summary>Decimal with comma: 3,14 → "tre virgola quattordici" (IT-120/121/122).</summary>
public static string Decimale(string value)
{
string[] parts = value.Split('.');
long integer = long.TryParse(parts[0], out var i) ? i : 0;
string decimals = parts.Length > 1 ? parts[1] : string.Empty;

var sb = new StringBuilder(Cardinale(integer));
sb.Append(" virgola");
if (decimals.Length == 0) return sb.ToString();

if (decimals.Length <= 2 && decimals[0] != '0')
{
sb.Append(' ').Append(Cardinale(long.Parse(decimals)));
}
else
{
foreach (char c in decimals) sb.Append(' ').Append(Cardinale(c - '0'));
}

return sb.ToString();
}
}