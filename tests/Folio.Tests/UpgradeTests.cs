namespace Folio.Tests;

public sealed class UpgradeTests
{
    [Theory]
    [InlineData("https://github.com/Antik88/folio/releases/tag/v0.10.0", "0.10.0")]
    [InlineData("https://github.com/Antik88/folio/releases", null)]
    public void The_version_comes_from_the_release_address(string url, string? version) =>
        Assert.Equal(version, Upgrade.VersionOf(new Uri(url))?.ToString());
}
