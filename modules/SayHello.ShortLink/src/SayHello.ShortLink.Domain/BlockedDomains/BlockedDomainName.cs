using System;
using System.Diagnostics.CodeAnalysis;
using SayHello.ShortLink.ShortLinks;
using Volo.Abp;

namespace SayHello.ShortLink.BlockedDomains;

/// <summary>
/// A blocked domain entry is a DNS host name or an IP address. IP addresses are stored in
/// their canonical text form (for example <c>[2001:DB8::1]</c> becomes <c>2001:db8::1</c>,
/// <c>16909060</c> and <c>::ffff:1.2.3.4</c> become <c>1.2.3.4</c>) so that they match the
/// normalized host of a target URL. DNS names also block their subdomains; IP addresses only
/// block themselves (see <see cref="DomainNameNormalizer.GetMatchCandidates"/>).
/// </summary>
public static class BlockedDomainName
{
    public static bool TryNormalize(
        string? domain,
        [NotNullWhen(true)] out string? normalizedDomain)
    {
        normalizedDomain = null;
        if (string.IsNullOrWhiteSpace(domain))
        {
            return false;
        }

        string host;
        try
        {
            host = DomainNameNormalizer.Normalize(domain);
        }
        catch (ArgumentException)
        {
            return false;
        }

        // IP literals were already canonicalized by DomainNameNormalizer (including IPv4-mapped IPv6 addresses),
        // exactly as the hosts of target URLs are, so both sides compare equal.
        if (DomainNameNormalizer.TryParseIpAddress(host, out _))
        {
            normalizedDomain = host;
            return true;
        }

        if (host.Contains('%') ||
            Uri.CheckHostName(host) != UriHostNameType.Dns)
        {
            return false;
        }

        normalizedDomain = host;
        return true;
    }

    public static string Normalize(string? domain)
    {
        if (!TryNormalize(domain, out var normalizedDomain))
        {
            throw new BusinessException(ShortLinkErrorCodes.InvalidBlockedDomain)
                .WithData("Domain", domain?.Trim() ?? string.Empty);
        }

        return normalizedDomain;
    }
}
