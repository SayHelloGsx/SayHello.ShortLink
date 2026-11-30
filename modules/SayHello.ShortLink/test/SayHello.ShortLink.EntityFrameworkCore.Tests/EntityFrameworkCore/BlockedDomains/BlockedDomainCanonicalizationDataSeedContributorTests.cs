using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using SayHello.ShortLink.EntityFrameworkCore;
using Shouldly;
using Volo.Abp.Data;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Guids;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace SayHello.ShortLink.BlockedDomains;

public class BlockedDomainCanonicalizationDataSeedContributorTests : ShortLinkEntityFrameworkCoreTestBase
{
    private readonly IBlockedDomainRepository _repository;
    private readonly ICurrentTenant _currentTenant;
    private readonly IGuidGenerator _guidGenerator;
    private readonly IDbContextProvider<ShortLinkDbContext> _dbContextProvider;

    public BlockedDomainCanonicalizationDataSeedContributorTests()
    {
        _repository = GetRequiredService<IBlockedDomainRepository>();
        _currentTenant = GetRequiredService<ICurrentTenant>();
        _guidGenerator = GetRequiredService<IGuidGenerator>();
        _dbContextProvider = GetRequiredService<IDbContextProvider<ShortLinkDbContext>>();
    }

    [Fact]
    public async Task SeedAsync_Should_Canonicalize_Legacy_Entries_And_Merge_Duplicates_Idempotently()
    {
        var tenantId = Guid.NewGuid();
        var otherTenantId = Guid.NewGuid();

        await InsertRawDomainAsync(tenantId, "0x1.2.3.4", "Hex notation", isActive: true);
        await InsertRawDomainAsync(tenantId, "16909060", "Integer notation", isActive: false);
        await InsertRawDomainAsync(tenantId, "::ffff:1.2.3.4", "Mapped notation", isActive: true);
        await InsertRawDomainAsync(tenantId, "3.4", "Shorthand IPv4", isActive: true);
        await InsertRawDomainAsync(tenantId, "example.com/bad", "Invalid legacy row", isActive: true);
        await InsertRawDomainAsync(tenantId, "9.9.9.9", "Already canonical", isActive: true);

        // Existing inactive canonical entry + active legacy duplicate: merged entry must remain active.
        await InsertRawDomainAsync(tenantId, "8.8.8.8", null, isActive: false);
        await InsertRawDomainAsync(tenantId, "0x8.8.8.8", "Active legacy reason", isActive: true);

        // Other tenant must stay untouched when seeding tenantId.
        await InsertRawDomainAsync(otherTenantId, "16909060", "Other tenant", isActive: true);

        var contributor = new BlockedDomainCanonicalizationDataSeedContributor(
            _repository,
            GetRequiredService<IAsyncQueryableExecuter>(),
            _currentTenant,
            GetRequiredService<IUnitOfWorkManager>());

        await contributor.SeedAsync(new DataSeedContext(tenantId));
        await contributor.SeedAsync(new DataSeedContext(tenantId));

        using (_currentTenant.Change(tenantId))
        {
            var domains = await WithUnitOfWorkAsync(() => _repository.GetListAsync());

            domains.Select(x => x.Domain).ShouldBe(
                new[] { "1.2.3.4", "3.0.0.4", "8.8.8.8", "9.9.9.9", "example.com/bad" },
                ignoreOrder: true);

            var mergedOne = domains.Single(x => x.Domain == "1.2.3.4");
            mergedOne.IsActive.ShouldBeTrue();
            mergedOne.Reason.ShouldBe("Hex notation");

            var mergedEight = domains.Single(x => x.Domain == "8.8.8.8");
            mergedEight.IsActive.ShouldBeTrue();
            mergedEight.Reason.ShouldBe("Active legacy reason");

            domains.Single(x => x.Domain == "3.0.0.4").Reason.ShouldBe("Shorthand IPv4");
            domains.Single(x => x.Domain == "9.9.9.9").Reason.ShouldBe("Already canonical");
        }

        using (_currentTenant.Change(otherTenantId))
        {
            var otherDomains = await WithUnitOfWorkAsync(() => _repository.GetListAsync());
            otherDomains.ShouldHaveSingleItem().Domain.ShouldBe("16909060");
        }

        await contributor.SeedAsync(new DataSeedContext(otherTenantId));

        using (_currentTenant.Change(otherTenantId))
        {
            var otherDomains = await WithUnitOfWorkAsync(() => _repository.GetListAsync());
            otherDomains.ShouldHaveSingleItem().Domain.ShouldBe("1.2.3.4");
        }
    }

    private async Task InsertRawDomainAsync(
        Guid? tenantId,
        string rawDomain,
        string? reason,
        bool isActive)
    {
        using (_currentTenant.Change(tenantId))
        {
            await WithUnitOfWorkAsync(async () =>
            {
                var placeholder = $"legacy-{Guid.NewGuid():N}.example";
                var entity = new BlockedDomain(_guidGenerator.Create(), tenantId, placeholder, reason);
                if (!isActive)
                {
                    entity.Update(reason, isActive: false);
                }

                await _repository.InsertAsync(entity, autoSave: true);

                var dbContext = await _dbContextProvider.GetDbContextAsync();
                await dbContext.BlockedDomains
                    .Where(x => x.Id == entity.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Domain, rawDomain));
            });
        }
    }
}
