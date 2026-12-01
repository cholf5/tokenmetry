namespace Tokenmetry.Core.Tests.Sync;

using Tokenmetry.Core.Sync;

/// <summary>
/// 同步协议能力线（I-056）：中继版本解析与「是否支持整份快照」判定。
/// </summary>
public sealed class SyncProtocolTests
{
    [Theory]
    [InlineData("0.7.1", 0, 7, 1)]
    [InlineData("v0.7.2", 0, 7, 2)]
    [InlineData("0.8", 0, 8, 0)]
    [InlineData("1.0.0-beta", 1, 0, 0)]
    [InlineData("2", 2, 0, 0)]
    public void TryParseVersion_AcceptsCommonShapes(string value, int major, int minor, int patch)
    {
        SyncProtocol.TryParseVersion(value, out var version).Should().BeTrue();
        version.Should().Be(new Version(major, minor, patch));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("dev")]
    [InlineData("x.1.2")]
    public void TryParseVersion_RejectsUnrecognizableValues(string? value) =>
        SyncProtocol.TryParseVersion(value, out _).Should().BeFalse();

    [Theory]
    [InlineData("0.7.0", false)]
    [InlineData("0.7.1", true)]
    [InlineData("0.7.2", true)]
    [InlineData("0.8.0", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    public void SupportsFullSnapshot_RequiresKnownVersionAtOrAboveMinimum(string? value, bool expected) =>
        SyncProtocol.SupportsFullSnapshot(value).Should().Be(expected);
}
