using System.Text;

namespace AiLocalVoiceServer.Services;

/// <summary>
/// Removes the reasoning of the models that think out loud: some of them write
/// <...before the real answer, and the client (the robot) would show it in the balloon and
/// speak it with the voice, as if it were the reply.
///
/// It works on the token stream, because the text arrives a few characters at a time and a
/// tag can be split across two tokens: the characters that could be the beginning of a tag
/// are held back until the next token, then emitted or dropped. A reply without the block
/// passes through untouched.
/// </summary>
public sealed class ThinkFilter
{
    // The tags of the reasoning, built from pieces: the source stays plain ASCII.
    private const string OpenTag = "<" + "think" + ">";
    private const string CloseTag = "<" + "/think" + ">";

    private bool _inThink;
    private string _tail = "";  // what could be the beginning of a tag, not decided yet

    /// <summary>True when the answer had a reasoning block (for the log).</summary>
    public bool WasFiltering { get; private set; }

    /// <summary>The clean part of a chunk of the answer.</summary>
    public string Filter(string? chunk)
    {
        if (string.IsNullOrEmpty(chunk)) return string.Empty;

        var text = _tail + chunk;
        _tail = "";
        var outSb = new StringBuilder(text.Length);
        int i = 0;

        while (i < text.Length)
        {
            if (_inThink)
            {
                // Everything up to the end of the reasoning is dropped.
                int k = text.IndexOf(CloseTag, i, StringComparison.Ordinal);
                if (k < 0)
                {
                    _tail = KeepPossibleTag(text, i, CloseTag);
                    WasFiltering = true;
                    break;  // the rest is reasoning
                }
                i = k + CloseTag.Length;
                _inThink = false;
            }
            else
            {
                int k = text.IndexOf(OpenTag, i, StringComparison.Ordinal);
                if (k < 0)
                {
                    string tail = KeepPossibleTag(text, i, OpenTag);
                    int end = text.Length - tail.Length;
                    if (end > i) outSb.Append(text, i, end - i);
                    _tail = tail;
                    break;
                }
                if (k > i) outSb.Append(text, i, k - i);
                i = k + OpenTag.Length;
                _inThink = true;
                WasFiltering = true;
            }
        }

        return outSb.ToString();
    }

    /// <summary>
    /// The end of the answer: what is left is emitted only if it is normal text (a partial
    /// tag at the end is not a tag) and dropped if the model never closed the reasoning.
    /// </summary>
    public string Flush()
    {
        if (_inThink)
        {
            _tail = "";
            return string.Empty;
        }
        string rest = _tail;
        _tail = "";
        return rest;
    }

    /// <summary>
    /// The characters at the end of the text that are the beginning of a tag: they must
    /// wait for the next token, or a tag split in two would not be recognised.
    /// </summary>
    private static string KeepPossibleTag(string text, int from, string tag)
    {
        int max = Math.Min(tag.Length - 1, text.Length - from);
        for (int len = max; len > 0; len--)
        {
            if (string.Compare(text, text.Length - len, tag, 0, len, StringComparison.Ordinal) == 0)
                return text.Substring(text.Length - len);
        }
        return string.Empty;
    }
}