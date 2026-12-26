using System;
using System.Numerics;
using OpenToolkit.Graphics.OpenGL4;
using Robust.Client.ComponentTrees;
using Robust.Client.GameObjects;
using Robust.Client.ResourceManagement;
using Robust.Shared;
using Robust.Shared.Physics;
using Robust.Shared.GameObjects;
using Robust.Shared.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using TKStencilOp = OpenToolkit.Graphics.OpenGL4.StencilOp;

namespace Robust.Client.Graphics.Clyde;

internal partial class Clyde
{
    private const int MaxReadableShadows = 96;
    private const float MinReadableShadowArea = 0.05f;
    private const float MaxReadableShadowArea = 12f;

    private ClydeHandle _sourceGlowShaderHandle;
    private ClydeHandle _readableShadowShaderHandle;
    private ClydeHandle _directionalLightShaderHandle;
    private readonly Vector2[] _fovPoly = new Vector2[PhysicsConstants.MaxPolygonVertices];

    private void LoadSourceLightingShaders()
    {
        _sourceGlowShaderHandle = LoadLightingShaderHandle("/Shaders/Internal/source-glow.swsl");
        _readableShadowShaderHandle = LoadLightingShaderHandle("/Shaders/Internal/readable-shadow.swsl");
        _directionalLightShaderHandle = LoadLightingShaderHandle("/Shaders/Internal/directional-light.swsl");
    }

    private ClydeHandle LoadLightingShaderHandle(string path)
    {
        if (_resourceCache.TryGetResource(path, out ShaderSourceResource? resource))
            return resource.ClydeHandle;

        _clydeSawmill.Warning($"Can't load shader {path}\n");
        return default;
    }

    private void DrawDirectionalLighting(Viewport viewport, IEye eye, Box2 worldAABB)
    {
        viewport.DirectionalReady = false;
        viewport.DirectionalColor = Color.Black;
        viewport.DirectionalSource = Vector2.Zero;

        if (!_cfg.GetCVar(CVars.DirectionalLight) || _directionalLightShaderHandle == default)
            return;

        if (!TryGetDirectionalLight(eye.Position.MapId, out var travel, out var color, out var energy, out var shadowLength))
            return;

        if (energy <= 0f || travel.LengthSquared() < 0.0001f)
            return;

        travel = Vector2.Normalize(travel);
        viewport.DirectionalReady = true;
        viewport.DirectionalColor = new Color(color.R * energy, color.G * energy, color.B * energy, color.A);
        // Materials treat this as a distant source opposite the travel direction.
        viewport.DirectionalSource = worldAABB.Center - travel * 24f;

        using var _ = _prof.Group("Directional light");
        var shader = _loadedShaders[_directionalLightShaderHandle].Program;
        shader.Use();
        SetupGlobalUniformsImmediate(shader, _stockTextureWhite);
        SetTexture(TextureUnit.Texture0, _stockTextureWhite);
        shader.SetUniformTextureMaybe(UniIMainTexture, TextureUnit.Texture0);
        shader.SetUniformMaybe("directionalColor", color);
        shader.SetUniformMaybe("directionalEnergy", energy);

        GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.One);
        CheckGlError();
        EnableLightingStencil();

        var pad = worldAABB.Size + new Vector2(2f, 2f);
        _drawQuad(-pad, pad, Matrix3x2.CreateTranslation(worldAABB.Center), shader);

        if (_lightManager.DrawShadows && _cfg.GetCVar(CVars.DirectionalShadows) &&
            _readableShadowShaderHandle != default)
        {
            DrawDirectionalOccluderShadows(travel, shadowLength);
        }

        ResetBlendFunc();
    }

    private void DrawDirectionalOccluderShadows(Vector2 travel, float shadowLength)
    {
        var shader = _loadedShaders[_readableShadowShaderHandle].Program;
        shader.Use();
        SetupGlobalUniformsImmediate(shader, _stockTextureWhite);
        SetTexture(TextureUnit.Texture0, _stockTextureWhite);
        shader.SetUniformTextureMaybe(UniIMainTexture, TextureUnit.Texture0);
        shader.SetUniformMaybe("shadowStrength", 0.42f);

        GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        CheckGlError();

        var offset = travel * Math.Clamp(shadowLength, 0.2f, 4f);
        foreach (var entry in _occluderRenderEntries)
        {
            if (entry.EdgeCount < 3)
                continue;

            var min = new Vector2(float.MaxValue);
            var max = new Vector2(float.MinValue);
            for (var i = 0; i < entry.EdgeCount; i++)
            {
                var edge = _occluderRenderEdges[entry.EdgeOffset + i];
                var vertex = new Vector2(edge.X, edge.Y);
                min = Vector2.Min(min, vertex);
                max = Vector2.Max(max, vertex);
            }

            var extrudedMin = Vector2.Min(min, min + offset);
            var extrudedMax = Vector2.Max(max, max + offset);
            var center = (extrudedMin + extrudedMax) * 0.5f;
            var size = Vector2.Max((extrudedMax - extrudedMin) * 0.5f, new Vector2(0.08f));
            shader.SetUniformMaybe("shadowCenter", center);
            shader.SetUniformMaybe("shadowSize", size);
            _drawQuad(-size, size, Matrix3x2.CreateTranslation(center), shader);
        }
    }

    private void DrawReadableShadows(
        Viewport viewport,
        IEye eye,
        Box2Rotated worldBounds,
        Box2 worldAABB,
        int lightCount)
    {
        if (!_cfg.GetCVar(CVars.ReadableShadows) || !_lightManager.DrawShadows ||
            _readableShadowShaderHandle == default || lightCount == 0)
            return;

        using var _ = _prof.Group("Readable shadows");
        var shader = _loadedShaders[_readableShadowShaderHandle].Program;
        shader.Use();
        SetupGlobalUniformsImmediate(shader, _stockTextureWhite);
        SetTexture(TextureUnit.Texture0, _stockTextureWhite);
        shader.SetUniformTextureMaybe(UniIMainTexture, TextureUnit.Texture0);

        GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        CheckGlError();
        EnableLightingStencil();

        var drawn = 0;
        var xforms = _entityManager.GetEntityQuery<TransformComponent>();
        var occluders = _entityManager.GetEntityQuery<OccluderComponent>();
        var mapId = eye.Position.MapId;
        var eyePos = eye.Position.Position;

        foreach (var (treeOwner, tree) in _spriteTreeSystem.GetIntersectingTrees(mapId, worldBounds))
        {
            var bounds = _transformSystem.GetInvWorldMatrix(treeOwner, xforms).TransformBox(worldBounds);
            tree.Tree.QueryAabb((in ComponentTreeEntry<SpriteComponent> value) =>
            {
                if (drawn >= MaxReadableShadows)
                    return false;

                var sprite = value.Component;
                if (!sprite.Visible || occluders.HasComponent(value.Uid))
                    return true;

                var local = _spriteSystem.GetLocalBounds((value.Uid, sprite));
                var area = local.Width * local.Height;
                if (!ShouldCastReadableShadow(area, sprite.DrawDepth))
                    return true;

                var (worldPos, worldRot) = _transformSystem.GetWorldPositionRotation(value.Transform, xforms);
                if (sprite.Offset != Vector2.Zero)
                    worldPos += worldRot.RotateVec(sprite.Offset);

                if (!worldAABB.Contains(worldPos) && !worldAABB.Intersects(Box2.CenteredAround(worldPos, local.Size)))
                    return true;

                if (eye.DrawFov && IsHiddenFromEye(eyePos, worldPos))
                    return true;

                if (!TryGetShadowLight(worldPos, lightCount, out var lightPos, out var lightRadius))
                    return true;

                var away = worldPos - lightPos;
                if (away.LengthSquared() < 0.0004f)
                    return true;

                away = Vector2.Normalize(away);
                var spriteSize = Math.Clamp(Math.Max(local.Width, local.Height), 0.25f, 2.4f);
                var length = ReadableShadowLength(spriteSize, lightRadius);
                var center = worldPos + away * (length * 0.45f);
                var size = new Vector2(spriteSize * 0.42f, spriteSize * 0.28f + length * 0.35f);
                var angle = MathF.Atan2(away.Y, away.X);
                var model = Matrix3x2.CreateRotation(angle) * Matrix3x2.CreateTranslation(center);

                shader.SetUniformMaybe("shadowCenter", center);
                shader.SetUniformMaybe("shadowSize", size);
                shader.SetUniformMaybe("shadowStrength", 0.38f);
                _drawQuad(-size, size, model, shader);
                drawn++;
                return true;
            }, bounds, true);
        }

        ResetBlendFunc();
    }

    private void DrawSourceGlow(Viewport viewport, IEye eye, int lightCount)
    {
        if (!_cfg.GetCVar(CVars.SourceGlow) || _sourceGlowShaderHandle == default || lightCount == 0)
            return;

        using var _ = _prof.Group("Source glow");

        var (lightW, lightH) = GetLightMapSize(viewport.Size);
        BindRenderTargetImmediate(RtToLoaded(viewport.LightRenderTarget));
        GL.Viewport(0, 0, lightW, lightH);
        CheckGlError();

        // Keep the stencil written before the ordinary lights. Reapplying lighting FOV
        // here would darken the penumbra a second time.
        EnableLightingStencil();

        var shader = _loadedShaders[_sourceGlowShaderHandle].Program;
        shader.Use();
        SetupGlobalUniformsImmediate(shader, ShadowTexture);
        SetTexture(TextureUnit.Texture0, _stockTextureWhite);
        SetTexture(TextureUnit.Texture1, ShadowTexture);
        shader.SetUniformTextureMaybe(UniIMainTexture, TextureUnit.Texture0);
        shader.SetUniformTextureMaybe("shadowMap", TextureUnit.Texture1);

        GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.One);
        CheckGlError();

        for (var i = 0; i < lightCount; i++)
        {
            ref var lightData = ref _lightsToRenderList[i];
            var light = lightData.Light;
            if (!light.Enabled || light.Energy <= 0f)
                continue;

            if (eye.DrawFov && IsHiddenFromEye(eye.Position.Position, lightData.Position))
                continue;

            var radius = SourceGlowRadius(light.Radius, light.Energy);
            var power = SourceGlowPower(light.Energy);
            var offset = new Vector2(radius, radius);

            shader.SetUniformMaybe("lightCenter", lightData.Position);
            shader.SetUniformMaybe("lightColor", light.Color);
            shader.SetUniformMaybe("glowRadius", radius);
            shader.SetUniformMaybe("glowPower", power);
            shader.SetUniformMaybe("lightIndex",
                lightData.ShadowMapIndex >= 0 && _lightManager.DrawShadows
                    ? (lightData.ShadowMapIndex + 0.5f) / ShadowTexture.Height
                    : -1f);

            var matrix = Matrix3x2.CreateTranslation(lightData.Position);
            _drawQuad(-offset, offset, matrix, shader);
        }

        ResetBlendFunc();
        IsStencilling = false;
    }

    private void EnableLightingStencil()
    {
        IsStencilling = true;
        GL.StencilFunc(StencilFunction.Equal, 0xFF, 0xFF);
        CheckGlError();
        GL.StencilOp(TKStencilOp.Keep, TKStencilOp.Keep, TKStencilOp.Keep);
        CheckGlError();
        GL.StencilMask(0x00);
        CheckGlError();
    }

    private bool TryGetDirectionalLight(
        MapId mapId,
        out Vector2 travel,
        out Color color,
        out float energy,
        out float shadowLength)
    {
        travel = Vector2.UnitX;
        color = Color.White;
        energy = 0f;
        shadowLength = 1.4f;

        var mapUid = _mapSystem.GetMapOrInvalid(mapId);
        if (_entityManager.TryGetComponent<DirectionalLightComponent>(mapUid, out var component))
        {
            if (!component.Enabled)
                return false;

            travel = component.Direction;
            color = component.Color;
            energy = component.Energy;
            shadowLength = component.ShadowLength;
            return energy > 0f;
        }

        energy = _cfg.GetCVar(CVars.DirectionalEnergy);
        if (energy <= 0f)
            return false;

        var angle = float.DegreesToRadians(_cfg.GetCVar(CVars.DirectionalAngle));
        travel = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
        if (!Color.TryParse(_cfg.GetCVar(CVars.DirectionalColor), out color))
            color = Color.FromHex("#FFF4D6");
        return true;
    }

    private bool TryGetShadowLight(Vector2 spritePos, int lightCount, out Vector2 lightPos, out float lightRadius)
    {
        lightPos = default;
        lightRadius = 0f;
        var best = float.MaxValue;
        var found = false;

        for (var i = 0; i < lightCount; i++)
        {
            ref var light = ref _lightsToRenderList[i];
            if (light.ShadowMapIndex < 0)
                continue;

            var delta = spritePos - light.Position;
            var distSq = delta.LengthSquared();
            var radius = light.Light.Radius;
            if (distSq > radius * radius || distSq >= best)
                continue;

            best = distSq;
            lightPos = light.Position;
            lightRadius = radius;
            found = true;
        }

        return found;
    }

    private bool IsHiddenFromEye(Vector2 eyePos, Vector2 target)
    {
        if ((target - eyePos).LengthSquared() < 0.04f)
            return false;

        foreach (var entry in _occluderRenderEntries)
        {
            if (entry.EdgeCount < 3)
                continue;

            if (entry.EdgeCount > _fovPoly.Length)
                continue;

            for (var i = 0; i < entry.EdgeCount; i++)
            {
                var edge = _occluderRenderEdges[entry.EdgeOffset + i];
                _fovPoly[i] = new Vector2(edge.X, edge.Y);
            }

            var poly = _fovPoly.AsSpan(0, entry.EdgeCount);
            if (PointInPolygon(target, poly) || SegmentHitsPolygon(eyePos, target, poly))
                return true;
        }

        return false;
    }

    internal static bool ShouldCastReadableShadow(float area, int drawDepth)
    {
        return drawDepth >= 0 && area >= MinReadableShadowArea && area <= MaxReadableShadowArea;
    }

    internal static float ReadableShadowLength(float spriteSize, float lightRadius)
    {
        var max = Math.Min(0.95f, Math.Max(0.12f, lightRadius * 0.2f));
        var min = Math.Min(0.28f, max);
        return Math.Clamp(0.28f + spriteSize * 0.22f, min, max);
    }

    internal static float SourceGlowRadius(float lightRadius, float energy)
    {
        var radius = 0.42f + Math.Clamp(energy, 0f, 8f) * 0.06f;
        return Math.Clamp(radius, 0.35f, Math.Min(1.15f, Math.Max(0.35f, lightRadius * 0.35f)));
    }

    internal static float SourceGlowPower(float energy)
    {
        return Math.Clamp(0.18f + energy * 0.12f, 0.18f, 1.15f);
    }

    internal static bool PointInPolygon(Vector2 point, ReadOnlySpan<Vector2> polygon)
    {
        var inside = false;
        for (int i = 0, j = polygon.Length - 1; i < polygon.Length; j = i++)
        {
            var a = polygon[i];
            var b = polygon[j];
            var intersect = ((a.Y > point.Y) != (b.Y > point.Y)) &&
                            (point.X < (b.X - a.X) * (point.Y - a.Y) / ((b.Y - a.Y) + float.Epsilon) + a.X);
            if (intersect)
                inside = !inside;
        }

        return inside;
    }

    internal static bool SegmentHitsPolygon(Vector2 start, Vector2 end, ReadOnlySpan<Vector2> polygon)
    {
        for (var i = 0; i < polygon.Length; i++)
        {
            if (SegmentsIntersect(start, end, polygon[i], polygon[(i + 1) % polygon.Length]))
                return true;
        }

        return false;
    }

    internal static bool SegmentsIntersect(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
    {
        var d1 = Cross(b - a, c - a);
        var d2 = Cross(b - a, d - a);
        var d3 = Cross(d - c, a - c);
        var d4 = Cross(d - c, b - c);
        return d1 * d2 < 0f && d3 * d4 < 0f;
    }

    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
}
