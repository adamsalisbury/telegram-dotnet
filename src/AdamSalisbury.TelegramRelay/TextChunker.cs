namespace AdamSalisbury.TelegramRelay;

internal static class TextChunker
{
    /// <summary>
    /// Splits <paramref name="text"/> into pieces of at most <paramref name="size"/> characters. Prefers to break
    /// after a newline in the second half of a piece, never splits a surrogate pair, and drops blank pieces,
    /// which Telegram rejects.
    /// </summary>
    public static IReadOnlyList<string> Split(string text, int size)
    {
        List<string> chunks = [];
        int start = 0;

        while (start < text.Length)
        {
            int length = Math.Min(size, text.Length - start);

            if (start + length < text.Length)
            {
                int newline = text.LastIndexOf('\n', start + length - 1, length);

                if (newline >= start + (size / 2))
                {
                    length = newline - start + 1;
                }
                else if (char.IsHighSurrogate(text[start + length - 1]))
                {
                    length--;
                }
            }

            string chunk = text.Substring(start, length);

            if (!string.IsNullOrWhiteSpace(chunk))
            {
                chunks.Add(chunk);
            }

            start += length;
        }

        return chunks;
    }
}
