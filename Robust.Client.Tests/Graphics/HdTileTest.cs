using System.Numerics;
using NUnit.Framework;
using Robust.Client.Graphics;
using Robust.Client.Map;
using Robust.Shared;
using Robust.Shared.Utility;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Renderer = Robust.Client.Graphics.Clyde.Clyde;

namespace Robust.Client.Tests.Graphics;

[TestFixture]
internal sealed class HdTileTest
{
    [Test]
    public void OriginalWorldScaleAndReliefByDefault()
    {
        Assert.That(EyeManager.PixelsPerMeter, Is.EqualTo(32));
        Assert.That(CVars.HdTiles.DefaultValue, Is.True);
        Assert.That(CVars.TileMaterials.DefaultValue, Is.True);
    }

    [TestCase(32)]
    [TestCase(64)]
    public void ReliefDoesNotSampleOtherVariantsOrTransparentEdges(int size)
    {
        using var source = new Image<Rgba32>(size * 2, size, new Rgba32(255,255,255,255));
        using var result = new Image<Rgba32>(size, size);
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
            source[x, y] = new Rgba32(0,0,0,255);
        source[size + 5, 2] = default;
        source[size + 9, 2] = new Rgba32(0,0,0,255);
        HdTileAtlas.GenerateRelief(source, size, size, result, 0, 0);
        Assert.That(result[0, 2].R, Is.EqualTo(128));
        Assert.That(result[4, 2].R, Is.EqualTo(128));
        Assert.That(result[5, 2].A, Is.Zero);
        Assert.That(result[8, 2].R, Is.GreaterThan(128));
        Assert.That(result[10, 2].R, Is.LessThan(128));
    }

    [TestCase(64, 64, 1, true)]
    [TestCase(128, 64, 2, true)]
    [TestCase(32, 32, 1, false)]
    [TestCase(128, 128, 1, false)]
    [TestCase(64, 64, 2, false)]
    public void ValidateCompanionDimensions(int width, int height, int variants, bool valid)
    {
        using var image = new Image<Rgba32>(width, height, new Rgba32(125, 135, 35, 4));
        using var stream = new MemoryStream();
        image.SaveAsPng(stream);
        stream.Position = 0;
        var warnings = new List<string>();
        using var result = HdTileAtlas.DecodeStrip(stream, new ResPath("/floor.material.png"), variants, warnings.Add);
        Assert.That(result != null, Is.EqualTo(valid));
        Assert.That(warnings.Count, Is.EqualTo(valid ? 0 : 1));
        if (result != null)
            Assert.That(result[0, 0], Is.EqualTo(image[0, 0]), "Material data must not be premultiplied.");
    }

    [Test]
    public void CorruptCompanionFallsBack()
    {
        using var stream = new MemoryStream([1, 2, 3, 4]);
        var warnings = new List<string>();
        using var result = HdTileAtlas.DecodeStrip(stream, new ResPath("/floor.64.png"), 1, warnings.Add);
        Assert.That(result, Is.Null);
        Assert.That(warnings.Single(), Does.Contain("/floor.64.png"));
    }

    [Test]
    public void VariantsUseSeparateGuttersAndBottomUpUvs()
    {
        using var strip = new Image<Rgba32>(128, 64);
        strip[63, 0] = new Rgba32(10, 20, 30, 40);
        strip[64, 0] = new Rgba32(50, 60, 70, 80);
        strip[64, 63] = new Rgba32(90, 100, 110, 120);
        using var page = new Image<Rgba32>(132, 132);
        var first = HdTileAtlas.PackVariant(strip, 0, page, 0);
        var second = HdTileAtlas.PackVariant(strip, 1, page, 1);
        var third = HdTileAtlas.PackVariant(strip, 1, page, 2);
        Assert.That(page[65, 0], Is.EqualTo(strip[63, 0]));
        Assert.That(page[66, 0], Is.EqualTo(strip[64, 0]));
        Assert.That(page[0, 131], Is.EqualTo(strip[64, 63]));
        Assert.That(first.Left, Is.GreaterThan(0f), "UV2.x = 0 is reserved for legacy tiles.");
        Assert.That(first.Right, Is.LessThan(second.Left));
        Assert.That(first.Bottom, Is.GreaterThan(third.Top));
        Assert.That(first.Width * page.Width, Is.EqualTo(64f).Within(0.001f));
    }

    [TestCase(1, 0, 0, 1)]
    [TestCase(0, 1, -1, 0)]
    [TestCase(-1, 0, 0, -1)]
    [TestCase(0, -1, 1, 0)]
    [TestCase(-1, 0, 0, 1)]
    [TestCase(0, 1, 1, 0)]
    [TestCase(1, 0, 0, -1)]
    [TestCase(0, -1, -1, 0)]
    public void NormalBasisFollowsRotationsAndMirrors(int xx, int xy, int yx, int yy)
    {
        var origin = new Vector2(0.25f, 0.5f);
        var right = origin + new Vector2(xx * 0.125f, yx * 0.0625f);
        var top = origin + new Vector2(xy * 0.125f, yy * 0.0625f);
        var basis = Renderer.TileNormalBasis(origin, right, top);
        Assert.That(basis.RGBA, Is.EqualTo(new Vector4(xx, xy, yx, yy)));
    }

    [Test]
    public void SelectThreeStrongestLightsWithStableTies()
    {
        var keys = new int[3];
        var scores = new float[3];
        float[] input = [1f, 4f, 0f, 5f, 4f, 2f];
        for (var i = 0; i < input.Length; i++)
            Renderer.InsertTileLight(keys, scores, i, input[i]);

        Assert.That(keys, Is.EqualTo(new[] { 3, 1, 4 }));
        Assert.That(scores, Is.EqualTo(new[] { 5f, 4f, 4f }));
    }

    [Test]
    public void MaterialShaderParsesWithoutExternalIncludes()
    {
        using var stream = typeof(HdTileTest).Assembly.GetManifestResourceStream("hd-tile.swsl");
        using var reader = new StreamReader(stream!);
        var shader = ShaderParser.Parse(reader, null!);
        Assert.That(shader.Preset, Is.EqualTo(ShaderPreset.Raw));
        Assert.That(shader.Uniforms.Keys, Is.SupersetOf(new[] { "tileColor", "tileMaterial", "tileWeights", "useMaterials", "source3", "color3" }));
    }
}
