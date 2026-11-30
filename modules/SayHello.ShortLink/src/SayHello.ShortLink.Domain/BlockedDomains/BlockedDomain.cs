using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace SayHello.ShortLink.BlockedDomains;

public class BlockedDomain : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }

    public virtual string Domain { get; protected set; } = string.Empty;

    public virtual string? Reason { get; protected set; }

    public virtual bool IsActive { get; protected set; }

    protected BlockedDomain()
    {
    }

    public BlockedDomain(
        Guid id,
        Guid? tenantId,
        string domain,
        string? reason = null)
        : base(id)
    {
        TenantId = tenantId;
        Domain = BlockedDomainName.Normalize(domain);
        IsActive = true;
        SetReason(reason);
    }

    public virtual void Update(string? reason, bool isActive)
    {
        SetReason(reason);
        IsActive = isActive;
    }

    /// <summary>
    /// Rewrites a value stored before IP literals were canonicalized (for example <c>16909060</c> or
    /// <c>::ffff:1.2.3.4</c>) to the canonical form used for matching. Canonical values are left unchanged.
    /// </summary>
    /// <returns><c>true</c> when the stored value changed.</returns>
    public virtual bool CanonicalizeDomain()
    {
        var canonicalDomain = BlockedDomainName.Normalize(Domain);
        if (canonicalDomain == Domain)
        {
            return false;
        }

        Domain = canonicalDomain;
        return true;
    }

    private void SetReason(string? reason)
    {
        Reason = reason.IsNullOrWhiteSpace()
            ? null
            : Check.Length(reason!.Trim(), nameof(reason), BlockedDomainConsts.MaxReasonLength);
    }
}
