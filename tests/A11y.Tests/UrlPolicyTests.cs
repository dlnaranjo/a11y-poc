using System.Net;
using A11y.Api;
using A11y.Core.Estimation;
using A11y.Core.Models;

namespace A11y.Tests;

public class UrlPolicyTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.1")]
    [InlineData("172.16.5.5")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.1.1")]
    [InlineData("169.254.169.254")]   // the cloud metadata address
    [InlineData("100.64.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("fc00::1")]
    [InlineData("fd12:3456::1")]
    [InlineData("::ffff:10.0.0.1")]   // an IPv4 private address dressed as IPv6
    public void PrivateAndReservedAddresses_AreBlocked(string address) =>
        Assert.True(UrlPolicy.IsBlockedAddress(IPAddress.Parse(address)));

    [Theory]
    [InlineData("93.184.216.34")]
    [InlineData("8.8.8.8")]
    [InlineData("172.15.0.1")]        // just outside 172.16.0.0/12
    [InlineData("172.32.0.1")]
    [InlineData("100.63.255.255")]    // just outside 100.64.0.0/10
    [InlineData("100.128.0.1")]
    [InlineData("2606:4700:4700::1111")]
    public void PublicAddresses_AreAllowed(string address) =>
        Assert.False(UrlPolicy.IsBlockedAddress(IPAddress.Parse(address)));

    [Theory]
    [InlineData("http://127.0.0.1/")]
    [InlineData("http://10.1.2.3:8080/admin")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://[::1]/")]
    [InlineData("http://localhost:5000/")]
    [InlineData("http://shop.localhost/")]
    [InlineData("http://printer.local/")]
    [InlineData("http://app.internal/")]
    [InlineData("http://2130706433/")]        // 127.0.0.1 written as one number
    [InlineData("http://0177.0.0.1/")]        // 127.0.0.1 with an octal part
    [InlineData("http://0x7f000001/")]        // 127.0.0.1 in hexadecimal
    [InlineData("http://localhost./")]        // a trailing dot is still this machine
    public async Task AddressesThatPointInside_AreRefused(string url) =>
        Assert.NotNull(await UrlPolicy.CheckAsync(url, allowPrivateNetworks: false));

    [Theory]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("ftp://93.184.216.34/")]
    [InlineData("javascript:alert(1)")]
    [InlineData("not a url")]
    [InlineData("http://user:secret@93.184.216.34/")]
    public async Task OtherSchemesAndBadAddresses_AreRefusedEvenWhenPrivateNetworksAreAllowed(string url) =>
        Assert.NotNull(await UrlPolicy.CheckAsync(url, allowPrivateNetworks: true));

    [Fact]
    public async Task APublicAddress_IsAllowed() =>
        Assert.Null(await UrlPolicy.CheckAsync("https://93.184.216.34/shop?id=1", allowPrivateNetworks: false));

    [Fact]
    public async Task WhenPrivateNetworksAreAllowed_ALoopbackAddressPasses() =>
        Assert.Null(await UrlPolicy.CheckAsync("http://127.0.0.1:8080/", allowPrivateNetworks: true));
}

public class ScanRequestTests
{
    private static ScanRequest Valid() => new()
    {
        Name = "Shop",
        Pages = new List<PageSpec> { new() { Name = "Home", Url = "https://93.184.216.34/" } },
    };

    [Fact]
    public void AValidRequest_HasNoProblem() => Assert.Null(Valid().Validate(new ApiOptions()));

    [Fact]
    public void NoPages_IsRefused() =>
        Assert.Contains("at least one page", new ScanRequest().Validate(new ApiOptions()));

    [Fact]
    public void TooManyPages_IsRefused()
    {
        var request = Valid();
        request.Pages = Enumerable.Range(0, 3).Select(i => new PageSpec { Name = $"P{i}", Url = "https://93.184.216.34/" }).ToList();

        Assert.Contains("at most 2 pages", request.Validate(new ApiOptions { MaxPages = 2 }));
    }

    [Fact]
    public void TooManySteps_IsRefused()
    {
        var request = Valid();
        request.Pages![0].Steps = Enumerable.Range(0, 3).Select(_ => new StepSpec { Action = "click", Selector = "#a" }).ToList();

        Assert.Contains("at most 2 steps", request.Validate(new ApiOptions { MaxStepsPerPage = 2 }));
    }

    [Theory]
    [InlineData("WCAG2A")]
    [InlineData("a b")]
    [InlineData("'; alert(1); '")]
    [InlineData("")]
    public void StrangeTags_AreRefused(string tag)
    {
        var request = Valid();
        request.Tags = new List<string> { tag };

        Assert.NotNull(request.Validate(new ApiOptions()));
    }

    [Fact]
    public void RateCardValuesOutOfRange_AreRefused()
    {
        var request = Valid();
        request.RateCard = new RateCard { HourlyRate = -1m };

        Assert.Contains("out of range", request.Validate(new ApiOptions()));
    }

    [Fact]
    public void TheBrowserComesFromTheOperator_NeverFromTheRequest()
    {
        var options = new ApiOptions { BrowserChannel = "chrome", BrowserExecutablePath = "C:/operator/browser.exe", PageTimeoutMs = 12345 };

        var config = Valid().ToConfig(options);

        Assert.Equal("chrome", config.Browser.Channel);
        Assert.Equal("C:/operator/browser.exe", config.Browser.ExecutablePath);
        Assert.Equal(12345, config.Browser.TimeoutMs);
        Assert.True(config.Browser.Headless);
    }
}

public class StepEnvironmentTests
{
    [Fact]
    public void OnlyVariablesMadeForStepsCanBeRead()
    {
        Environment.SetEnvironmentVariable("A11Y_STEP_TEST_ACCOUNT", "visible");
        Environment.SetEnvironmentVariable("A11Y_TEST_SECRET", "hidden");
        try
        {
            Assert.Equal("visible", StepEnvironment.Lookup("A11Y_STEP_TEST_ACCOUNT"));
            Assert.Null(StepEnvironment.Lookup("A11Y_TEST_SECRET"));
            Assert.Null(StepEnvironment.Lookup("A11Y_API_KEY"));
            Assert.Null(StepEnvironment.Lookup("PATH"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("A11Y_STEP_TEST_ACCOUNT", null);
            Environment.SetEnvironmentVariable("A11Y_TEST_SECRET", null);
        }
    }

    [Fact]
    public void ARequestThatNamesAServerSecret_FailsInsteadOfTypingIt() =>
        Assert.Throws<InvalidOperationException>(() => EnvExpander.Expand("${A11Y_API_KEY}", StepEnvironment.Lookup));
}
