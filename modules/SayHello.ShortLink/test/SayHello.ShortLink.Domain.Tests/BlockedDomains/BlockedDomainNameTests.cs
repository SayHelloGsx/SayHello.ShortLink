using Shouldly;
using Volo.Abp;
using Xunit;

namespace SayHello.ShortLink.BlockedDomains;

public class BlockedDomainNameTests
{
    [Theory]
    [InlineData(" Example.COM. ", "example.com")]
    [InlineData("localhost", "localhost")]
    [InlineData("Bücher.Example", "xn--bcher-kva.example")]
    [InlineData("3405803781", "203.0.113.5")]
    [InlineData("5", "0.0.0.5")]
    [InlineData("2001:DB8::1", "2001:db8::1")]
    [InlineData("[2001:DB8::1]", "2001:db8::1")]
    [InlineData("::FFFF:CB00:7105", "203.0.113.5")]
    [InlineData("[::ffff:1.2.3.4]", "1.2.3.4")]
    [InlineData("16909060", "1.2.3.4")]
    [InlineData("0x1.2.3.4.", "1.2.3.4")]
    [InlineData("1.2.772", "1.2.3.4")]
    [InlineData("64:FF9B::102:304", "64:ff9b::102:304")]
    public void TryNormalize_Should_Return_Dns_Names_And_Canonical_Ip_Addresses(
        string domain,
        string expected)
    {
        BlockedDomainName.TryNormalize(domain, out var normalizedDomain).ShouldBeTrue();

        normalizedDomain.ShouldBe(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("example.com:443")]
    [InlineData("fe80::1%eth0")]
    [InlineData("[fe80::1%3]")]
    [InlineData("[2001:db8::1]:443")]
    [InlineData("1.2.3.4:80")]
    [InlineData("[1.2.3.4]")]
    public void TryNormalize_Should_Reject_Values_That_Are_Not_A_Host(string? domain)
    {
        BlockedDomainName.TryNormalize(domain, out var normalizedDomain).ShouldBeFalse();

        normalizedDomain.ShouldBeNull();
    }

    [Fact]
    public void Normalize_Should_Throw_A_Localized_Business_Exception()
    {
        var exception = Should.Throw<BusinessException>(() =>
            BlockedDomainName.Normalize(" example.com/path "));

        exception.Code.ShouldBe(ShortLinkErrorCodes.InvalidBlockedDomain);
        exception.Data["Domain"].ShouldBe("example.com/path");
    }
}
