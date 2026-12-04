using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using MainShadowPass = UnityEngine.Rendering.Universal.Internal.MainLightShadowCasterPass;

namespace BigWalkDLSS;

// Smaller tiles for the near sun-shadow cascades inside the unchanged atlas. URP gives every cascade
// the same tile, so at a 16384 atlas the first 25 m and the next 75 m are drawn at 8192 pixels; at low
// sun those two tiles carry most of the shadow-drawing cost. Culling is untouched: only each slice's
// viewport, world-to-atlas transform and (for a smaller tile) a sub-texel projection shift change,
// after Setup and before URP reads them to render.
internal static class ShadowTiles
{
    private const int FailureLimit = 5;
    private static Harmony? _harmony;
    internal static Func<int> Option = () => 0;
    private static int _failures, _lastOption = -1;
    private static bool _disabled;

    private static long _applied, _skipped;
    // Nearest cascade's cap in the layout last drawn (8192 for the engine's own), for the panel's readout.
    internal static int LiveCap { get; private set; } = 8192;
    // The last plan, reused while the option, cascade count, stock tile and atlas stay the same.
    private static int _planOption = -1, _planCount, _planStock, _planW, _planH;
    private static bool _planOk;
    private static int[] _planSize = Array.Empty<int>(), _planX = Array.Empty<int>(), _planY = Array.Empty<int>();
    private static readonly int[] OldX = new int[4], OldY = new int[4], OldSize = new int[4];
    private static readonly ShadowSliceData[] Updated = new ShadowSliceData[4];

    internal static void Initialize()
    {
        try
        {
            _harmony = new Harmony("local.bigwalk.shadow-tiles");
            // Run before the read-only shadow-pass probe so its snapshots show the layout actually used.
            _harmony.Patch(AccessTools.Method(typeof(MainShadowPass), nameof(MainShadowPass.Setup),
                new[] { typeof(UniversalRenderingData), typeof(UniversalCameraData), typeof(UniversalLightData), typeof(UniversalShadowData) }),
                postfix: new HarmonyMethod(typeof(ShadowTiles), nameof(AfterSetup)) { priority = Priority.High });
        }
        catch (Exception error)
        {
            _disabled = true;
            Plugin.Instance.Log.LogWarning("Near shadow tiles unavailable; sun shadows keep the stock layout. " + error.Message);
        }
    }

    private static void AfterSetup(MainShadowPass __instance, bool __result)
    {
        if (_disabled || !__result) return;
        try
        {
            int option = ShadowBudget.ClampNearTiles(Option());
            if (option != _lastOption)
            {
                _lastOption = option;
                Plugin.Instance.Log.LogInfo($"Near shadow tiles: option={ShadowBudget.NearTileNames[option]} (applied={_applied}, skipped={_skipped} under the previous option).");
                _applied = _skipped = 0;
            }
            // An empty pass (another camera, or no shadows) leaves the readout alone; a real pass starts from stock.
            if (__instance.m_CreateEmptyShadowmap) return;
            LiveCap = 8192;
            int count = __instance.m_ShadowCasterCascadesCount;
            var slices = __instance.m_CascadeSlices;
            if (slices == null || count < 2 || count > 4 || count > slices.Length) return;
            int width = __instance.m_RenderTargetWidth, height = __instance.m_RenderTargetHeight;
            for (int i = 0; i < count; i++)
            {
                ShadowSliceData slice = slices[i];
                OldX[i] = slice.offsetX; OldY[i] = slice.offsetY; OldSize[i] = slice.resolution;
            }
            int stock = OldSize[0];
            // Only rewrite a freshly extracted stock layout, so the change can never compound.
            if (!ShadowBudget.IsStockLayout(count, stock, OldX, OldY, OldSize)) { _skipped++; return; }
            if (option != _planOption || count != _planCount || stock != _planStock || width != _planW || height != _planH)
            {
                _planOption = option; _planCount = count; _planStock = stock; _planW = width; _planH = height;
                _planOk = ShadowBudget.PlanTiles(option, count, stock, width, height, out _planSize, out _planX, out _planY);
                if (_planOk) Plugin.Instance.Log.LogInfo($"Near shadow tiles: atlas {width}x{height}, stock tile {stock} -> {string.Join("/", _planSize)}.");
            }
            if (!_planOk) return;
            var size = _planSize; var newX = _planX; var newY = _planY;
            // Build every slice before writing any, so a failure cannot leave overlapping tiles.
            for (int i = 0; i < count; i++)
            {
                ShadowSliceData slice = slices[i];
                float scale = size[i] / (float)slice.resolution;
                float fromX = slice.offsetX / (float)width, fromY = slice.offsetY / (float)height;
                float toX = newX[i] / (float)width, toY = newY[i] / (float)height;
                Matrix4x4 t = slice.shadowTransform;
                // Rows 0 and 1 map to atlas UV: row' = scale * (row - oldOffset * row3) + newOffset * row3.
                t.m00 = scale * (t.m00 - fromX * t.m30) + toX * t.m30; t.m01 = scale * (t.m01 - fromX * t.m31) + toX * t.m31;
                t.m02 = scale * (t.m02 - fromX * t.m32) + toX * t.m32; t.m03 = scale * (t.m03 - fromX * t.m33) + toX * t.m33;
                t.m10 = scale * (t.m10 - fromY * t.m30) + toY * t.m30; t.m11 = scale * (t.m11 - fromY * t.m31) + toY * t.m31;
                t.m12 = scale * (t.m12 - fromY * t.m32) + toY * t.m32; t.m13 = scale * (t.m13 - fromY * t.m33) + toY * t.m33;
                if (size[i] != slice.resolution)
                {
                    // Re-snap the orthographic projection to the smaller tile's texel grid. A clip-space shift d
                    // moves atlas UV by d / 2 scaled to the tile; directional cascades have row3 = (0, 0, 0, 1).
                    Matrix4x4 projection = slice.projectionMatrix, view = slice.viewMatrix;
                    // Clip-space position of the world origin: rows 0 and 1 of projection * view, column 3.
                    float originX = projection.m00 * view.m03 + projection.m01 * view.m13 + projection.m02 * view.m23 + projection.m03 * view.m33;
                    float originY = projection.m10 * view.m03 + projection.m11 * view.m13 + projection.m12 * view.m23 + projection.m13 * view.m33;
                    float dx = ShadowBudget.TexelSnap(originX, slice.resolution, size[i]), dy = ShadowBudget.TexelSnap(originY, slice.resolution, size[i]);
                    if (Plugin.Diagnostics.Value) SamplePhase(originX, originY, slice.resolution);
                    projection.m03 += dx; projection.m13 += dy;
                    slice.projectionMatrix = projection;
                    t.m03 += .5f * dx * size[i] / width; t.m13 += .5f * dy * size[i] / height;
                }
                slice.shadowTransform = t; slice.offsetX = newX[i]; slice.offsetY = newY[i]; slice.resolution = size[i];
                Updated[i] = slice;
            }
            for (int i = 0; i < count; i++) slices[i] = Updated[i];
            _applied++;
            LiveCap = ShadowBudget.NearCap(option);
            _failures = 0;
        }
        catch (Exception error)
        {
            if (++_failures >= FailureLimit) _disabled = true;
            Plugin.Instance.Log.LogWarning($"Near shadow tiles failed ({_failures}): {error.GetType().Name}: {error.Message}" +
                (_disabled ? " Disabled until restart; sun shadows use the stock layout." : ""));
        }
    }

    // Diagnostic: how far the engine's cascade origins sit from the stock texel grid. The re-snap assumes
    // they sit on it; a large phase would mean the engine snaps differently.
    private static double _phaseMax;
    private static long _phaseSamples;
    private static void SamplePhase(float originX, float originY, int stock)
    {
        if (!float.IsFinite(originX) || !float.IsFinite(originY)) return;
        double x = originX * (stock / 2.0), y = originY * (stock / 2.0);
        _phaseMax = Math.Max(_phaseMax, Math.Max(Math.Abs(x - Math.Round(x)), Math.Abs(y - Math.Round(y))));
        if (++_phaseSamples % 5000 != 0) return;
        Plugin.Instance.Log.LogInfo($"Near shadow tiles: largest distance of {_phaseSamples} cascade origins from the stock texel grid = {_phaseMax:0.####} texel.");
    }

    internal static void Shutdown()
    {
        _disabled = true;
        try { _harmony?.UnpatchSelf(); }
        catch (Exception error) { Plugin.Instance.Log.LogWarning("Near shadow tiles could not unpatch: " + error.GetType().Name); }
        finally { _harmony = null; }
    }
}
