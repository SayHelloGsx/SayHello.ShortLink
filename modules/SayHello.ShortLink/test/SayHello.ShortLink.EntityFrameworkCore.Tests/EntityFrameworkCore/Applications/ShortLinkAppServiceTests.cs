using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using SayHello.ShortLink.BlockedDomains;
using SayHello.ShortLink.Common.BlockedDomains;
using SayHello.ShortLink.EntityFrameworkCore;
using SayHello.ShortLink.Public.ShortLinks;
using SayHello.ShortLink.ShortLinkDomains;
using Shouldly;
using Volo.Abp;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Users;
using Xunit;

namespace SayHello.ShortLink.ShortLinks;

public class ShortLinkAppServiceTests : ShortLinkEntityFrameworkCoreTestBase, IAsyncLifetime
{
    private readonly IShortLinkAppService _appService;
    private readonly IShortLinkRedirectAppService _redirectAppService;
    private readonly IShortLinkRepository _repository;
    private readonly ICurrentUser _currentUser;
    private readonly IBlockedDomainRepository _blockedDomainRepository;
    private readonly IBlockedDomainCache _blockedDomainCache;
    private readonly IGuidGenerator _guidGenerator;

    public ShortLinkAppServiceTests()
    {
        _appService = GetRequiredService<IShortLinkAppService>();
        _redirectAppService = GetRequiredService<IShortLinkRedirectAppService>();
        _repository = GetRequiredService<IShortLinkRepository>();
        _currentUser = GetRequiredService<ICurrentUser>();
        _blockedDomainRepository = GetRequiredService<IBlockedDomainRepository>();
        _blockedDomainCache = GetRequiredService<IBlockedDomainCache>();
        _guidGenerator = GetRequiredService<IGuidGenerator>();
    }

    public async Task InitializeAsync()
    {
        await WithUnitOfWorkAsync(async () =>
        {
            var domain = await GetRequiredService<ShortLinkDomainManager>()
                .CreateAsync("https://go.example.test");
            await GetRequiredService<IShortLinkDomainRepository>()
                .InsertAsync(domain, autoSave: true);
        });
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task User_Should_Create_Resolve_Disable_And_Delete_A_Link()
    {
        var created = await _appService.CreateAsync(
            new CreateShortLinkDto
            {
                Origin = "https://go.example.test",
                TargetUrl = "https://example.com/path",
                CustomCode = "Test123",
                Title = "Test"
            });

        created.OwnerUserId.ShouldBe(_currentUser.Id!.Value);
        created.Namespace.ShouldBe("s");
        created.NamespaceId.ShouldBeNull();
        created.ShortUrl.ShouldBe("https://go.example.test/s/Test123");

        var found = await _redirectAppService.ResolveAsync(
            created.Origin!,
            created.Namespace,
            created.Code,
            new RecordShortLinkVisitDto
            {
                IpAddress = "203.0.113.10",
                Referrer = "https://referrer.example/article",
                UserAgent = "Mozilla/5.0 Chrome/120.0 Mobile"
            });
        found.Status.ShouldBe(ShortLinkResolutionStatus.Found);
        found.TargetUrl.ShouldBe("https://example.com/path");

        var current = await _appService.GetAsync(created.Id);
        current.TotalVisitCount.ShouldBe(1);

        var statistics = await _appService.GetStatisticsAsync(created.Id, 1);
        statistics.StatisticsLevel.ShouldBe(ShortLinkStatisticsLevel.Advanced);
        statistics.TotalVisitCount.ShouldBe(1);
        statistics.UniqueVisitorCount.ShouldBe(1);
        statistics.Daily.Single().VisitCount.ShouldBe(1);
        statistics.Referrers.Single().Value.ShouldBe("referrer.example");
        statistics.Browsers.Single().Value.ShouldBe("Chrome");
        statistics.Devices.Single().Value.ShouldBe("Mobile");

        var disabled = await _appService.SetStatusAsync(
            created.Id,
            new SetShortLinkStatusDto
            {
                Status = ShortLinkStatus.Disabled,
                ConcurrencyStamp = current.ConcurrencyStamp
            });
        disabled.Status.ShouldBe(ShortLinkStatus.Disabled);

        (await _redirectAppService.ResolveAsync(created.Origin!, created.Namespace, created.Code)).Status
            .ShouldBe(ShortLinkResolutionStatus.Gone);

        await _appService.DeleteAsync(
            created.Id,
            new DeleteShortLinkDto { ConcurrencyStamp = disabled.ConcurrencyStamp });
        (await _repository.CodeExistsAsync(created.Origin!, created.Namespace, created.Code)).ShouldBeTrue();
        (await _redirectAppService.ResolveAsync(created.Origin!, created.Namespace, created.Code)).Status
            .ShouldBe(ShortLinkResolutionStatus.Gone);
    }

    [Fact]
    public async Task Resolve_Should_Block_Target_Without_Recording_A_Visit()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var targetHost = $"{suffix}.example";
        var created = await _appService.CreateAsync(
            new CreateShortLinkDto
            {
                Origin = "https://go.example.test",
                TargetUrl = $"https://{targetHost}/path",
                CustomCode = $"B{suffix[..6]}"
            });

        await WithUnitOfWorkAsync(() =>
            _blockedDomainRepository.InsertAsync(
                new BlockedDomain(
                    _guidGenerator.Create(),
                    null,
                    targetHost,
                    "Unsafe destination"),
                autoSave: true));
        await _blockedDomainCache.InvalidateAsync(targetHost);

        var result = await _redirectAppService.ResolveAsync(
            created.Origin!,
            created.Namespace,
            created.Code,
            new RecordShortLinkVisitDto
            {
                IpAddress = "203.0.113.10",
                UserAgent = "Mozilla/5.0 Chrome/120.0"
            });

        result.Status.ShouldBe(ShortLinkResolutionStatus.Blocked);
        result.BlockedDomain.ShouldBe(targetHost);
        result.BlockedReason.ShouldBe("Unsafe destination");
        (await _appService.GetAsync(created.Id)).TotalVisitCount.ShouldBe(0);
    }

    // 1.2.3.4 is a public IP, so TargetUrlValidator.IsPublicAddress allows it and only the blacklist can block it.
    [Theory]
    [InlineData("http://1.2.3.4/")]
    [InlineData("http://0x1.2.3.4/")]
    [InlineData("http://1.2.3.4./")]
    [InlineData("http://[::ffff:1.2.3.4]/")]
    [InlineData("http://[::ffff:102:304]/")]
    [InlineData("http://0x1.2.3.4./")]
    [InlineData("http://16909060./")]
    [InlineData("http://1.2.772./")]
    [InlineData("http://[64:ff9b::102:304]/")]
    public async Task Create_Should_Reject_Every_Notation_Of_A_Blocked_Public_Ip(string targetUrl)
    {
        var tenantId = Guid.NewGuid();
        var currentTenant = GetRequiredService<ICurrentTenant>();
        using (currentTenant.Change(tenantId))
        {
            await WithUnitOfWorkAsync(async () =>
            {
                var domain = await GetRequiredService<ShortLinkDomainManager>()
                    .CreateAsync("https://go.example.test");
                await GetRequiredService<IShortLinkDomainRepository>()
                    .InsertAsync(domain, autoSave: true);
                await _blockedDomainRepository.InsertAsync(
                    new BlockedDomain(_guidGenerator.Create(), tenantId, "1.2.3.4", "Blocked IP"),
                    autoSave: true);
            });

            var exception = await Should.ThrowAsync<BusinessException>(() =>
                _appService.CreateAsync(new CreateShortLinkDto
                {
                    Origin = "https://go.example.test",
                    TargetUrl = targetUrl
                }));

            exception.Code.ShouldBe(ShortLinkErrorCodes.BlockedTargetDomain);
        }
    }

    [Theory]
    [InlineData("http://1.2.3.4/", null)]
    [InlineData("http://0x1.2.3.4/", null)]
    [InlineData("http://1.2.3.4./", null)]
    [InlineData("http://[::ffff:1.2.3.4]/", "http://[::ffff:1.2.3.4]/")]
    [InlineData("http://[::ffff:102:304]/", "http://[::ffff:102:304]/")]
    [InlineData("http://0x1.2.3.4./", "http://0x1.2.3.4./")]
    [InlineData("http://16909060./", "http://16909060./")]
    [InlineData("http://1.2.772./", "http://1.2.772./")]
    [InlineData("http://[64:ff9b::102:304]/", null)]
    public async Task Resolve_Should_Block_Every_Notation_Of_A_Blocked_Public_Ip(
        string createTargetUrl,
        string? legacyStoredTargetUrl)
    {
        var tenantId = Guid.NewGuid();
        var currentTenant = GetRequiredService<ICurrentTenant>();
        var dbContextProvider = GetRequiredService<IDbContextProvider<ShortLinkDbContext>>();

        using (currentTenant.Change(tenantId))
        {
            await WithUnitOfWorkAsync(async () =>
            {
                var domain = await GetRequiredService<ShortLinkDomainManager>()
                    .CreateAsync("https://go.example.test");
                await GetRequiredService<IShortLinkDomainRepository>()
                    .InsertAsync(domain, autoSave: true);
            });

            var created = await _appService.CreateAsync(new CreateShortLinkDto
            {
                Origin = "https://go.example.test",
                TargetUrl = createTargetUrl,
                CustomCode = $"I{Guid.NewGuid():N}"[..8]
            });

            // Simulate links stored before IP canonicalization existed so redirect-time blocking is verified directly.
            if (legacyStoredTargetUrl is not null)
            {
                await WithUnitOfWorkAsync(async () =>
                {
                    var dbContext = await dbContextProvider.GetDbContextAsync();
                    await dbContext.ShortLinks
                        .Where(x => x.Id == created.Id)
                        .ExecuteUpdateAsync(s => s.SetProperty(x => x.TargetUrl, legacyStoredTargetUrl));
                });
            }

            await WithUnitOfWorkAsync(() =>
                _blockedDomainRepository.InsertAsync(
                    new BlockedDomain(_guidGenerator.Create(), tenantId, "1.2.3.4", "Blocked IP"),
                    autoSave: true));
            await _blockedDomainCache.InvalidateAsync("1.2.3.4");

            var result = await _redirectAppService.ResolveAsync(
                created.Origin!,
                created.Namespace,
                created.Code,
                new RecordShortLinkVisitDto
                {
                    IpAddress = "203.0.113.10",
                    UserAgent = "Mozilla/5.0 Chrome/120.0"
                });

            result.Status.ShouldBe(ShortLinkResolutionStatus.Blocked);
            result.BlockedDomain.ShouldBe("1.2.3.4");
            result.BlockedReason.ShouldBe("Blocked IP");
            (await _appService.GetAsync(created.Id)).TotalVisitCount.ShouldBe(0);
        }
    }
}
