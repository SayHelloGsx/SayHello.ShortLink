using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using NSubstitute;
using SayHello.ShortLink.BlockedDomains;
using SayHello.ShortLink.ShortLinkDomains;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace SayHello.ShortLink.ShortLinks;

public class TargetUrlValidatorTests
{
    private readonly IBlockedDomainRepository _blockedDomains =
        Substitute.For<IBlockedDomainRepository>();

    private readonly IHostAddressResolver _resolver =
        Substitute.For<IHostAddressResolver>();

    private readonly IShortLinkDomainRepository _shortLinkDomains =
        Substitute.For<IShortLinkDomainRepository>();

    [Fact]
    public async Task ValidateAsync_Should_Normalize_Public_Http_Url()
    {
        _resolver
            .ResolveAsync("example.com", Arg.Any<CancellationToken>())
            .Returns(new List<IPAddress> { IPAddress.Parse("93.184.216.34") });
        var validator = CreateValidator();

        var result = await validator.ValidateAsync("HTTPS://Example.COM:443/a?b=1");

        result.NormalizedHost.ShouldBe("example.com");
        result.NormalizedUrl.ShouldBe("https://example.com/a?b=1");
    }

    [Theory]
    [InlineData("http://127.0.0.1")]
    [InlineData("http://10.0.0.1")]
    [InlineData("http://169.254.1.1")]
    [InlineData("http://[::1]")]
    [InlineData("http://[fc00::1]")]
    [InlineData("http://[::ffff:10.0.0.1]")]
    [InlineData("http://0x7f.1./")]
    [InlineData("http://[64:ff9b::a00:1]")]
    [InlineData("http://[fe80::1%25eth0]")]
    public async Task ValidateAsync_Should_Reject_NonPublic_Literal_Address(string target)
    {
        var validator = CreateValidator();

        var exception = await Should.ThrowAsync<BusinessException>(
            () => validator.ValidateAsync(target));

        exception.Code.ShouldBe(ShortLinkErrorCodes.UnsafeTargetUrl);
    }

    // 1.2.3.4 is a public address, so the blocked domain lookup is the only check that can reject these URLs.
    [Theory]
    [InlineData("http://1.2.3.4/")]
    [InlineData("http://0x1.2.3.4/")]
    [InlineData("http://1.2.3.4./")]
    [InlineData("http://[::ffff:1.2.3.4]/")]
    [InlineData("http://[::FFFF:102:304]/")]
    [InlineData("http://0x1.2.3.4./")]
    [InlineData("http://16909060./")]
    [InlineData("http://1.2.772./")]
    [InlineData("http://01.02.03.04./")]
    public async Task ValidateAsync_Should_Look_Up_Every_Ip_Notation_By_Its_Canonical_Address(string target)
    {
        _blockedDomains
            .IsBlockedAsync("1.2.3.4", Arg.Any<CancellationToken>())
            .Returns(true);
        var validator = CreateValidator();

        var exception = await Should.ThrowAsync<BusinessException>(
            () => validator.ValidateAsync(target));

        exception.Code.ShouldBe(ShortLinkErrorCodes.BlockedTargetDomain);
        exception.Data["Host"].ShouldBe("1.2.3.4");
        await _resolver.DidNotReceiveWithAnyArgs()
            .ResolveAsync(default!, default);
    }

    [Theory]
    [InlineData("http://[::ffff:1.2.3.4]/a?b=1", "http://1.2.3.4/a?b=1")]
    [InlineData("http://16909060.:8080/a", "http://1.2.3.4:8080/a")]
    [InlineData("https://[2001:4860:4860:0:0:0:0:8888]/", "https://[2001:4860:4860::8888]/")]
    public async Task ValidateAsync_Should_Store_The_Canonical_Ip_Address(
        string target,
        string expectedUrl)
    {
        var validator = CreateValidator();

        var result = await validator.ValidateAsync(target);

        result.NormalizedUrl.ShouldBe(expectedUrl);
    }

    [Fact]
    public async Task ValidateAsync_Should_Reject_Host_When_Dns_Returns_Private_Address()
    {
        _resolver
            .ResolveAsync("example.com", Arg.Any<CancellationToken>())
            .Returns(new List<IPAddress> { IPAddress.Parse("192.168.1.10") });
        var validator = CreateValidator();

        var exception = await Should.ThrowAsync<BusinessException>(
            () => validator.ValidateAsync("https://example.com"));

        exception.Code.ShouldBe(ShortLinkErrorCodes.UnsafeTargetUrl);
    }

    [Fact]
    public async Task ValidateAsync_Should_Reject_Blocked_Domain_And_Subdomains()
    {
        _blockedDomains
            .IsBlockedAsync("sub.example.com", Arg.Any<CancellationToken>())
            .Returns(true);
        var validator = CreateValidator();

        var exception = await Should.ThrowAsync<BusinessException>(
            () => validator.ValidateAsync("https://sub.example.com"));

        exception.Code.ShouldBe(ShortLinkErrorCodes.BlockedTargetDomain);
    }

    [Fact]
    public async Task ValidateAsync_Should_Reject_Own_Host()
    {
        var options = new ShortLinkSecurityOptions();
        options.OwnHosts.Add("go.example.com");
        var validator = CreateValidator(options);

        var exception = await Should.ThrowAsync<BusinessException>(
            () => validator.ValidateAsync("https://go.example.com/another-code"));

        exception.Code.ShouldBe(ShortLinkErrorCodes.UnsafeTargetUrl);
    }

    [Fact]
    public async Task ValidateAsync_Should_Reject_A_Configured_Origin()
    {
        _shortLinkDomains
            .IsHostConfiguredAsync(
                "xn--bcher-kva.example",
                Arg.Any<CancellationToken>())
            .Returns(true);
        var validator = CreateValidator();

        var exception = await Should.ThrowAsync<BusinessException>(
            () => validator.ValidateAsync("http://BÜCHER.example:8080/another-code"));

        exception.Code.ShouldBe(ShortLinkErrorCodes.UnsafeTargetUrl);
        await _resolver.DidNotReceiveWithAnyArgs()
            .ResolveAsync(default!, default);
    }

    private TargetUrlValidator CreateValidator(ShortLinkSecurityOptions? options = null)
    {
        return new TargetUrlValidator(
            _blockedDomains,
            _shortLinkDomains,
            _resolver,
            Options.Create(options ?? new ShortLinkSecurityOptions()));
    }
}
