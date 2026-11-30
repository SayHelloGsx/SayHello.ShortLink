using Shouldly;
using Xunit;

namespace SayHello.ShortLink.ShortLinks;

public class DomainNameNormalizerTests
{
    [Theory]
    [InlineData(" Example.COM. ", "example.com")]
    [InlineData("Bücher.Example", "xn--bcher-kva.example")]
    [InlineData("1.2.3.4", "1.2.3.4")]
    [InlineData("1.2.3.4.", "1.2.3.4")]
    [InlineData("0x1.2.3.4.", "1.2.3.4")]
    [InlineData("16909060.", "1.2.3.4")]
    [InlineData("1.2.772.", "1.2.3.4")]
    [InlineData("::ffff:1.2.3.4", "1.2.3.4")]
    [InlineData("::FFFF:102:304", "1.2.3.4")]
    [InlineData("[::ffff:1.2.3.4]", "1.2.3.4")]
    [InlineData("[2001:DB8:0:0:0:0:0:1]", "2001:db8::1")]
    [InlineData("64:ff9b::102:304", "64:ff9b::102:304")]
    public void Normalize_Should_Return_The_Canonical_Host(string host, string expected)
    {
        DomainNameNormalizer.Normalize(host).ShouldBe(expected);
    }

    [Theory]
    [InlineData("1.2.3.4", new[] { "1.2.3.4" })]
    [InlineData("::ffff:1.2.3.4", new[] { "1.2.3.4" })]
    [InlineData("16909060.", new[] { "1.2.3.4" })]
    [InlineData("64:ff9b::102:304", new[] { "64:ff9b::102:304", "1.2.3.4" })]
    [InlineData("2001:db8::1", new[] { "2001:db8::1" })]
    [InlineData("deep.sub.example.com", new[] { "deep.sub.example.com", "sub.example.com", "example.com", "com" })]
    [InlineData("a.1.2.3.4", new[] { "a.1.2.3.4" })]
    public void GetMatchCandidates_Should_Split_Dns_Names_Only(string host, string[] expected)
    {
        DomainNameNormalizer.GetMatchCandidates(host).ShouldBe(expected);
    }

    [Fact]
    public void GetMatchCandidates_Should_Not_Treat_An_Ip_Suffix_As_A_Parent()
    {
        DomainNameNormalizer.GetMatchCandidates("9.9.3.4").ShouldNotContain("3.4");
        DomainNameNormalizer.GetMatchCandidates("9.9.3.4").ShouldNotContain("3.0.0.4");
    }
}
