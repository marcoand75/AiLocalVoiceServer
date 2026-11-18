using AiLocalVoiceServer.Services.TextNormalization;
using Xunit;

namespace AiLocalVoiceServer.Tests;

/// <summary>
/// Regression tests for the TTS text normalizer (regole-tts-generiche.md + regole-tts-italiano.md).
/// The generic rules end every sentence with a period (G-301), so the expected strings end with ".".
/// </summary>
public class TextNormalizationTests
{
private static string It(string text) => TextNormalizer.Normalize(text, "it");

[Theory]
[InlineData("2023", "duemilaventitré.")]
[InlineData("1 anno", "un anno.")]
[InlineData("15,5%", "quindici virgola cinque per cento.")]
[InlineData("3,14159", "tre virgola uno quattro uno cinque nove.")]
[InlineData("3,05", "tre virgola zero cinque.")]
[InlineData("€ 12,5", "dodici euro e cinquanta.")]
[InlineData("1 €", "un euro.")]
[InlineData("18/11/2026", "diciotto novembre duemilaventisei.")]
[InlineData("1/5/2026", "primo maggio duemilaventisei.")]
[InlineData("50 km/h", "cinquanta chilometri orari.")]
[InlineData("1 kg", "un chilogrammo.")]
[InlineData("20°C", "venti gradi Celsius.")]
[InlineData("il 1° maggio", "il primo maggio.")]
[InlineData("n. 5", "numero cinque.")]
[InlineData("pag. 12", "pagina dodici.")]
[InlineData("la prof.ssa Bianchi", "la professoressa Bianchi.")]
[InlineData("la sig.ra Rossi", "la signora Rossi.")]
[InlineData("Tom & Jerry", "Tom e Jerry.")]
[InlineData("IVA, PIN, IBAN", "Iva, Pin, Iban.")]
[InlineData("API", "a pi i.")]
[InlineData("5G", "cinque gi.")]
[InlineData("XX secolo", "ventesimo secolo.")]
[InlineData("Perche' no? Cosi' e' la vita, citta' e universita'.", "Perché no? Così è la vita, città e università.")]
public void Italian_Rules(string input, string expected)
{
Assert.Equal(expected, It(input));
}

[Fact]
public void Generic_AppliesToAnyLanguage()
{
string english = TextNormalizer.Normalize("Tom & Jerry", "en");
Assert.DoesNotContain("&", english);
}

[Fact]
public void Italian_IsNotAppliedToOtherLanguages()
{
string english = TextNormalizer.Normalize("1 anno", "en");
Assert.Contains("1", english);
}

[Fact]
public void Idempotent()
{
const string input = "Il 18/11/2026, € 12,5 e 15,5%.";
string once = It(input);
string twice = It(once);
Assert.Equal(once, twice);
}
}