using System.Numerics;
using NUnit.Framework;
using Robust.Client.Graphics;
using Robust.Shared.Maths;
using Robust.Shared.Utility;

namespace Robust.Client.Tests.Graphics;

[TestFixture]
internal sealed class RsiDensityTest
{
    [TestCase(32, 32, 32, 1, 1)]
    [TestCase(64, 64, 64, 1, 1)]
    [TestCase(64, 64, 32, 2, 2)]
    [TestCase(128, 64, 64, 2, 1)]
    [TestCase(96, 64, 64, 1.5f, 1)]
    public void WorldSizeIsIndependentOfAtlasPixels(int w, int h, int density, float x, float y)
    {
        var size = new Vector2i(w, h);
        var rsi = new RSI(size, new ResPath("/sample.rsi")) { PixelsPerMeter = density };
        Assert.That(rsi.WorldSize, Is.EqualTo(new Vector2(x, y)));
        Assert.That(rsi.Size, Is.EqualTo(size));
    }
}
