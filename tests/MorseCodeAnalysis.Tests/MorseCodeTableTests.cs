using MorseCodeAnalysis.Core;

namespace MorseCodeAnalysis.Tests;

public class MorseCodeTableTests
{
    [Theory]
    [InlineData(".-", "A")]
    [InlineData("--..", "Z")]
    [InlineData("-----", "0")]
    [InlineData("..--..", "?")]
    [InlineData("...-.-", "<SK>")]
    public void Decode_KnownCode_ReturnsText(string code, string expected) => Assert.Equal(expected, MorseCodeTable.Decode(code));

    [Fact]
    public void Decode_UnknownCode_ReturnsPlaceholderInsteadOfGuessing()
    {
        Assert.Equal(MorseCodeTable.Unknown, MorseCodeTable.Decode(".-.-.-.-"));
        Assert.False(MorseCodeTable.IsKnown(".-.-.-.-"));
    }

    [Fact]
    public void Encode_ThenDecode_RoundTripsEveryCharacter()
    {
        foreach (char c in "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,?'!/()&:;=+-_\"$@")
            Assert.Equal(c.ToString(), MorseCodeTable.Decode(MorseCodeTable.Encode(c)!));
    }

    [Fact]
    public void EncodeText_SeparatesLettersAndWords() => Assert.Equal("... --- ... / .-", MorseCodeTable.EncodeText("sos  a"));
}
