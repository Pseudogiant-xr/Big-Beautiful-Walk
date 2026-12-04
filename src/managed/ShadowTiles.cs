using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using MainShadowPass = UnityEngine.Rendering.Universal.Internal.MainLightShadowCasterPass;

namespace BigWalkDLSS;

// Smaller tiles for the near sun-shadow cascades inside the unchanged atlas. URP gives every cascade
// the same tile, so at a 16384 atlas the first 25 m and the next 75 m are drawn at 8192 pixels; at low
// sun those two tiles carry most of the shadow-drawing cost. Culling is untouched: only each slice's
// viewport and world-to-atlas transform change, after Setup and before URP reads them to render.
internal static class ShadowTiles
{
    private const int FailureLimit = 5;
    private static Harmony? _harmony;
    internal static Func<int> Option = () => 0;
    private static int _failures, _lastOption = -1;
    private static bool _disabled;
    private static string _lastLayout = "";
    private static long _applied, _skipped;
    // Nearest cascade's tile in the most recent layout, for the Home panel's live readout.
    internal static int LiveNearTile { get; private set; }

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
                _lastOption = option; _lastLayout = "";
                Plugin.Instance.Log.LogInfo($"Near shadow tiles: option={ShadowBudget.NearTileNames[option]} (applied={_applied}, skipped={_skipped} under the previous option).");
                _applied = _skipped = 0;
            }
            if (__instance.m_CreateEmptyShadowmap) return;
            int count = __instance.m_ShadowCasterCascadesCount;
            var slices = __instance.m_CascadeSlices;
            if (slices == null || count < 2 || count > 4 || count > slices.Length) return;
            int width = __instance.m_RenderTargetWidth, height = __instance.m_RenderTargetHeight;
            var oldX = new int[count]; var oldY = new int[count]; var oldSize = new int[count];
            for (int i = 0; i < count; i++)
            {
                ShadowSliceData slice = slices[i];
                oldX[i] = slice.offsetX; oldY[i] = slice.offsetY; oldSize[i] = slice.resolution;
            }
            int stock = oldSize[0];
            LiveNearTile = stock;
            // Only rewrite a freshly extracted stock layout, so the change can never compound.
            if (!ShadowBudget.IsStockLayout(count, stock, oldX, oldY, oldSize)) { _skipped++; return; }
            if (!ShadowBudget.PlanTiles(option, count, stock, width, height, out var size, out var newX, out var newY)) return;
            // Build every slice before writing any, so a failure cannot leave overlapping tiles.
            var updated = new ShadowSliceData[count];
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
                slice.shadowTransform = t; slice.offsetX = newX[i]; slice.offsetY = newY[i]; slice.resolution = size[i];
                updated[i] = slice;
            }
            for (int i = 0; i < count; i++) slices[i] = updated[i];
            _applied++;
            LiveNearTile = size[0];
            string layout = $"atlas {width}x{height}, stock tile {stock} -> {string.Join("/", size)}";
            if (layout != _lastLayout) { _lastLayout = layout; Plugin.Instance.Log.LogInfo("Near shadow tiles: " + layout + "."); }
            _failures = 0;
        }
        catch (Exception error)
        {
            if (++_failures >= FailureLimit) _disabled = true;
            Plugin.Instance.Log.LogWarning($"Near shadow tiles failed ({_failures}): {error.GetType().Name}: {error.Message}" +
                (_disabled ? " Disabled until restart; sun shadows use the stock layout." : ""));
        }
    }

    internal static void Shutdown()
    {
        _disabled = true;
        try { _harmony?.UnpatchSelf(); }
        catch (Exception error) { Plugin.Instance.Log.LogWarning("Near shadow tiles could not unpatch: " + error.GetType().Name); }
        finally { _harmony = null; }
    }
}
