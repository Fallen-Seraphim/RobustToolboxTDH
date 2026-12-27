using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Robust.Client.Graphics;
using Robust.Shared.ContentPack;
using Robust.Shared.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Utility;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Robust.Client.Map;

/// <summary>
/// Optional, sparse companion to the original tile atlas. Only base tiles with a matching
/// .64.png strip take space here; legacy UVs, edge sprites and tile IDs never change.
/// </summary>
internal sealed record HdTileAtlas(Texture Albedo, Texture? Materials, Dictionary<int, Box2[]> Regions)
{
    private const int Size = 64;
    private const int Pitch = Size + 2; // replicate one texel around each variant
    private const int MaxColumns = 2048 / Pitch;

    public static HdTileAtlas? Load(IResourceManager resources, List<ITileDefinition> definitions, Action<string> warn)
    {
        var tiles = definitions.Where(d => resources.ContentFileExists(d.Sprite!.Value.WithExtension("64.png"))).ToList();
        if (tiles.Count == 0)
            return null;

        // Bound this optional page independently of the base atlas, including on GLES.
        var unique = tiles.DistinctBy(d => (d.Sprite, d.Variants));
        var capacity = Math.Min(unique.Sum(d => d.Variants), MaxColumns * MaxColumns);
        if (capacity == 0)
            return null;

        var columns = (int) Math.Ceiling(Math.Sqrt(capacity));
        var rows = (capacity + columns - 1) / columns;
        using var colors = new Image<Rgba32>(columns * Pitch, rows * Pitch);
        Image<Rgba32>? materials = null;
        var regions = new Dictionary<int, Box2[]>();
        var packed = new Dictionary<(ResPath, int), Box2[]>();
        var next = 0;
        try
        {
            foreach (var tile in tiles)
            {
                var path = tile.Sprite!.Value;
                var key = (path, (int) tile.Variants);
                if (packed.TryGetValue(key, out var existing))
                {
                    regions.Add(tile.TileId, existing);
                    continue;
                }

                if (next + tile.Variants > capacity)
                {
                    warn($"HD tile atlas full; using original tile for {path}.");
                    continue;
                }

                using var color = LoadStrip(resources, path.WithExtension("64.png"), tile.Variants, warn);
                if (color == null)
                    continue;

                using var material = LoadStrip(resources, path.WithExtension("material.png"), tile.Variants, warn);
                using var generated = material == null ? new Image<Rgba32>(color.Width, color.Height) : null;
                materials ??= new Image<Rgba32>(colors.Width, colors.Height, new Rgba32(128, 128, 255, 0));

                var variants = new Box2[tile.Variants];
                for (var i = 0; i < variants.Length; i++, next++)
                {
                    variants[i] = PackVariant(color, i, colors, next);
                    if (generated != null)
                        GenerateRelief(color, i * Size, Size, generated, i * Size, 0);
                    PackVariant(material ?? generated!, i, materials, next);
                }

                packed.Add(key, variants);
                regions.Add(tile.TileId, variants);
            }

            if (regions.Count == 0)
                return null;

            var linear = TextureLoadParameters.Default;
            linear.Srgb = false;
            return new HdTileAtlas(
                Texture.LoadFromImage(colors, "HD tile colours"),
                materials == null ? null : Texture.LoadFromImage(materials, "Tile materials", linear),
                regions);
        }
        finally
        {
            materials?.Dispose();
        }
    }

    // Sample within one variation only. Transparent pixels must not emboss adjacent edges.
    internal static void GenerateRelief(Image<Rgba32> source, int start, int size, Image<Rgba32> target, int dx, int dy)
    {
        static int Value(Rgba32 p) => (54 * p.R + 183 * p.G + 19 * p.B) >> 8;
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var center = source[start + x, y];
            int Sample(int u, int v)
            {
                var p = source[start + Math.Clamp(u, 0, size - 1), Math.Clamp(v, 0, size - 1)];
                return Value(p.A < 128 ? center : p);
            }
            var gx = (Sample(x - 1, y) - Sample(x + 1, y)) / 5;
            var gy = (Sample(x, y + 1) - Sample(x, y - 1)) / 5;
            target[dx + x, dy + y] = center.A < 128 ? new Rgba32(128,128,255,0) :
                new Rgba32((byte)(128 + gx), (byte)(128 + gy), 195, 24);
        }
    }

    private static Image<Rgba32>? LoadStrip(IResourceManager resources, ResPath path, int count, Action<string> warn)
    {
        if (!resources.TryContentFileRead(path, out var stream))
            return null;

        using (stream)
            return DecodeStrip(stream, path, count, warn);
    }

    internal static Image<Rgba32>? DecodeStrip(Stream stream, ResPath path, int count, Action<string> warn)
    {
        try
        {
            var image = Image.Load<Rgba32>(stream);
            if (image.Width == count * Size && image.Height == Size)
                return image;

            image.Dispose();
            warn($"Ignoring optional tile strip {path}: expected {count * Size}x{Size} pixels.");
        }
        catch (Exception e) when (e is ImageFormatException or InvalidDataException or IOException or NotSupportedException)
        {
            warn($"Ignoring optional tile strip {path}: {e.Message}");
        }

        return null;
    }

    internal static Box2 PackVariant(Image<Rgba32> strip, int variant, Image<Rgba32> page, int slot)
    {
        var columns = page.Width / Pitch;
        var x = slot % columns * Pitch + 1;
        var y = slot / columns * Pitch + 1;
        for (var v = -1; v <= Size; v++)
        {
            for (var u = -1; u <= Size; u++)
            {
                page[x + u, y + v] = strip[variant * Size + Math.Clamp(u, 0, Size - 1), Math.Clamp(v, 0, Size - 1)];
            }
        }

        return Box2.FromDimensions(x / (float) page.Width, (page.Height - y - Size) / (float) page.Height,
            Size / (float) page.Width, Size / (float) page.Height);
    }
}
