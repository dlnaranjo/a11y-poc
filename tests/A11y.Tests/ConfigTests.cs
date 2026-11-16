using A11y.Core.Models;

namespace A11y.Tests;

public class ConfigTests
{
    private static string WriteTemp(string json)
    {
        var path = Path.Combine(Path.GetTempPath(), $"a11y-test-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void Load_AcceptsCommentsTrailingCommasAndDefaults()
    {
        var path = WriteTemp("""
            {
              // a comment
              "name": "Shop",
              "pages": [ { "name": "Home", "url": "https://example.test/", }, ],
            }
            """);
        try
        {
            var config = ScanConfig.Load(path);

            Assert.Equal("Shop", config.Name);
            Assert.Single(config.Pages);
            Assert.Contains("wcag2aa", config.Tags);
            Assert.Equal("msedge", config.Browser.Channel);
            Assert.Equal(25m, config.RateCard.HourlyRate);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Load_RejectsAConfigWithoutPages()
    {
        var path = WriteTemp("""{ "name": "Empty" }""");
        try
        {
            var error = Assert.Throws<InvalidOperationException>(() => ScanConfig.Load(path));
            Assert.Contains("no pages", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Validate_RejectsAPageWithoutUrl()
    {
        var config = new ScanConfig { Pages = { new PageSpec { Name = "Home" } } };

        var error = Assert.Throws<InvalidOperationException>(config.Validate);
        Assert.Contains("Home", error.Message);
    }

    [Theory]
    [InlineData("hover", "#a", null, "unknown step action")]
    [InlineData("click", "", null, "needs a selector")]
    [InlineData("fill", "#a", null, "needs a value")]
    [InlineData("press", "#a", null, "needs a value")]
    public void Validate_RejectsBadSteps(string action, string selector, string? value, string expected)
    {
        var config = new ScanConfig
        {
            Pages = { new PageSpec { Name = "P", Url = "https://example.test/", Steps = { new StepSpec { Action = action, Selector = selector, Value = value } } } },
        };

        var error = Assert.Throws<InvalidOperationException>(config.Validate);
        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public void Validate_AcceptsAWellFormedFlow()
    {
        var config = new ScanConfig
        {
            Pages =
            {
                new PageSpec
                {
                    Name = "Login", Url = "https://example.test/login",
                    Steps =
                    {
                        new StepSpec { Action = "fill", Selector = "#user", Value = "${USER}" },
                        new StepSpec { Action = "click", Selector = "button" },
                        new StepSpec { Action = "waitFor", Selector = "main" },
                    },
                },
            },
        };

        config.Validate();
    }
}

public class EnvExpanderTests
{
    [Fact]
    public void Expand_ReplacesEveryToken()
    {
        var result = EnvExpander.Expand("${A}-${B}-${A}", name => name switch { "A" => "1", "B" => "2", _ => null });

        Assert.Equal("1-2-1", result);
    }

    [Fact]
    public void Expand_LeavesTextWithoutTokensAlone() =>
        Assert.Equal("plain $text {not a token}", EnvExpander.Expand("plain $text {not a token}", _ => null));

    [Fact]
    public void Expand_FailsLoudlyOnAMissingVariable_NamingItButNeverGuessingAValue()
    {
        var error = Assert.Throws<InvalidOperationException>(() => EnvExpander.Expand("pass=${DEMO_PASSWORD}", _ => null));

        Assert.Contains("DEMO_PASSWORD", error.Message);
    }
}
