using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace SayHello.ShortLink.BlockedDomains;

/// <summary>
/// Blocked domains created through the API before <see cref="BlockedDomainName"/> existed were stored without
/// canonicalizing IP literals. Values such as <c>16909060</c>, <c>0x1.2.3.4</c> or <c>::ffff:1.2.3.4</c> never match
/// a target host, and values such as <c>3.4</c> no longer match as a suffix because IP addresses only match exactly.
/// This contributor rewrites them to their canonical form once (it is idempotent), merging duplicates.
/// </summary>
public class BlockedDomainCanonicalizationDataSeedContributor :
    IDataSeedContributor,
    ITransientDependency
{
    private readonly IBlockedDomainRepository _repository;
    private readonly IAsyncQueryableExecuter _asyncExecuter;
    private readonly ICurrentTenant _currentTenant;
    private readonly IUnitOfWorkManager _unitOfWorkManager;

    public ILogger<BlockedDomainCanonicalizationDataSeedContributor> Logger { get; set; } =
        NullLogger<BlockedDomainCanonicalizationDataSeedContributor>.Instance;

    public BlockedDomainCanonicalizationDataSeedContributor(
        IBlockedDomainRepository repository,
        IAsyncQueryableExecuter asyncExecuter,
        ICurrentTenant currentTenant,
        IUnitOfWorkManager unitOfWorkManager)
    {
        _repository = repository;
        _asyncExecuter = asyncExecuter;
        _currentTenant = currentTenant;
        _unitOfWorkManager = unitOfWorkManager;
    }

    public virtual async Task SeedAsync(DataSeedContext context)
    {
        using (_currentTenant.Change(context.TenantId))
        {
            if (_unitOfWorkManager.Current?.Options.IsTransactional == true)
            {
                await CanonicalizeCurrentTenantAsync(context);
                return;
            }

            using (var unitOfWork = _unitOfWorkManager.Begin(
                       requiresNew: true,
                       isTransactional: true))
            {
                try
                {
                    await CanonicalizeCurrentTenantAsync(context);
                    await unitOfWork.CompleteAsync();
                }
                catch
                {
                    await unitOfWork.RollbackAsync(CancellationToken.None);
                    throw;
                }
            }
        }
    }

    private async Task CanonicalizeCurrentTenantAsync(DataSeedContext context)
    {
        var storedDomains = await _asyncExecuter.ToListAsync(
            (await _repository.GetQueryableAsync())
                .Select(x => new { x.Id, x.Domain }));

        var legacyDomains = storedDomains
            .Where(x => !BlockedDomainName.TryNormalize(x.Domain, out var canonical) ||
                        canonical != x.Domain)
            .OrderBy(x => x.Domain, StringComparer.Ordinal)
            .ToList();

        foreach (var legacyDomain in legacyDomains)
        {
            if (!BlockedDomainName.TryNormalize(legacyDomain.Domain, out var canonicalDomain))
            {
                Logger.LogWarning(
                    "Blocked domain {BlockedDomainId} for tenant {TenantId} has the invalid value {Domain} and never matches a host. Delete it and add a valid domain if needed.",
                    legacyDomain.Id,
                    context.TenantId,
                    legacyDomain.Domain);
                continue;
            }

            var legacy = await _repository.GetAsync(legacyDomain.Id);
            var existing = await _repository.FindAsync(x => x.Domain == canonicalDomain);
            if (existing is null)
            {
                legacy.CanonicalizeDomain();
                await _repository.UpdateAsync(legacy, autoSave: true);
                Logger.LogInformation(
                    "Canonicalized blocked domain {BlockedDomainId} for tenant {TenantId} from {LegacyDomain} to {Domain}.",
                    legacy.Id,
                    context.TenantId,
                    legacyDomain.Domain,
                    canonicalDomain);
                continue;
            }

            // Keep the canonical entry. It stays blocking if either entry was blocking, so the cleanup never
            // removes protection that an administrator enabled.
            var isActive = existing.IsActive || legacy.IsActive;
            var reason = existing.Reason ?? legacy.Reason;
            if (isActive != existing.IsActive || reason != existing.Reason)
            {
                existing.Update(reason, isActive);
                await _repository.UpdateAsync(existing, autoSave: true);
            }

            await _repository.DeleteAsync(legacy, autoSave: true);
            Logger.LogWarning(
                "Merged legacy blocked domain {LegacyBlockedDomainId} ({LegacyDomain}) into {BlockedDomainId} ({Domain}) for tenant {TenantId}.",
                legacy.Id,
                legacyDomain.Domain,
                existing.Id,
                canonicalDomain,
                context.TenantId);
        }
    }
}
