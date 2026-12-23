using System.Text;

namespace SuperAdmin.Panel.Internal;

/// <summary>Keeps the end of a text, whatever its length.</summary>
internal sealed class TailWriter(int limit, TextWriter? echo) : TextWriter
{
    private readonly StringBuilder _text = new();
    private bool _cut;

    public override Encoding Encoding => Encoding.UTF8;

    public override void Write(char value) => Write(value.ToString());

    public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));

    public override void Write(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        lock (_text)
        {
            echo?.Write(value);
            _text.Append(value);
            if (_text.Length > limit * 4)
            {
                _text.Remove(0, _text.Length - (limit * 2));
                _cut = true;
            }
        }
    }

    public override string ToString()
    {
        lock (_text)
        {
            var text = Tail(_text.ToString(), limit);
            return _cut && !text.StartsWith('…') ? "…" + text : text;
        }
    }

    /// <summary>The end of a text, with "…" before it when something was cut.</summary>
    public static string Tail(string text, int limit)
    {
        if (text.Length <= limit)
        {
            return text;
        }

        var from = text.Length - limit;
        return "…" + text[(char.IsLowSurrogate(text[from]) ? from + 1 : from)..];
    }
}
