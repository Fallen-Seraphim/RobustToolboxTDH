using System;
using System.Numerics;
using OpenToolkit.Graphics.OpenGL4;
using Robust.Client.Map;
using Robust.Shared;
using Robust.Shared.Graphics;
using Robust.Shared.Maths;

namespace Robust.Client.Graphics.Clyde;

internal partial class Clyde
{
    // A single auxiliary light buffer is enough to retain three independent contributions.
    // The regular light map (including all other lights) remains unchanged for sprites.
    private static readonly Color[] TileLightChannels = [Color.Red, Color.Lime, Color.Blue];

    private bool MayHaveHdTiles(IEye eye, Box2Rotated worldBounds)
    {
        // Lighting precedes the grid mesh update. Treat unknown and changed chunks as potentially
        // HD so a newly placed tile has its correct highlights on the very first frame.
        _grids.Clear();
        _mapSystem.FindGridsIntersecting(eye.Position.MapId, worldBounds, ref _grids);
        foreach (var grid in _grids)
        {
            if (!_mapChunkData.TryGetValue(grid, out var data))
                continue;

            var chunks = _mapSystem.GetMapChunks(grid.Owner, grid.Comp, worldBounds);
            while (chunks.MoveNext(out var chunk))
            {
                if (!data.TryGetValue(chunk.Indices, out var mesh) || mesh.Dirty || !mesh.HdEnabled ||
                    mesh.AtlasVersion != _tileDefinitionManager.AtlasVersion || mesh.HasHdTiles)
                    return true;
            }
        }

        return false;
    }

    private void DrawTileLightWeights(Viewport viewport, IEye eye, Box2Rotated worldBounds, int count)
    {
        viewport.TileLightsReady = false;
        if (_tileDefinitionManager.HdAtlas?.Materials == null || _hdTileShader == _defaultShader ||
            !_cfg.GetCVar(CVars.HdTiles) ||
            !_cfg.GetCVar(CVars.TileMaterials))
        {
            viewport.TileLightTarget?.Dispose();
            viewport.TileLightTarget = null;
            return;
        }

        if (!_lightManager.DrawShadows || count == 0 || !MayHaveHdTiles(eye, worldBounds))
            return;

        using var _ = _prof.Group("Tile material lights");
        Span<int> keys = stackalloc int[3];
        Span<float> scores = stackalloc float[3];
        keys.Clear();
        scores.Clear();
        for (var i = 0; i < count; i++)
        {
            ref var light = ref _lightsToRenderList[i];
            // Do not give decorative, non-occluded fills directional highlights through walls.
            if (light.ShadowMapIndex < 0)
                continue;

            var score = light.Light.Energy / (1f + light.DistanceSquared);
            InsertTileLight(keys, scores, i, score);
        }

        var selected = 0;
        while (selected < scores.Length && scores[selected] > 0)
        {
            ref var light = ref _lightsToRenderList[keys[selected]];
            viewport.TileLightPositions[selected] = light.Position;
            viewport.TileLightColors[selected] = light.Light.Color;
            selected++;
        }

        Array.Clear(viewport.TileLightColors, selected, scores.Length - selected);
        if (selected == 0)
            return;

        viewport.TileLightTarget ??= (RenderTexture) CreateLightRenderTarget(
            viewport.LightRenderTarget.Size, $"{viewport.Name}-TileLights");
        BindRenderTargetImmediate(RtToLoaded(viewport.TileLightTarget));
        GLClearColor(Color.Black);
        GL.ClearStencil(0xFF);
        GL.StencilMask(0xFF);
        GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.StencilBufferBit);
        CheckGlError();
        ApplyLightingFovToBuffer(viewport, eye);
        DrawLightQuads(selected, keys[..selected]);
        viewport.TileLightsReady = true;
    }

    // Fixed-size, stable selection. Never reorder the engine's shadow-map rows.
    internal static void InsertTileLight(Span<int> keys, Span<float> scores, int index, float score)
    {
        for (var i = 0; i < scores.Length; i++)
        {
            if (score <= scores[i])
                continue;

            (score, scores[i]) = (scores[i], score);
            (index, keys[i]) = (keys[i], index);
        }
    }

    private void BindTileMaterials(Viewport viewport, GLShaderProgram shader, HdTileAtlas atlas)
    {
        SetTexture(TextureUnit.Texture2, atlas.Albedo);
        shader.SetUniformTexture("tileColor", TextureUnit.Texture2);
        var local = viewport.TileLightsReady && viewport.TileLightTarget != null;
        var enabled = _lightingReady && _cfg.GetCVar(CVars.TileMaterials) && atlas.Materials != null &&
                      (local || viewport.DirectionalReady);
        shader.SetUniform("useMaterials", enabled ? 1f : 0f);
        if (!enabled)
            return;

        SetTexture(TextureUnit.Texture3, atlas.Materials!);
        SetTexture(TextureUnit.Texture5, _tileDefinitionManager.TileReliefAtlas);
        shader.SetUniformTexture("baseRelief", TextureUnit.Texture5);
        SetTexture(TextureUnit.Texture4, local ? viewport.TileLightTarget!.Texture : _stockTextureWhite);
        shader.SetUniformTexture("tileMaterial", TextureUnit.Texture3);
        shader.SetUniformTexture("tileWeights", TextureUnit.Texture4);
        shader.SetUniform("source0", viewport.TileLightPositions[0]);
        shader.SetUniform("source1", viewport.TileLightPositions[1]);
        shader.SetUniform("source2", viewport.TileLightPositions[2]);
        shader.SetUniform("source3", viewport.DirectionalReady ? viewport.DirectionalSource : Vector2.Zero);
        shader.SetUniform("color0", local ? viewport.TileLightColors[0] : Color.Black);
        shader.SetUniform("color1", local ? viewport.TileLightColors[1] : Color.Black);
        shader.SetUniform("color2", local ? viewport.TileLightColors[2] : Color.Black);
        shader.SetUniform("color3", viewport.DirectionalReady ? viewport.DirectionalColor : Color.Black);
    }
}
