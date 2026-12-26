using NUnit.Framework;
using Robust.Shared.Resources;

namespace Robust.UnitTesting;

[TestFixture]
internal sealed class RsiDensityTest
{
    private const string Prefix = """{"size":{"x":64,"y":64},"states":[{"name":"test"}]""";

    [Test]
    public void LegacyFrameKeepsOriginalScale()
    {
        Assert.That(RsiLoading.LoadRsiMetadata(Prefix + "}").PixelsPerMeter, Is.EqualTo(32));
    }

    [TestCase(32)]
    [TestCase(64)]
    public void DensityFromManifest(int density)
    {
        var json = Prefix + ",\"pixelsPerMeter\":" + density + "}";
        Assert.That(RsiLoading.LoadRsiMetadata(json).PixelsPerMeter, Is.EqualTo(density));
    }

    [TestCase(-1)]
    [TestCase(0)]
    [TestCase(48)]
    public void InvalidDensityRejected(int density)
    {
        var json = Prefix + ",\"pixelsPerMeter\":" + density + "}";
        Assert.Throws<RSILoadException>(() => RsiLoading.LoadRsiMetadata(json));
    }
}
