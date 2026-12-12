namespace AdamSalisbury.TelegramRelay.Tests;

public sealed class TextChunkerTests
{
    [Fact]
    public void Splits_at_the_size_limit()
    {
        IReadOnlyList<string> chunks = TextChunker.Split(new string('a', 10), 4);

        Assert.Equal(["aaaa", "aaaa", "aa"], chunks);
    }

    [Fact]
    public void Prefers_to_break_after_a_newline_in_the_second_half()
    {
        IReadOnlyList<string> chunks = TextChunker.Split("aaaaaaa\nbbbbbbbb", 10);

        Assert.Equal(["aaaaaaa\n", "bbbbbbbb"], chunks);
    }

    [Fact]
    public void Drops_blank_pieces()
    {
        IReadOnlyList<string> chunks = TextChunker.Split("aaaa\n   ", 5);

        Assert.Equal(["aaaa\n"], chunks);
    }

    [Fact]
    public void Never_splits_a_surrogate_pair()
    {
        string text = "abc😀def";

        IReadOnlyList<string> chunks = TextChunker.Split(text, 4);

        Assert.Equal("abc", chunks[0]);
        Assert.Equal("😀de", chunks[1]);
        Assert.Equal(text, string.Concat(chunks));
    }
}
