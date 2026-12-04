using System;
using BigWalkDLSS;

static void Check(bool value, string reason) { if (!value) throw new Exception(reason); }
Check(UpscalingOptions.Scale(5) == 1f, "DLAA must use native resolution");
Check(UpscalingOptions.Scale(3) > .33f && UpscalingOptions.Scale(3) < .34f, "Ultra Performance ratio incorrect");
Check(UpscalingOptions.Scale(1) < UpscalingOptions.Scale(2), "Balanced must render below Quality");
Check(!UpscalingOptions.ValidPreset(7) && !UpscalingOptions.ValidPreset(9) && !UpscalingOptions.ValidPreset(14), "Reserved preset exposed");
foreach(int preset in UpscalingOptions.PresetValues) Check(UpscalingOptions.ValidPreset(preset), "UI preset rejected");
foreach(int backend in new[] { 1, 2, 3, -1 })
{
    Check(!UpscalingPresentation.QualityName(backend, 5).Contains("DLAA"), "Other upscaler labelled DLAA");
    Check(!UpscalingPresentation.ActiveStatus(backend, 2).Contains("DLSS"), "Other upscaler status labelled DLSS");
}
Check(UpscalingPresentation.QualityName(0, 5).Contains("DLAA"), "DLSS native AA lost its name");
Check(Compatibility.Check("6000.3.17f1", "1.6.0 2609301522", true, false) == "", "Tested game rejected");
Check(Compatibility.Check("6000.3.17f1", "1.6.0 2610010000", true, false).Length > 0, "Different build stamp accepted");
Check(Compatibility.Check("6000.4.0f1", "1.7.0", true, false).Length > 0, "Untested update accepted");
Check(Compatibility.Check("6000.4.0f1", "1.7.0", true, true) == "", "Explicit version override ignored");
Check(Compatibility.Check("6000.3.17f1", "1.6.0", false, true).Length > 0, "Version override bypassed API restriction");
foreach (string preset in new[] { "Balanced", "Quality", "Extreme" })
{
    var values = GraphicsPresets.Values(preset, 16384);
    float distance = values["Shadows.Distance"];
    float previous = 0;
    for (int index = 1; index <= 3; index++)
    {
        float split = values["Shadows.Split4_" + index];
        Check(split > previous && split < 1, "Preset cascade order invalid");
        if (index == 1) Check(Math.Abs(split * distance - 25) < .001f, "Preset lost near coverage");
        previous = split;
    }
    Check(values["Vegetation.ShadowDistance"] == distance, "Vegetation and main range differ");
}
Check(GraphicsPresets.Values("Extreme", 8192)["Shadows.MainResolution"] == 8192, "16K selected on unsupported hardware");
var extreme = GraphicsPresets.Values("Extreme", 16384);
Check(extreme["Shadows.MainResolution"] == 16384 && extreme["Shadows.Distance"] == 2000 &&
    extreme["Vegetation.ShadowDistance"] == 2000 && extreme["Shadows.Cascades"] == 4 && extreme["Geometry.LodBias"] == 4,
    "Experimental performance work reduced Extreme's image-quality settings");
Check(!extreme.ContainsKey("Shadows.ConservativeCulling"), "Experimental culling must remain a separate opt-in");
var captured = new[] { .067f, .2f, .467f };
var restored = GraphicsLimits.CascadeSplits(captured);
for (int i = 0; i < captured.Length; i++) Check(restored[i] == captured[i], "Captured splits changed");
var random = new Random(7481);
for (int iteration = 0; iteration < 20000; iteration++)
{
    float[] input = iteration == 0 ? new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity } :
        new[] { (float)random.NextDouble() * 3 - 1, (float)random.NextDouble() * 3 - 1, (float)random.NextDouble() * 3 - 1 };
    float previous = 0;
    foreach (float split in GraphicsLimits.CascadeSplits(input))
    { Check(float.IsFinite(split) && split > previous && split < 1, "Cascade bounds invalid"); previous = split; }
}
foreach (string preset in new[] { "Balanced", "Quality", "Extreme" })
{
    // ApplyPreset clears every override first, so a shadow budget missing here would be switched off.
    var values = GraphicsPresets.Values(preset, 16384);
    Check(values.TryGetValue("Shadows.NearTiles", out float near) && ShadowBudget.NearTilesFromCap(near) == ShadowBudget.DefaultNearTiles, "Preset dropped the near-tile default");
    Check(values.TryGetValue("Shadows.LampTimeOfDay", out float lamps) && lamps == 1, "Preset dropped time-of-day lamp shadows");
}
Check(ShadowBudget.NearTilesFromCap(8192) == 0 && ShadowBudget.NearTilesFromCap(4096) == 1 && ShadowBudget.NearTilesFromCap(2048) == 2 &&
    ShadowBudget.NearTilesFromCap(float.NaN) == ShadowBudget.DefaultNearTiles, "Near-tile choice mapping changed");

static bool Overlap(int ax, int ay, int a, int bx, int by, int b) => ax < bx + b && bx < ax + a && ay < by + b && by < ay + a;
// Measured layouts at the 16384 atlas.
int[][] expected = { null!, new[] { 4096, 4096, 8192, 8192 }, new[] { 2048, 4096, 8192, 8192 } };
Check(!ShadowBudget.PlanTiles(0, 4, 8192, 16384, 16384, out _, out _, out _), "Full option must keep the stock layout");
for (int option = 1; option <= 2; option++)
{
    Check(ShadowBudget.PlanTiles(option, 4, 8192, 16384, 16384, out var size, out _, out _), "16K layout rejected");
    for (int i = 0; i < 4; i++) Check(size[i] == expected[option][i], "16K tile sizes differ from the measured layout");
}
// Every atlas, cascade count and option: tiles never grow, never overlap and stay inside the atlas.
int planned = 0;
foreach (int atlas in new[] { 256, 512, 1024, 2048, 4096, 8192, 16384 })
    for (int count = 1; count <= 4; count++)
        for (int option = 0; option <= 2; option++)
        {
            int width = atlas, height = count == 2 ? atlas / 2 : atlas, stock = count == 1 ? atlas : atlas / 2;
            var stockX = new int[count]; var stockY = new int[count]; var stockSize = new int[count];
            for (int i = 0; i < count; i++) { stockX[i] = (i % 2) * stock; stockY[i] = (i / 2) * stock; stockSize[i] = stock; }
            Check(ShadowBudget.IsStockLayout(count, stock, stockX, stockY, stockSize), "Stock layout not recognised");
            if (!ShadowBudget.PlanTiles(option, count, stock, width, height, out var size, out var x, out var y))
            {
                Check(option == 0 || count < 2 || stock <= 4096 && (option == 1 || stock <= 2048), "Shrinkable layout left unchanged");
                continue;
            }
            planned++;
            Check(!ShadowBudget.IsStockLayout(count, stock, x, y, size), "Planned layout mistaken for stock");
            for (int i = 0; i < count; i++)
            {
                Check(size[i] > 0 && size[i] <= stock && x[i] >= 0 && y[i] >= 0 && x[i] + size[i] <= width && y[i] + size[i] <= height, "Tile outside the atlas");
                Check(i == 0 || size[i] >= size[i - 1], "A farther cascade got a smaller tile");
                for (int j = 0; j < i; j++) Check(!Overlap(x[i], y[i], size[i], x[j], y[j], size[j]), "Tiles overlap");
            }
        }
Check(planned > 0, "No layouts planned");
// A retiled layout is never mistaken for a fresh one, so the rewrite cannot compound.
Check(!ShadowBudget.IsStockLayout(4, 8192, new[] { 8192, 12288, 0, 8192 }, new[] { 0, 0, 0, 0 }, new[] { 4096, 4096, 8192, 8192 }), "Compounding guard failed");

// Lamp range: floor by day and when unknown, night range below the night angle, monotonic in between.
const float floor = 100, night = 2000, angle = -4;
Check(ShadowBudget.LampRange(30, floor, night, angle) == floor && ShadowBudget.LampRange(0, floor, night, angle) == floor, "Daylight range left the floor");
Check(ShadowBudget.LampRange(double.NaN, floor, night, angle) == floor, "Unknown sun must hold the floor");
Check(ShadowBudget.LampRange(-4, floor, night, angle) == night && ShadowBudget.LampRange(-40, floor, night, angle) == night, "Night range not reached");
Check(ShadowBudget.LampRange(-10, floor, 50, angle) == floor, "Night range below the floor");
float last = floor;
for (double altitude = 0; altitude >= -6; altitude -= .01)
{
    float range = ShadowBudget.LampRange(altitude, floor, night, angle);
    Check(range >= last - .001f && range >= floor && range <= night, "Range not monotonic or out of bounds");
    last = range;
}
Check(ShadowBudget.LampRange(-.05, floor, night, angle) - floor < 2, "Range jumps at sunset");
// Distance fade: full strength out to the range, zero past the band.
Check(ShadowBudget.LampTarget(100, 100) == 1 && ShadowBudget.LampTarget(99, 100) == 1, "Lamp inside the floor faded");
Check(ShadowBudget.LampTarget(110, 100) == 0 && ShadowBudget.LampTarget(105, 100) > 0 && ShadowBudget.LampTarget(105, 100) < 1, "Fade band wrong");
Check(ShadowBudget.LampTarget(2100, 2000) > 0 && ShadowBudget.LampTarget(2200, 2000) == 0, "Far fade band wrong");
Check(ShadowBudget.LampTarget(float.NaN, 100) == 0, "Unknown distance must not cast");
// Ramp: never jumps by more than the elapsed share of the ramp, and lands exactly on the target.
float factor = 0;
int frames = 0;
while (factor < 1 && frames < 10000) { float next = ShadowBudget.Step(factor, 1, 1 / 60f, 1.5f); Check(next - factor <= 1 / 90f + 1e-6f, "Ramp step too large"); factor = next; frames++; }
Check(factor == 1 && frames >= 89 && frames <= 91, "Ramp duration wrong");
Check(ShadowBudget.Step(.5f, 0, 10, 1.5f) == 0 && ShadowBudget.Step(.5f, .5f, 1, 1.5f) == .5f, "Ramp overshoot or drift");
// Texel re-snapping for smaller tiles: starts from an origin the engine put on the stock grid (plus float
// noise), lands on the smaller tile's grid, moves at most half a coarse texel, and never depends on the noise.
var snapRandom = new Random(88);
foreach (int stockTile in new[] { 4096, 8192 })
foreach (int tile in new[] { 2048, 4096 })
{
    if (tile > stockTile) continue;
    float texel = 2f / tile, stockTexel = 2f / stockTile;
    for (int i = 0; i < 2000; i++)
    {
        int k = snapRandom.Next(-stockTile / 2, stockTile / 2);
        float exact = k * stockTexel;
        float shift = ShadowBudget.TexelSnap(exact, stockTile, tile);
        double onGrid = (exact + shift) / texel;
        Check(Math.Abs(onGrid - Math.Round(onGrid)) < 1e-3, "Re-snapped origin is off the tile's texel grid");
        Check(Math.Abs(shift) <= texel / 2 + 1e-6, "Re-snap moved more than half a texel");
        foreach (float noisy in new[] { MathF.BitDecrement(exact), MathF.BitIncrement(exact), exact + stockTexel * 1e-3f, exact - stockTexel * 1e-3f })
            Check(Math.Abs(noisy + ShadowBudget.TexelSnap(noisy, stockTile, tile) - (exact + shift)) < 1e-6, "Float noise changed the chosen texel");
    }
}
Check(Math.Abs(ShadowBudget.TexelSnap(5 * (2f / 4096), 8192, 4096)) < 1e-7, "On-grid origin moved");
Check(Math.Abs(ShadowBudget.TexelSnap(.3f, 4096, 8192) - ((float)Math.Round(.3 * 4096) / 4096 - .3f)) < 1e-6, "Larger-than-stock tile must use plain rounding");

Check(ShadowBudget.TexelSnap(float.NaN, 8192, 4096) == 0 && ShadowBudget.TexelSnap(.3f, 8192, 0) == 0, "Invalid re-snap input changed the projection");
Check(ShadowBudget.NearCap(0) == 8192 && ShadowBudget.NearCap(1) == 4096 && ShadowBudget.NearCap(2) == 2048, "Near-tile readout caps wrong");
Console.WriteLine("Graphics checks passed: compatibility gates, preset coverage/hardware fallback, captured restoration, 20000 cascade cases, near-tile layouts, texel re-snap, lamp range, fade and ramp.");
