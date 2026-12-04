using System;
using UnityEngine;

namespace BigWalkDLSS;

public sealed class Controller : MonoBehaviour
{
    // Only an upscaler failure stops the upscaler. The menu, capture and plant casters are isolated
    // from it and from each other, and each disables itself after repeated consecutive failures.
    private static readonly FaultGuard Menu = new("Home menu", Warn), Capture = new("Performance capture", Warn),
        Plants = new("Small-plant casters", Warn), Lamps = new("Lamp shadows", Warn);
    private static void Warn(string message) => Plugin.Instance.Log.LogWarning(message);
    public Controller(IntPtr pointer) : base(pointer) { }
    public void Update()
    {
        double now = Time.realtimeSinceStartupAsDouble;
        // Close restores the Rewired maps and cursor a disabled menu would otherwise leave captured.
        Menu.Run(AdvancedGraphics.Update, now, AdvancedGraphics.Close);
        try { Plugin.Tick(); }
        catch (Exception error) { Plugin.StopAfterError(error); }
        Capture.Run(PerformanceCapture.Tick, now, PerformanceCapture.Shutdown);
        Plants.Run(SmallPlantShadows.Tick, now);
        // A failing lamp sweep puts every lamp back before it disables itself.
        Lamps.Run(LampShadows.Tick, now, LampShadows.Stop);
    }
    public void LateUpdate() => AdvancedGraphics.LateUpdate();
    public void OnGUI() => AdvancedGraphics.Draw();
    public void OnApplicationFocus(bool focused) { if (!focused) { PerformanceCapture.FocusChanged(false); AdvancedGraphics.Close(); } }
    public void OnApplicationQuit() { PerformanceCapture.Shutdown(); SmallPlantShadows.Shutdown(); AdvancedGraphics.Shutdown(); VegetationShadows.Shutdown(); LampShadows.Shutdown(); ShadowTiles.Shutdown(); Plugin.Restore(); }
}
