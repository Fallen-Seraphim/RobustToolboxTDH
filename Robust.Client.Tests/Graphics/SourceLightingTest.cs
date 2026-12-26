using System.Numerics;
using NUnit.Framework;
using Robust.Client.Graphics;
using Robust.Shared;
using Robust.Shared.Graphics;
using Renderer = Robust.Client.Graphics.Clyde.Clyde;

namespace Robust.Client.Tests.Graphics;

[TestFixture]
internal sealed class SourceLightingTest
{
    [Test]
    public void LightingSwitchesKeepWorldScaleAndDefaultLook()
    {
        Assert.That(EyeManager.PixelsPerMeter, Is.EqualTo(32));
        Assert.That(CVars.HdTiles.DefaultValue, Is.True);
        Assert.That(CVars.TileMaterials.DefaultValue, Is.False);
        Assert.That(CVars.ReadableShadows.DefaultValue, Is.True);
        Assert.That(CVars.SourceGlow.DefaultValue, Is.True);
        Assert.That(CVars.DirectionalLight.DefaultValue, Is.True);
        Assert.That(CVars.DirectionalEnergy.DefaultValue, Is.EqualTo(0f));
        Assert.That(CVars.DirectionalShadows.DefaultValue, Is.True);
    }

    [Test]
    public void ReadableShadowsSkipTinyAndHugeSprites()
    {
        Assert.That(Renderer.ShouldCastReadableShadow(0.01f, 0), Is.False);
        Assert.That(Renderer.ShouldCastReadableShadow(0.8f, 0), Is.True);
        Assert.That(Renderer.ShouldCastReadableShadow(20f, 0), Is.False);
        Assert.That(Renderer.ShouldCastReadableShadow(0.8f, -1), Is.False);
    }

    [TestCase(0f, 1f)]
    [TestCase(-1f, 0f)]
    [TestCase(0.6f, -0.8f)]
    public void ProjectionStartsAtFeetAndFollowsTravel(float x, float y)
    {
        var foot = new Vector2(5f, -7f);
        var travel = new Vector2(x, y);
        var projection = Renderer.ShadowProjection(foot, travel, 1.5f);
        Assert.That(Vector2.Distance(Vector2.Transform(new Vector2(-0.75f, 0), projection), foot), Is.LessThan(0.0001f));
        Assert.That(Vector2.Distance(Vector2.Transform(new Vector2(0.75f, 0), projection), foot + travel * 1.5f), Is.LessThan(0.0001f));
    }

    [Test]
    public void ShadowLengthStaysShortAndInsideTheLight()
    {
        var length = Renderer.ReadableShadowLength(1.2f, 8f);
        Assert.That(length, Is.GreaterThan(0.28f));
        Assert.That(length, Is.LessThanOrEqualTo(0.95f));
        Assert.That(Renderer.ReadableShadowLength(2f, 1f), Is.LessThanOrEqualTo(0.2f));
    }

    [Test]
    public void SourceGlowStaysLocalEvenForLargeLights()
    {
        Assert.That(Renderer.SourceGlowRadius(8f, 5f), Is.LessThanOrEqualTo(1.15f));
        Assert.That(Renderer.SourceGlowRadius(2f, 1f), Is.LessThanOrEqualTo(0.7f));
        Assert.That(Renderer.SourceGlowPower(20f), Is.LessThanOrEqualTo(1.15f));
        Assert.That(Renderer.SourceGlowPower(0.2f), Is.GreaterThan(0.18f));
    }

    [Test]
    public void HiddenSpriteBehindWallIsRejected()
    {
        ReadOnlySpan<Vector2> wall =
        [
            new(-0.5f, -0.5f),
            new(0.5f, -0.5f),
            new(0.5f, 0.5f),
            new(-0.5f, 0.5f)
        ];

        Assert.That(Renderer.SegmentHitsPolygon(new Vector2(-2f, 0f), new Vector2(2f, 0f), wall), Is.True);
        Assert.That(Renderer.PointInPolygon(new Vector2(0f, 0f), wall), Is.True);
        Assert.That(Renderer.SegmentHitsPolygon(new Vector2(-2f, 2f), new Vector2(2f, 2f), wall), Is.False);
    }

    [TestCase("source-glow.swsl", "glowRadius", "glowPower", "lightIndex")]
    [TestCase("readable-shadow.swsl", "shadowStrength")]
    [TestCase("directional-light.swsl", "directionalColor", "directionalEnergy")]
    public void SourceShadersParse(string resource, params string[] uniforms)
    {
        using var stream = typeof(SourceLightingTest).Assembly.GetManifestResourceStream(resource);
        using var reader = new StreamReader(stream!);
        var code = reader.ReadToEnd();
        if (resource.Contains("source-glow"))
        {
            code = code.Replace("#include \"/Shaders/Internal/shadow_cast_shared.swsl\"", """
                highp vec2 occludeDepth(highp vec2 rel, sampler2D shadowMap, highp float mapOffsetY) { return vec2(1.0); }
                highp float ChebyshevUpperBound(highp vec2 moments, highp float t) { return 1.0; }
                """);
        }

        var shader = ShaderParser.Parse(code, null!);
        Assert.That(shader.Preset, Is.EqualTo(ShaderPreset.Raw));
        Assert.That(shader.Uniforms.Keys, Is.SupersetOf(uniforms));
    }
}
