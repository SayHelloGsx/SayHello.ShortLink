using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using SayHello.ShortLink.Common.BlockedDomains;
using SayHello.ShortLink.EntityFrameworkCore;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace SayHello.ShortLink.BlockedDomains;

public class BlockedDomainCacheTests : ShortLinkEntityFrameworkCoreTestBase
{
    private readonly IBlockedDomainCache _cache;
    private readonly IBlockedDomainRepository _repository;
    private readonly IGuidGenerator _guidGenerator;

    public BlockedDomainCacheTests()
    {
        _cache = GetRequiredService<IBlockedDomainCache>();
        _repository = GetRequiredService<IBlockedDomainRepository>();
        _guidGenerator = GetRequiredService<IGuidGenerator>();
    }

    [Fact]
    public async Task InvalidateAsync_Should_Refresh_Known_Subdomain_Cache()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var domain = $"{suffix}.example";
        var subdomain = $"deep.{domain}";

        (await _cache.GetAsync(subdomain)).IsBlocked.ShouldBeFalse();

        var blockedDomain = new BlockedDomain(
            _guidGenerator.Create(),
            null,
            domain,
            "Blocked for testing");
        await WithUnitOfWorkAsync(() =>
            _repository.InsertAsync(blockedDomain, autoSave: true));

        (await _cache.GetAsync(subdomain)).IsBlocked.ShouldBeFalse();

        await _cache.InvalidateAsync(domain);
        var blocked = await _cache.GetAsync(subdomain);
        blocked.IsBlocked.ShouldBeTrue();
        blocked.MatchedDomain.ShouldBe(domain);
        blocked.Reason.ShouldBe("Blocked for testing");

        await WithUnitOfWorkAsync(() =>
            _repository.DeleteAsync(blockedDomain, autoSave: true));
        await _cache.InvalidateAsync(domain);
        (await _cache.GetAsync(subdomain)).IsBlocked.ShouldBeFalse();
    }

    [Fact]
    public async Task GetAsync_Should_Return_The_Most_Specific_Active_Parent()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var parent = $"{suffix}.example";
        var child = $"child.{parent}";
        var disabled = $"disabled.{parent}";

        await WithUnitOfWorkAsync(async () =>
        {
            await _repository.InsertAsync(
                new BlockedDomain(_guidGenerator.Create(), null, parent, "Parent"),
                autoSave: true);
            await _repository.InsertAsync(
                new BlockedDomain(_guidGenerator.Create(), null, child, "Child"),
                autoSave: true);
            var disabledEntity = new BlockedDomain(
                _guidGenerator.Create(),
                null,
                disabled,
                "Disabled");
            disabledEntity.Update("Disabled", isActive: false);
            await _repository.InsertAsync(disabledEntity, autoSave: true);
        });

        var childMatch = await _cache.GetAsync($"deep.{child}");
        childMatch.MatchedDomain.ShouldBe(child);
        childMatch.Reason.ShouldBe("Child");

        var disabledMatch = await _cache.GetAsync(disabled);
        disabledMatch.MatchedDomain.ShouldBe(parent);
        disabledMatch.Reason.ShouldBe("Parent");
    }

    [Fact]
    public async Task Legacy_Numeric_Suffix_Entry_Should_Not_Match_Unrelated_Ips()
    {
        var tenantId = Guid.NewGuid();
        var currentTenant = GetRequiredService<ICurrentTenant>();
        var dbContextProvider = GetRequiredService<IDbContextProvider<ShortLinkDbContext>>();

        using (currentTenant.Change(tenantId))
        {
            var entry = new BlockedDomain(_guidGenerator.Create(), tenantId, "3.4", "Legacy entry");
            await WithUnitOfWorkAsync(async () =>
            {
                await _repository.InsertAsync(entry, autoSave: true);
                // Rewrite to raw "3.4" to simulate a record inserted before BlockedDomainName canonicalization.
                var dbContext = await dbContextProvider.GetDbContextAsync();
                await dbContext.BlockedDomains
                    .Where(x => x.Id == entry.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Domain, "3.4"));
            });

            (await WithUnitOfWorkAsync(() => _repository.IsBlockedAsync("9.9.3.4"))).ShouldBeFalse();
            (await WithUnitOfWorkAsync(() => _repository.IsBlockedAsync("5.6.3.4"))).ShouldBeFalse();
            (await WithUnitOfWorkAsync(() => _repository.IsBlockedAsync("::ffff:1.2.3.4"))).ShouldBeFalse();
            (await _cache.GetAsync("9.9.3.4")).IsBlocked.ShouldBeFalse();
            (await _cache.GetAsync("[::ffff:1.2.3.4]")).IsBlocked.ShouldBeFalse();
        }
    }

    [Fact]
    public async Task InvalidateAsync_Should_Refresh_Equivalent_Ip_And_Nat64_Hosts()
    {
        var tenantId = Guid.NewGuid();
        var currentTenant = GetRequiredService<ICurrentTenant>();

        using (currentTenant.Change(tenantId))
        {
            (await _cache.GetAsync("[::ffff:1.2.3.4]")).IsBlocked.ShouldBeFalse();
            (await _cache.GetAsync("16909060.")).IsBlocked.ShouldBeFalse();
            (await _cache.GetAsync("64:ff9b::102:304")).IsBlocked.ShouldBeFalse();

            var blockedIp = new BlockedDomain(_guidGenerator.Create(), tenantId, "1.2.3.4", "Blocked IP");
            await WithUnitOfWorkAsync(() => _repository.InsertAsync(blockedIp, autoSave: true));

            // Still cached as unblocked until invalidated.
            (await _cache.GetAsync("64:ff9b::102:304")).IsBlocked.ShouldBeFalse();

            await _cache.InvalidateAsync("1.2.3.4");

            foreach (var host in new[] { "1.2.3.4", "[::ffff:1.2.3.4]", "16909060.", "0x1.2.3.4.", "1.2.772.", "64:ff9b::102:304" })
            {
                var cached = await _cache.GetAsync(host);
                cached.IsBlocked.ShouldBeTrue();
                cached.MatchedDomain.ShouldBe("1.2.3.4");
                cached.Reason.ShouldBe("Blocked IP");
            }

            await WithUnitOfWorkAsync(() => _repository.DeleteAsync(blockedIp, autoSave: true));
            await _cache.InvalidateAsync("1.2.3.4");

            (await _cache.GetAsync("[::ffff:1.2.3.4]")).IsBlocked.ShouldBeFalse();
            (await _cache.GetAsync("64:ff9b::102:304")).IsBlocked.ShouldBeFalse();
        }
    }
}
