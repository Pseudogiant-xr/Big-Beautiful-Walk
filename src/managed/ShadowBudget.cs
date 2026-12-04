using System;

namespace BigWalkDLSS;

// Engine-free rules for the two shadow budgets, kept separate so the CPU checks can exercise them.
internal static class ShadowBudget
{
    // Near-tile options, as the largest tile each cascade may use. A cap never enlarges a tile, so on
    // atlases below 16384 the near tiles only shrink where they exceed the cap.
    internal static readonly string[] NearTileNames = { "8K / 8K / 8K / 8K", "4K / 4K / 8K / 8K", "2K / 4K / 8K / 8K" };
    internal const int DefaultNearTiles = 1;
    private static readonly int[][] NearTileCaps =
    {
        new[] { 8192, 8192, 8192, 8192 },
        new[] { 4096, 4096, 8192, 8192 },
        new[] { 2048, 4096, 8192, 8192 }
    };

    // The Home choice stores the nearest tile's cap in pixels: 8192, 4096 or 2048.
    internal static int NearTilesFromCap(float cap) =>
        !float.IsFinite(cap) ? DefaultNearTiles : cap >= 6144 ? 0 : cap >= 3072 ? 1 : 2;

    internal static int ClampNearTiles(float option) =>
        float.IsFinite(option) ? Math.Clamp((int)Math.Round(option), 0, NearTileCaps.Length - 1) : DefaultNearTiles;

    // URP's stock layout: equal square tiles, row-major in a two-column grid.
    internal static bool IsStockLayout(int count, int stockTile, int[] offsetX, int[] offsetY, int[] resolution)
    {
        if (count < 1 || stockTile <= 0) return false;
        for (int i = 0; i < count; i++)
            if (resolution[i] != stockTile || offsetX[i] != (i % 2) * stockTile || offsetY[i] != (i / 2) * stockTile) return false;
        return true;
    }

    // Plans per-cascade tiles inside the unchanged atlas. Returns false when the option changes nothing
    // or the tiles would not fit; the caller then leaves the stock layout alone.
    internal static bool PlanTiles(int option, int count, int stockTile, int atlasWidth, int atlasHeight,
        out int[] size, out int[] offsetX, out int[] offsetY)
    {
        size = new int[Math.Max(count, 0)]; offsetX = new int[size.Length]; offsetY = new int[size.Length];
        if (count < 2 || count > 4 || stockTile <= 0 || atlasWidth <= 0 || atlasHeight <= 0) return false;
        var caps = NearTileCaps[ClampNearTiles(option)];
        bool changed = false;
        for (int i = 0; i < count; i++)
        {
            size[i] = Math.Min(stockTile, caps[i]);
            changed |= size[i] != stockTile;
        }
        if (!changed) return false;
        // Largest tiles first, left to right, wrapping into rows; the stable sort keeps cascade order on ties.
        var order = new int[count];
        for (int i = 0; i < count; i++) order[i] = i;
        var sizes = size;
        Array.Sort(order, (a, b) => sizes[b] != sizes[a] ? sizes[b].CompareTo(sizes[a]) : a.CompareTo(b));
        int x = 0, y = 0, row = 0;
        foreach (int i in order)
        {
            if (x + size[i] > atlasWidth) { x = 0; y += row; row = 0; }
            if (x + size[i] > atlasWidth || y + size[i] > atlasHeight) return false;
            offsetX[i] = x; offsetY[i] = y;
            x += size[i]; row = Math.Max(row, size[i]);
        }
        return true;
    }

    // Largest tile each option allows for the nearest cascade, for the panel's live readout.
    internal static int NearCap(int option) => NearTileCaps[ClampNearTiles(option)][0];

    // Stable-fit snapping keeps the world origin on a texel boundary of the shadow tile, so static shadow
    // edges do not crawl as the camera moves. The engine snaps to the stock tile; a smaller tile needs the
    // coarser grid. Returns the clip-space shift that puts this origin coordinate on the grid of a tile
    // of the given size (one texel is 2 / size in clip space). The origin is first recovered as a whole
    // stock-grid index and only then rounded to the coarser grid, so rounding noise in the matrices cannot
    // pick a different coarse texel from one frame to the next. The shift is about half a coarse texel at most.
    internal static float TexelSnap(float originClip, int stockSize, int size)
    {
        if (!float.IsFinite(originClip) || size <= 0 || stockSize <= 0) return 0;
        if (stockSize < size || stockSize % size != 0)
        {
            double texels = originClip * (size / 2.0);
            return (float)((Math.Round(texels) - texels) * (2.0 / size));
        }
        int ratio = stockSize / size;
        double stock = Math.Round(originClip * (stockSize / 2.0));
        double coarse = Math.Round(stock / ratio, MidpointRounding.ToEven);
        return (float)(coarse * (2.0 / size) - originClip);
    }

    // Lamp-shadow range at a given sun altitude. Daylight and an unknown altitude hold the floor; the
    // range grows with a smoothstep as the sun drops from the horizon to the night angle.
    internal static float LampRange(double sunAltitude, float floor, float night, float nightAngle)
    {
        if (!float.IsFinite(floor) || floor <= 0) return float.NaN;
        if (!float.IsFinite(night) || night < floor) night = floor;
        if (!double.IsFinite(sunAltitude) || sunAltitude >= 0) return floor;
        float angle = float.IsFinite(nightAngle) ? Math.Clamp(nightAngle, -30f, -.5f) : -4f;
        float t = (float)Math.Clamp(sunAltitude / angle, 0, 1);
        t = t * t * (3 - 2 * t);
        return floor + (night - floor) * t;
    }

    // Width of the strength fade beyond the range, so a lamp is at full strength out to the range itself.
    internal static float FadeBand(float range) => Math.Max(10f, range * .1f);

    // Wanted shadow strength factor for a lamp at this distance: 1 inside the range, 0 beyond the band.
    internal static float LampTarget(float distance, float range)
    {
        if (!float.IsFinite(distance) || !float.IsFinite(range)) return 0;
        float band = FadeBand(range);
        return Math.Clamp((range + band - distance) / band, 0f, 1f);
    }

    // Moves a lamp's factor toward its target at a fixed rate, so jumps in the clock, loading into night
    // or switching the feature on never turn many lamp shadows on at full strength in one frame.
    internal static float Step(float current, float target, float seconds, float rampSeconds)
    {
        if (!float.IsFinite(current)) current = 0;
        if (!float.IsFinite(target)) target = 0;
        float step = rampSeconds > 0 && float.IsFinite(seconds) ? Math.Max(0, seconds) / rampSeconds : 1;
        return current < target ? Math.Min(target, current + step) : Math.Max(target, current - step);
    }
}
