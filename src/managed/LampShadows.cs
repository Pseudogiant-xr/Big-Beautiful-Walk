using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using BepInEx;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace BigWalkDLSS;

// Lamp shadows that follow the time of day. URP has one shadow distance for the sun and every lamp, so
// a long sun range also makes every lamp inside it draw a shadow map, vegetation included. By day the
// lamps are held at the game's own highest-preset range; after sunset the range grows to the night
// range. Each lamp's Light.shadows is switched off beyond the range and its shadowStrength fades over
// a band past it. The game's own writes to those values are followed, never fought, and every value
// changed here is put back when the feature stops.
internal static class LampShadows
{
    private sealed class Lamp
    {
        internal Light Light = null!;
        internal Transform Transform = null!;
        internal int Id;
        internal LightShadows Original, Written;
        internal float OriginalStrength, WrittenStrength;
        internal float Factor = 1, Target = 1, Distance;
        internal bool Allowed = true, InFading, Released;
        internal int Adopted;
        internal double AdoptedSince;
    }
    // A full light search costs a few milliseconds in this world (about 3,300 lights), so it runs rarely
    // and is spread over frames. Quality changes and lamps disappearing ask for an earlier one. A sweep
    // pass over the tracked lamps starts every SweepInterval and is also spread over frames.
    private const double SweepInterval = .25, ScanInterval = 30;
    private const int ScanBatch = 300, SweepBatch = 200, IgnoreRefreshScans = 10;
    private const float RampSeconds = 1.5f;
    private const int EnablesPerSweep = 4;
    private const int ContestedLimit = 8;
    private static readonly Dictionary<int, Lamp> Lamps = new();
    private static readonly List<Lamp> Fading = new();
    private static readonly HashSet<int> Contested = new();
    // Lights seen to be no shadow-casting lamp. They are re-examined after a game quality change and every
    // IgnoreRefreshScans scans, in case the game gives them a shadow later.
    private static readonly HashSet<int> Ignored = new();
    private static readonly List<Lamp> Waking = new();
    private static readonly List<Lamp> Pass = new();
    private static readonly List<int> Dead = new();
    private static int _passIndex = -1;
    private static float _passFloor, _passNight;
    private static int _passLitCasting, _passLitHeld, _passUnlit;
    internal static Func<bool> Enabled = () => false;
    internal static Func<float> Floor = () => float.NaN;
    internal static Func<float> MainDistance = () => float.NaN;
    internal static Func<float> NightRange = () => float.NaN;
    internal static Func<float> NightAngle = () => -4f;
    private static Harmony? _harmony;
    private static double _nextSweep, _nextScan, _nextReport, _nextChange;
    private static int _hookDepth;
    private static bool _active, _fileLogFailed;
    private static float _range = float.NaN;
    private static double _altitude = double.NaN;
    private static long _external, _gameRewrites, _sweeps, _scanTicks, _sweepTicks, _scanFrameMax, _sweepFrameMax;
    private static Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<UnityEngine.Object>? _scanItems;
    private static int _scanIndex, _scanAdded, _scanFrames, _scanCount;
    private static long _scanBegin, _scanTotal, _scanMax, _windowSweepMax;
    private static bool _rescan;
    private static string _lastState = "";
    internal static string Status { get; private set; } = "Waiting for the world.";
    internal static float CurrentRange => _range;
    // Night range and angle as the last sweep used them, after clamping; NaN before the first sweep.
    internal static float CurrentNight { get; private set; } = float.NaN;
    internal static float CurrentAngle { get; private set; } = float.NaN;
    internal static bool Active => _active;

    internal static void Initialize()
    {
        try
        {
            _harmony = new Harmony("local.bigwalk.lamp-shadows");
            // The game's own light-quality writers. Put back the lamp's own values before they run and
            // re-capture what they leave, so a quality change or a lamp's own refresh becomes the new baseline.
            _harmony.Patch(AccessTools.Method(typeof(HouseLight), nameof(HouseLight.ApplyQualityData), new[] { typeof(int), typeof(LightQualityData) }),
                prefix: new HarmonyMethod(typeof(LampShadows), nameof(BeforeLightQuality)), postfix: new HarmonyMethod(typeof(LampShadows), nameof(AfterLightQuality)));
            _harmony.Patch(AccessTools.Method(typeof(HouseLight), nameof(HouseLight.ApplyQualityData), Type.EmptyTypes),
                prefix: new HarmonyMethod(typeof(LampShadows), nameof(BeforeLightQuality)), postfix: new HarmonyMethod(typeof(LampShadows), nameof(AfterLightQuality)));
            _harmony.Patch(AccessTools.Method(typeof(HouseLightManager), nameof(HouseLightManager.ApplyQualityEffects)),
                prefix: new HarmonyMethod(typeof(LampShadows), nameof(BeforeManagerQuality)), postfix: new HarmonyMethod(typeof(LampShadows), nameof(AfterManagerQuality)));
        }
        catch (Exception error)
        {
            // Without the hooks a quality change is still followed by the sweep's own change detection.
            Log("game light-quality hooks unavailable; relying on change detection: " + error.Message);
        }
    }

    // Best-effort, as for the other subsystem logs.
    private static void Log(string message)
    {
        Plugin.Instance.Log.LogInfo("Lamp shadows: " + message);
        if (_fileLogFailed) return;
        try
        {
            File.AppendAllText(Path.Combine(Paths.BepInExRootPath, "BigWalkDLSS", "lamp-shadows.log"),
                DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + message + Environment.NewLine);
        }
        catch (Exception error)
        {
            _fileLogFailed = true;
            Plugin.Instance.Log.LogWarning("Lamp shadows: lamp-shadows.log is not writable; using the BepInEx log only. " + error.Message);
        }
    }

    // Enviro drives one directional light that follows the moon at night, so RenderSettings.sun cannot
    // tell night from day. Read the sun's own object instead; unknown holds lamps at the floor.
    internal static double SunAltitude()
    {
        try
        {
            var manager = Enviro.EnviroManager.instance;
            var sun = manager != null && manager.Objects != null ? manager.Objects.sun : null;
            if (sun == null) return double.NaN;
            Vector3 forward = sun.transform.forward;
            return Math.Asin(Math.Clamp(-forward.y, -1, 1)) * 180 / Math.PI;
        }
        catch { return double.NaN; }
    }

    internal static void Tick()
    {
        // The game's quality hooks never span frames; a throwing original must not leave them latched.
        _hookDepth = 0;
        double now = Time.realtimeSinceStartupAsDouble;
        float floor = Floor(), main = MainDistance();
        bool wanted = Plugin.Compatible && Enabled() && float.IsFinite(floor) && floor > 0 && float.IsFinite(main) && main > floor + .5f;
        if (!wanted)
        {
            if (_active || Lamps.Count > 0) Release(Enabled() ? "the main shadow distance does not exceed the floor" : "turned off");
            Status = !Enabled() ? "Off: lamps follow the main shadow distance." : !float.IsFinite(floor) ? "Waiting for the world." :
                $"Inactive: the main shadow distance is at or below {floor:0} m.";
            return;
        }
        if (!_active) { _active = true; _nextScan = _nextSweep = 0; Log($"started: floor={floor:0.#} m, main distance={main:0.#} m"); }
        // The upscaler's camera when it runs, otherwise the gameplay camera Home settled on.
        var camera = Plugin.RenderingCamera != null ? Plugin.RenderingCamera : AdvancedGraphics.GameCamera != null ? AdvancedGraphics.GameCamera : Camera.main;
        if (_scanItems != null) ContinueScan();
        else if (camera != null && (now >= _nextScan || _rescan)) { _nextScan = now + ScanInterval; _rescan = false; BeginScan(); }
        if (camera != null && (_passIndex >= 0 || now >= _nextSweep))
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            if (_passIndex < 0) { _nextSweep = now + SweepInterval; BeginSweep(floor, main); }
            ContinueSweep(camera.transform.position, now);
            long ticks = started.ElapsedTicks;
            _sweepTicks += ticks;
            if (_sweeps > 4) { _sweepFrameMax = Math.Max(_sweepFrameMax, ticks); _windowSweepMax = Math.Max(_windowSweepMax, ticks); }
        }
        float delta = Time.unscaledDeltaTime;
        for (int i = Fading.Count - 1; i >= 0; i--)
        {
            var lamp = Fading[i];
            var light = lamp.Light;
            if (lamp.Released || light == null) { lamp.InFading = false; Fading.RemoveAt(i); continue; }
            // Follow a game write made since the last frame before writing the next fade step.
            var shadows = light.shadows;
            float strength = light.shadowStrength;
            if (Observe(lamp, shadows, strength, now)) { lamp.InFading = false; Fading.RemoveAt(i); continue; }
            lamp.Factor = ShadowBudget.Step(lamp.Factor, lamp.Allowed ? lamp.Target : 0, delta, RampSeconds);
            Apply(lamp, shadows, strength);
            if (lamp.Factor == (lamp.Allowed ? lamp.Target : 0)) { lamp.InFading = false; Fading.RemoveAt(i); }
        }
    }

    private static void BeginScan()
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        if (++_scanCount % IgnoreRefreshScans == 0) Ignored.Clear();
        _scanItems = UnityEngine.Object.FindObjectsByType(Il2CppType.Of<Light>(), FindObjectsInactive.Include, FindObjectsSortMode.None);
        _scanIndex = _scanAdded = 0;
        _scanFrames = 1;
        _scanBegin = _scanTotal = _scanMax = started.ElapsedTicks;
        _scanTicks += started.ElapsedTicks;
    }

    private static void ContinueScan()
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        var items = _scanItems!;
        int end = Math.Min(items.Length, _scanIndex + ScanBatch);
        for (; _scanIndex < end; _scanIndex++)
        {
            var item = items[_scanIndex];
            if (item == null) continue;
            int id = item.GetInstanceID();
            if (Lamps.ContainsKey(id) || Contested.Contains(id) || Ignored.Contains(id)) continue;
            // The search was filtered by type, so a plain wrapper is enough.
            var light = new Light(item.Pointer);
            var type = light.type;
            if ((type != LightType.Point && type != LightType.Spot) || light.shadows == LightShadows.None) { Ignored.Add(id); continue; }
            var lamp = new Lamp { Light = light, Transform = light.transform, Id = id };
            Capture(lamp);
            Lamps.Add(id, lamp);
            _scanAdded++;
        }
        long ticks = started.ElapsedTicks;
        _scanTicks += ticks; _scanTotal += ticks; _scanFrames++;
        _scanMax = Math.Max(_scanMax, ticks);
        // The first scan includes one-off costs (method compilation, wrapper types), so it does not count.
        if (_scanCount > 1) _scanFrameMax = Math.Max(_scanFrameMax, Math.Max(_scanBegin, _scanMax));
        if (_scanIndex < items.Length) return;
        if (_scanAdded > 0 || Plugin.Diagnostics.Value)
            Log($"scan {_scanCount}: tracking {Lamps.Count} shadow-casting lamps (+{_scanAdded}) of {items.Length} lights; " +
                $"search {Ms(_scanBegin):0.00} ms, total {Ms(_scanTotal):0.00} ms over {_scanFrames} frames, largest frame {Ms(Math.Max(_scanBegin, _scanMax)):0.00} ms");
        _scanItems = null;
    }

    private static double Ms(long ticks) => ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    private static void Capture(Lamp lamp)
    {
        lamp.Original = lamp.Written = lamp.Light.shadows;
        lamp.OriginalStrength = lamp.WrittenStrength = lamp.Light.shadowStrength;
    }

    private static void BeginSweep(float floor, float main)
    {
        _sweeps++;
        _altitude = SunAltitude();
        float night = NightRange();
        _passFloor = floor;
        _passNight = night = Mathf.Clamp(float.IsFinite(night) ? night : main, floor, main);
        float angle = NightAngle();
        CurrentNight = night;
        CurrentAngle = float.IsFinite(angle) ? Mathf.Clamp(angle, -30f, -.5f) : -4f;
        _range = ShadowBudget.LampRange(_altitude, floor, night, angle);
        _passLitCasting = _passLitHeld = _passUnlit = 0;
        Waking.Clear(); Dead.Clear(); Pass.Clear();
        Pass.AddRange(Lamps.Values);
        _passIndex = 0;
    }

    private static void ContinueSweep(Vector3 eye, double now)
    {
        int end = Math.Min(Pass.Count, _passIndex + SweepBatch);
        for (; _passIndex < end; _passIndex++)
        {
            var lamp = Pass[_passIndex];
            var light = lamp.Light;
            if (lamp.Released || light == null) { Dead.Add(lamp.Id); continue; }
            var shadows = light.shadows;
            float strength = light.shadowStrength;
            if (Observe(lamp, shadows, strength, now)) { Dead.Add(lamp.Id); continue; }
            lamp.Distance = Vector3.Distance(lamp.Transform.position, eye);
            lamp.Target = lamp.Original == LightShadows.None ? 0 : ShadowBudget.LampTarget(lamp.Distance, _range);
            bool lit = light.isActiveAndEnabled;
            // A lit lamp whose shadow is off waits for a turn to come back on, nearest first. A lamp the game
            // has switched off draws nothing; when the game switches it on, its shadow arrives with its light.
            if (lamp.Factor <= 0 && lamp.Target > 0 && lit) { lamp.Allowed = false; Waking.Add(lamp); }
            else lamp.Allowed = true;
            Queue(lamp, shadows, strength);
            // Lamps whose own shadow is off are the game's choice and are counted in neither group.
            if (!lit) _passUnlit++;
            else if (lamp.Original == LightShadows.None) { }
            else if (lamp.Target > 0) _passLitCasting++;
            else _passLitHeld++;
        }
        if (_passIndex < Pass.Count) return;
        _passIndex = -1;
        Pass.Clear();
        foreach (int id in Dead) { if (Lamps.Remove(id, out var gone) && gone.InFading) { gone.InFading = false; Fading.Remove(gone); } }
        if (Dead.Count > 0) _rescan = true;
        if (Waking.Count > 0)
        {
            Waking.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            for (int i = 0; i < Waking.Count && i < EnablesPerSweep; i++)
            {
                var lamp = Waking[i];
                if (lamp.Released || lamp.Light == null) continue;
                lamp.Allowed = true;
                Queue(lamp, lamp.Light.shadows, lamp.Light.shadowStrength);
            }
        }
        Report(now, _passFloor, _passNight);
    }

    // shadows and strength are the light's current values, already read by the caller.
    private static void Queue(Lamp lamp, LightShadows shadows, float strength)
    {
        float wanted = lamp.Allowed ? lamp.Target : 0;
        if (lamp.Factor != wanted) { if (!lamp.InFading) { lamp.InFading = true; Fading.Add(lamp); } }
        else Apply(lamp, shadows, strength);
    }

    // A value that differs from the last one written here was written by the game: adopt it as the
    // lamp's own value. A lamp the game keeps rewriting is released rather than fought.
    // Returns true when the lamp has just been released; the caller stops touching it.
    private static bool Observe(Lamp lamp, LightShadows currentShadows, float currentStrength, double now)
    {
        bool shadows = currentShadows != lamp.Written, strength = Mathf.Abs(currentStrength - lamp.WrittenStrength) > 1e-4f;
        if (!shadows && !strength) return false;
        _external++;
        if (shadows) lamp.Original = currentShadows;
        if (strength) lamp.OriginalStrength = currentStrength;
        lamp.Written = currentShadows; lamp.WrittenStrength = currentStrength;
        if (now - lamp.AdoptedSince > 60) { lamp.AdoptedSince = now; lamp.Adopted = 0; }
        if (++lamp.Adopted >= ContestedLimit)
        {
            // Put back whichever value the game did not just rewrite, then leave the lamp alone from now on.
            var light = lamp.Light;
            if (currentShadows != lamp.Original) light.shadows = lamp.Original;
            if (Mathf.Abs(currentStrength - lamp.OriginalStrength) > 1e-4f) light.shadowStrength = lamp.OriginalStrength;
            lamp.Released = true;
            Contested.Add(lamp.Id);
            Log($"released lamp {lamp.Light.name}: the game rewrote its shadow settings {lamp.Adopted} times in a minute");
            return true;
        }
        if (_external <= 20) Log($"followed a game write on {lamp.Light.name}: shadows={currentShadows}, strength={currentStrength:0.###}");
        return false;
    }

    // currentShadows and currentStrength are the light's values as last read; only changed values are written.
    private static void Apply(Lamp lamp, LightShadows currentShadows, float currentStrength)
    {
        var light = lamp.Light;
        var shadows = lamp.Factor > 0 ? lamp.Original : LightShadows.None;
        float strength = lamp.Factor > 0 ? lamp.OriginalStrength * lamp.Factor : lamp.OriginalStrength;
        if (currentShadows != shadows) { light.shadows = shadows; currentShadows = light.shadows; }
        if (Mathf.Abs(currentStrength - strength) > 1e-5f) { light.shadowStrength = strength; currentStrength = light.shadowStrength; }
        lamp.Written = currentShadows; lamp.WrittenStrength = currentStrength;
    }

    private static void Restore(Lamp lamp)
    {
        var light = lamp.Light;
        // A released lamp already holds the game's own values and is no longer written here.
        if (lamp.Released || light == null) return;
        if (light.shadows == lamp.Written && light.shadows != lamp.Original) light.shadows = lamp.Original;
        if (Mathf.Abs(light.shadowStrength - lamp.WrittenStrength) <= 1e-4f && light.shadowStrength != lamp.OriginalStrength)
            light.shadowStrength = lamp.OriginalStrength;
        lamp.Written = light.shadows; lamp.WrittenStrength = light.shadowStrength;
    }

    private static void Report(double now, float floor, float night)
    {
        int casting = _passLitCasting, held = _passLitHeld, unlit = _passUnlit;
        Status = $"Range {_range:0} m (sun {(double.IsFinite(_altitude) ? _altitude.ToString("0.#", CultureInfo.InvariantCulture) + "°" : "unknown")}): {casting} lit lamps in range, {held} held off, {unlit} unlit.";
        string state = $"range={_range:0} floor={floor:0.#} night={night:0} lit-in-range={casting} lit-held-off={held} unlit={unlit} tracked={Lamps.Count}";
        // Changes are logged at most every 5 s; Diagnostics adds a heartbeat with the sky sources every 60 s.
        bool periodic = Plugin.Diagnostics.Value && now >= _nextReport;
        if (!periodic && (state == _lastState || now < _nextChange)) return;
        _lastState = state; _nextChange = now + 5;
        if (periodic) _nextReport = now + 60;
        Log($"{state} sun={_altitude:0.##}° game-writes={_external} quality-hooks={_gameRewrites} sweeps={_sweeps} sweep-ms-per-pass={(_sweeps > 0 ? Ms(_sweepTicks) / _sweeps : 0):0.00} sweep-frame-ms-max={Ms(_sweepFrameMax):0.00} (window {Ms(_windowSweepMax):0.00}) scans={_scanCount} scan-ms-total={Ms(_scanTicks):0.0} scan-frame-ms-max={Ms(_scanFrameMax):0.00}" +
            (Plugin.Diagnostics.Value ? " " + SkyReport() : ""));
        _windowSweepMax = 0;
    }

    // Diagnostic only: every sky source, so the sun-versus-moon choice can be checked in the log.
    private static string SkyReport()
    {
        try
        {
            var manager = Enviro.EnviroManager.instance;
            var objects = manager != null ? manager.Objects : null;
            var main = RenderSettings.sun;
            string Altitude(Transform? t) => t == null ? "-" : (Math.Asin(Math.Clamp(-t.forward.y, -1, 1)) * 180 / Math.PI).ToString("0.##", CultureInfo.InvariantCulture);
            return $"render-sun={Altitude(main != null ? main.transform : null)} render-sun-shadows={(main != null ? main.shadows.ToString() : "-")} " +
                $"enviro-sun={Altitude(objects?.sun?.transform)} enviro-moon={Altitude(objects?.moon?.transform)} " +
                $"enviro-light={Altitude(objects?.directionalLight?.transform)} same-light={(objects?.directionalLight != null && main != null && objects.directionalLight.Pointer == main.Pointer)} " +
                $"extra-light={(objects?.additionalDirectionalLight != null ? objects.additionalDirectionalLight.isActiveAndEnabled + "/" + objects.additionalDirectionalLight.shadows : "-")} " +
                $"night={manager?.isNight} solar={manager?.solarTime:0.###} sunX={manager?.sunRotationX:0.##}";
        }
        catch (Exception error) { return "sky=" + error.GetType().Name; }
    }

    private static void BeforeLightQuality(HouseLight __instance)
    {
        if (_hookDepth++ > 0 || Lamps.Count == 0) return;
        try
        {
            var light = __instance.lightComponent;
            if (light != null && Lamps.TryGetValue(light.GetInstanceID(), out var lamp)) Restore(lamp);
        }
        catch (Exception error) { Log("light-quality prefix failed: " + error.Message); }
    }

    private static void AfterLightQuality(HouseLight __instance)
    {
        if (--_hookDepth > 0 || !_active) return;
        try
        {
            var light = __instance.lightComponent;
            if (light == null) return;
            int id = light.GetInstanceID();
            if (Lamps.TryGetValue(id, out var lamp)) { Recapture(lamp); return; }
            // A light the scan skipped may have just been given a shadow: track it now.
            Ignored.Remove(id);
            if (Contested.Contains(id)) return;
            var type = light.type;
            if ((type != LightType.Point && type != LightType.Spot) || light.shadows == LightShadows.None) return;
            lamp = new Lamp { Light = light, Transform = light.transform, Id = id };
            Capture(lamp);
            Lamps.Add(id, lamp);
        }
        catch (Exception error) { Log("light-quality postfix failed: " + error.Message); }
    }

    private static void BeforeManagerQuality()
    {
        if (_hookDepth++ > 0 || Lamps.Count == 0) return;
        try { foreach (var lamp in Lamps.Values) Restore(lamp); }
        catch (Exception error) { Log("quality prefix failed: " + error.Message); }
    }

    private static void AfterManagerQuality(int __0)
    {
        if (--_hookDepth > 0) return;
        // Shadows may have been switched on for lights the scan skipped.
        Ignored.Clear();
        _rescan = true;
        if (Lamps.Count == 0) { Log($"game light quality {__0} applied"); return; }
        try
        {
            int changed = 0;
            foreach (var lamp in Lamps.Values) if (lamp.Light != null && Recapture(lamp)) changed++;
            Log($"game light quality {__0} applied; {changed} of {Lamps.Count} lamps changed their own shadow values");
        }
        catch (Exception error) { Log("quality postfix failed: " + error.Message); }
    }

    // Takes what the game left as the lamp's own values, then re-applies the range on top.
    private static bool Recapture(Lamp lamp)
    {
        var light = lamp.Light;
        if (lamp.Released || light == null) return false;
        bool changed = light.shadows != lamp.Original || Mathf.Abs(light.shadowStrength - lamp.OriginalStrength) > 1e-4f;
        if (changed) _gameRewrites++;
        Capture(lamp);
        if (_active) Apply(lamp, lamp.Original, lamp.OriginalStrength);
        return changed;
    }

    private static void Release(string reason)
    {
        int restored = 0;
        foreach (var lamp in Lamps.Values)
        {
            try
            {
                if (lamp.Released || lamp.Light == null) continue;
                bool differs = lamp.Light.shadows != lamp.Original || Mathf.Abs(lamp.Light.shadowStrength - lamp.OriginalStrength) > 1e-4f;
                Restore(lamp);
                if (differs) restored++;
            }
            catch (Exception error) { Log("restore failed: " + error.Message); }
        }
        Log($"stopped ({reason}); restored {restored} of {Lamps.Count} lamps to their own shadow values");
        Lamps.Clear(); Fading.Clear(); Waking.Clear(); Contested.Clear(); Pass.Clear(); Dead.Clear(); Ignored.Clear();
        _scanItems = null; _rescan = false; _passIndex = -1;
        _active = false; _range = CurrentNight = CurrentAngle = float.NaN; _lastState = "";
    }

    internal static void Shutdown()
    {
        if (_active || Lamps.Count > 0) Release("shutdown");
        try { _harmony?.UnpatchSelf(); }
        catch (Exception error) { Plugin.Instance.Log.LogWarning("Lamp shadows could not unpatch: " + error.GetType().Name); }
        finally { _harmony = null; }
    }

    // Disable path for the fault guard: put every lamp back but keep the hooks harmless.
    internal static void Stop()
    {
        if (_active || Lamps.Count > 0) Release("disabled after repeated failures");
        Status = "Stopped after repeated errors; lamps use the main shadow distance until restart.";
    }
}
