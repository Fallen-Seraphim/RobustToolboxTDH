# TDH mixed-resolution art

## Entity sprites

Add the following fields at the top level of an RSI meta.json for a one-tile HD frame.

```json
{
    "size": {"x": 64, "y": 64},
    "pixelsPerMeter": 64
}
```

Keep the other manifest fields and double the pixel dimensions of every frame in every state. Density applies to the whole RSI. Leave layer offsets and scale in world units unchanged. A 96 by 64 frame at density 64 covers 1.5 by 1 metres. Omitted density means 32, so an existing 64 by 64 frame still covers two tiles per side. Raw textures and UI controls using pixel dimensions retain their own sizing.

## Floors

Keep floor.png for fallback. Supply floor.64.png as a horizontal strip with one 64 by 64 square per variant in the original order. Optional floor.material.png uses identical dimensions. The HD page is bounded at 2048 per side. Definitions sharing the same path and variant count reuse slots.

## Lighting

The server replicates light.directional, light.directional_energy, light.directional_angle, light.directional_color and light.directional_shadows. Fallback energy defaults to zero. A map with a disabled directional source stays dark even if fallback energy is positive. Test material response both with and without local lamps.
