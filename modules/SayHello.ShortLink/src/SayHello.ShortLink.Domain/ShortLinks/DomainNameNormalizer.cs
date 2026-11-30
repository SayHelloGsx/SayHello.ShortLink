using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace SayHello.ShortLink.ShortLinks;

/// <summary>
/// Produces the single canonical form of a host that every host comparison in the module uses:
/// target URL validation, blocked domain storage and matching, and the redirect-time blocked domain cache.
/// </summary>
public static class DomainNameNormalizer
{
    /// <summary>
    /// Returns the canonical host. DNS names are trimmed, lose their trailing dot, are IDN-encoded and lower-cased.
    /// IP literals in any notation accepted by <see cref="IPAddress.TryParse(string, out IPAddress)"/>
    /// (for example <c>0x1.2.3.4.</c>, <c>16909060</c> or <c>[::ffff:1.2.3.4]</c>) become their canonical text form,
    /// and IPv4-mapped IPv6 addresses become the IPv4 address they map to.
    /// </summary>
    public static string Normalize(string host)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);

        var trimmedHost = host.Trim().TrimEnd('.');
        if (TryParseIpAddress(trimmedHost, out var address))
        {
            return address.ToString();
        }

        var asciiHost = new IdnMapping().GetAscii(trimmedHost);

        if (asciiHost.Length > ShortLinkConsts.MaxHostLength)
        {
            throw new ArgumentOutOfRangeException(nameof(host));
        }

        return asciiHost.ToLowerInvariant();
    }

    /// <summary>
    /// Parses an IP literal (optionally in brackets) into its canonical address. IPv4-mapped IPv6 addresses are
    /// mapped to IPv4. Literals with an IPv6 zone index are not treated as IP addresses because they are only
    /// meaningful on the local link.
    /// </summary>
    public static bool TryParseIpAddress(
        string? host,
        [NotNullWhen(true)] out IPAddress? address)
    {
        address = null;
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var literal = host.Trim();
        var hadBrackets = literal.Length > 2 && literal[0] == '[' && literal[^1] == ']';
        if (hadBrackets)
        {
            literal = literal[1..^1];
        }

        // IPAddress.TryParse alone also accepts values such as "[::1]:80", so the literal must be a host as well.
        if (literal.Contains('%') ||
            Uri.CheckHostName(literal) is not (UriHostNameType.IPv4 or UriHostNameType.IPv6) ||
            !IPAddress.TryParse(literal, out var parsed) ||
            (hadBrackets && parsed.AddressFamily != AddressFamily.InterNetworkV6))
        {
            return false;
        }

        address = parsed.IsIPv4MappedToIPv6 ? parsed.MapToIPv4() : parsed;
        return true;
    }

    /// <summary>
    /// Extracts the IPv4 address embedded in an address of the NAT64 well-known prefix <c>64:ff9b::/96</c> (RFC 6052).
    /// </summary>
    public static bool TryGetNat64EmbeddedIPv4(
        IPAddress address,
        [NotNullWhen(true)] out IPAddress? ipv4Address)
    {
        ipv4Address = null;
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return false;
        }

        var bytes = address.GetAddressBytes();
        if (bytes[0] != 0x00 || bytes[1] != 0x64 || bytes[2] != 0xFF || bytes[3] != 0x9B)
        {
            return false;
        }

        for (var i = 4; i < 12; i++)
        {
            if (bytes[i] != 0)
            {
                return false;
            }
        }

        ipv4Address = new IPAddress(bytes.AsSpan(12, 4));
        return true;
    }

    public static bool IsSameOrSubdomainOf(string host, string candidateParent)
    {
        return host.Equals(candidateParent, StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith("." + candidateParent, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns the blocked domain values that apply to a host. A DNS name matches itself and each of its parent
    /// domains; suffixes that are IP literals are skipped. An IP address only matches its canonical form exactly,
    /// plus the embedded IPv4 address for a NAT64 well-known prefix address.
    /// </summary>
    public static IReadOnlyList<string> GetMatchCandidates(string host)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);

        var normalizedHost = Normalize(host);
        if (TryParseIpAddress(normalizedHost, out var address))
        {
            var addressCandidates = new List<string> { address.ToString() };
            if (TryGetNat64EmbeddedIPv4(address, out var embeddedIPv4))
            {
                addressCandidates.Add(embeddedIPv4.ToString());
            }

            return addressCandidates;
        }

        var candidates = new List<string>();
        var current = normalizedHost;

        while (true)
        {
            if (!TryParseIpAddress(current, out _))
            {
                candidates.Add(current);
            }

            var separatorIndex = current.IndexOf('.');
            if (separatorIndex < 0)
            {
                return candidates;
            }

            current = current[(separatorIndex + 1)..];
        }
    }
}
