using AiLocalVoiceServer.Services;

namespace AiLocalVoiceServer.Tests;

/// <summary>
/// The models that think out loud write the reasoning before the answer: it must never
/// reach the client (the robot would show it in the balloon and speak it).
/// </summary>
public class ThinkFilterTests
{
    // The tags, built from pieces: this file stays plain ASCII.
    private const string Open = "<" + "think" + ">";
    private const string Close = "<" + "/think" + ">";

    private static string Run(params string[] chunks)
    {
        var filter = new ThinkFilter();
        var sb = new System.Text.StringBuilder();
        foreach (var chunk in chunks)
        {
            sb.Append(filter.Filter(chunk));
        }
        sb.Append(filter.Flush());
        return sb.ToString();
    }

    [Fact]
    public void A_reply_without_the_block_is_untouched()
    {
        Assert.Equal("Ciao, come va?", Run("Ciao, ", "come va?"));
    }

    [Fact]
    public void The_reasoning_is_dropped_and_the_answer_stays()
    {
        string text = Open + " penso alla domanda, l'utente chiede un saluto. " + Close + "\nCiao, come va?";
        Assert.Equal("\nCiao, come va?", Run(text));
    }

    [Fact]
    public void A_block_split_across_two_tokens_is_dropped()
    {
        // The tag arrives in pieces: the filter must not show half of it. The space that
        // preceded the reasoning stays: it is part of the text, not of the block.
        string text = Open + " parlo tra me. " + Close + " Ciao!";
        var cut = 10;  // the tag is split inside the first token
        Assert.Equal(" Ciao!", Run(text[..cut], text[cut..]));
    }

    [Fact]
    public void An_answer_split_across_two_tokens_survives()
    {
        Assert.Equal("Ciao a tutti", Run("Ciao a ", "tutti"));
    }

    [Fact]
    public void A_reasoning_that_is_never_closed_drops_the_rest()
    {
        Assert.Equal("", Run(Open + " solo ragionamento, senza risposta"));
    }

    [Fact]
    public void A_less_than_sign_in_the_text_is_not_a_tag()
    {
        Assert.Equal("2 < 3 e 5 > 4", Run("2 < 3 e 5 > 4"));
    }

    [Fact]
    public void A_split_less_than_sign_is_emitted_at_the_end()
    {
        Assert.Equal("a < b", Run("a <", " b"));
    }

    [Fact]
    public void Two_blocks_are_both_dropped()
    {
        string text = Open + " ragiono. " + Close + "Prima " + Open + " ancora. " + Close + "Seconda";
        Assert.Equal("Prima Seconda", Run(text));
    }

    [Fact]
    public void An_empty_answer_after_the_reasoning_is_empty()
    {
        Assert.Equal("", Run(Open + " ho pensato e basta. " + Close));
    }
}