using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;

namespace BigWalkDLSS;

internal static class BridgeSettings
{
    private const string OptiScalerHash = "90B813108F8AEA5A0A9335C6B0CD6A8927BDCE438D512C07435F2071209045E9";
    internal static readonly string[] BackendNames = { "DLSS", "FSR 3.1", "XeSS", "FSR 4" };
    private static readonly string[] BackendValues = { "dlss_12", "fsr31", "xess_12", "ffx_12" };
    private static string _gameRoot = "", _iniPath = "", _backupRoot = "", _backupDirectory = "";
    private static IniSettings? _ini;
    internal static bool Recognized { get; private set; }
    // Rendering GPU vendor, set by Plugin before Initialize. AMD and Intel GPUs run every upscaler through OptiScaler.
    internal static int GpuVendorId { get; set; } = 0x10de;
    internal static bool NvidiaGpu => GpuVendorId == 0x10de;
    // ForceBridgeNative on an NVIDIA GPU: behave as AMD/Intel this session, but leave the saved settings alone.
    internal static bool SimulatedVendor { get; set; }
    internal static bool PresetOverride { get; private set; }
    internal static int RunningBackend { get; private set; }
    internal static int NextLaunchBackend { get; private set; }
    internal static string RunningBackendValue { get; private set; } = "";
    internal static string NextLaunchBackendValue => ReadOption("Upscalers", "Dx11Upscaler") ?? "auto";
    internal static string Message { get; private set; } = "Graphics settings are loading.";

    internal static void Initialize()
    {
        _gameRoot = Paths.GameRootPath;
        _iniPath = Path.Combine(_gameRoot, "OptiScaler.ini");
        // Links are rejected below these roots only; a library behind a junction is supported.
        // In the standard layout BepInEx is inside the game folder, so backups are checked from the
        // game root down, as Setup does. A loader a mod manager placed elsewhere is checked below
        // its own BigWalkDLSS folder.
        string bepInEx = Path.GetFullPath(Paths.BepInExRootPath);
        _backupDirectory = Path.Combine(bepInEx, "BigWalkDLSS", "config-backups");
        _backupRoot = bepInEx.StartsWith(Path.GetFullPath(_gameRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? _gameRoot : Path.Combine(bepInEx, "BigWalkDLSS");
        Reload();
        RunningBackend = NextLaunchBackend;
        RunningBackendValue = NextLaunchBackendValue;
        PresetOverride = string.Equals(_ini?.Get("DLSS", "RenderPresetOverride"), "true", StringComparison.OrdinalIgnoreCase);
        // Capture what this launch runs before correcting the next launch, so Home shows the restart.
        FeatureSettings.Initialize();
        if (!NvidiaGpu) PrepareForOtherVendor();
    }

    // DLSS cannot run on AMD or Intel GPUs; OptiScaler then substitutes its own default this
    // session. GPU spoofing would also hide the real vendor from Unity, and a saved NVIDIA Frame
    // Generation or Neural Rendering request can stop the game there. Correct all of them for the next launch.
    private static void PrepareForOtherVendor()
    {
        if (RunningBackend == 0) RunningBackend = -1;
        if (!Recognized || _ini == null) return;
        if (SimulatedVendor) { Message = "Testing the AMD/Intel path: OptiScaler.ini is left unchanged."; return; }
        bool dlss = NextLaunchBackend == 0;
        bool spoofing = !string.Equals(ReadOption("Spoofing", "Dxgi"), "false", StringComparison.OrdinalIgnoreCase);
        bool nvidiaFrameGen = IsTrue(ReadOption("FrameGen", "Enabled")) &&
            string.Equals(ReadOption("FrameGen", "FGOutput"), "DLSSG", StringComparison.OrdinalIgnoreCase);
        bool neural = IsTrue(ReadOption("DlssNr", "Enabled"));
        if (!dlss && !spoofing && !nvidiaFrameGen && !neural) return;
        var changes = new List<(string Section, string Key, string Value)>();
        if (dlss) changes.Add(("Upscalers", "Dx11Upscaler", BackendValues[1]));
        if (spoofing) changes.Add(("Spoofing", "Dxgi", "false"));
        if (nvidiaFrameGen) changes.Add(("FrameGen", "Enabled", "false"));
        if (neural) changes.Add(("DlssNr", "Enabled", "false"));
        if (!WriteOptions(changes.ToArray()))
        {
            Message = "Settings for this GPU could not be updated. Close Big Walk and run Setup, or change them in Home.";
            return;
        }
        if (dlss) NextLaunchBackend = 1;
        var turnedOff = new List<string>();
        if (nvidiaFrameGen) turnedOff.Add("NVIDIA Frame Generation");
        if (neural) turnedOff.Add("Neural Rendering");
        Message = (dlss ? "DLSS needs an NVIDIA GPU, so FSR 3.1 was selected. " : "") +
            (turnedOff.Count > 0 ? string.Join(" and ", turnedOff) + (turnedOff.Count > 1 ? " were" : " was") + " turned off because they need an NVIDIA GPU. " : "") +
            (spoofing && !dlss && turnedOff.Count == 0 ? "OptiScaler GPU spoofing was turned off for this GPU. " : "") +
            "Restart Big Walk to apply.";
    }

    private static bool IsTrue(string? value) => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    internal static void Reload()
    {
        _ini = null;
        Recognized = false;
        NextLaunchBackend = 0;
        try
        {
            string proxy = Path.Combine(_gameRoot, "version.dll");
            if (!File.Exists(proxy)) { Message = "DLSS is available. Other renderers need optional OptiScaler support."; return; }
            IniSettings.RejectReparsePath(_gameRoot, proxy);
            if (IniSettings.Hash(File.ReadAllBytes(proxy)) != OptiScalerHash)
            { Message = "Renderer switching is unavailable with this installation. See the graphics guide."; NextLaunchBackend = -1; return; }
            Recognized = true;
            if (!File.Exists(_iniPath))
            { Message = "Renderer settings are missing. Repair the optional OptiScaler installation."; NextLaunchBackend = -1; return; }
            ReadSavedSettings();
            Message = "Renderer changes apply after restarting Big Walk.";
        }
        catch (Exception error) when (error is IOException || error is InvalidDataException || error is UnauthorizedAccessException || error is ArgumentException)
        {
            _ini = null;
            NextLaunchBackend = -1;
            Message = "Settings could not be read. Refresh and try again.";
        }
    }

    // Called at most once a second while Home is open. Proxy validation stays at
    // menu opening and writes; refreshing saved requests does not change startup state.
    internal static void RefreshSavedSettings()
    {
        if (!Recognized) return;
        try
        {
            if (ReadSavedSettings())
                Message = "Saved settings reloaded. Restart Big Walk to apply bridge changes.";
        }
        catch (Exception error) when (error is IOException || error is InvalidDataException || error is UnauthorizedAccessException || error is ArgumentException)
        {
            _ini = null;
            NextLaunchBackend = -1;
            Message = "Saved settings could not be read. Choices cannot be saved; refresh and try again.";
        }
    }

    private static bool ReadSavedSettings()
    {
        IniSettings.RejectReparsePath(_gameRoot, _iniPath);
        byte[] bytes = File.ReadAllBytes(_iniPath);
        if (_ini != null && bytes.AsSpan().SequenceEqual(_ini.Original)) return false;
        var next = new IniSettings(bytes);
        string selected = next.Get("Upscalers", "Dx11Upscaler") ?? "auto";
        next.Get("DLSS", "RenderPresetOverride"); // Reject duplicate ownership options before enabling edits.
        _ini = next;
        NextLaunchBackend = Array.FindIndex(BackendValues, value => string.Equals(value, selected, StringComparison.OrdinalIgnoreCase));
        return true;
    }

    internal static string BackendName(int index) => UpscalingPresentation.BackendName(index);

    internal static string UnavailableReason(int index)
    {
        if (index < 0 || index >= BackendValues.Length) return "Renderer unavailable.";
        if (index == 3) return NvidiaGpu
            ? "FSR 4 requires a supported AMD GPU. It is unavailable on NVIDIA GPUs."
            : "FSR 4 requires a supported AMD GPU; support is not available in this alpha.";
        if (index == 0 && !NvidiaGpu) return "DLSS and its model presets need an NVIDIA RTX GPU.";
        if (index == 0 && !Recognized && NextLaunchBackend == 0) return "";
        if (!Recognized || _ini == null) return "Additional renderers need optional OptiScaler support. See the graphics guide.";
        if (index == 2)
        {
            string library = Path.Combine(_gameRoot, "OptiScaler", "libxess.dll");
            if (!File.Exists(library)) return "XeSS needs its Intel runtime. See the graphics guide to install it.";
            try { IniSettings.RejectReparsePath(_gameRoot, library); }
            catch (IOException) { return "XeSS is unavailable with this installation. See the graphics guide."; }
        }
        return "";
    }

    internal static bool SelectBackend(int index)
    {
        string unavailable = UnavailableReason(index);
        if (unavailable.Length > 0) { Message = unavailable; return false; }
        if (!Recognized) return index == 0;
        if (!Write("Upscalers", "Dx11Upscaler", BackendValues[index])) return false;
        NextLaunchBackend = index;
        Message = index == RunningBackend ? "Settings saved." : "Settings saved. Restart to use " + BackendName(index) + ".";
        return true;
    }

    internal static bool UseHomePresets()
    {
        if (!Recognized || _ini == null) return false;
        if (!Write("DLSS", "RenderPresetOverride", "false")) return false;
        // The bridge already loaded its settings. Its startup override still owns this session.
        Message = "Settings saved. Restart to use Home model presets.";
        return true;
    }

    internal static string? ReadOption(string section, string key)
    {
        try { return _ini?.Get(section, key); }
        catch (InvalidDataException) { return null; }
    }

    internal static bool HasRuntimeFile(string relativePath)
    {
        try
        {
            string path = Path.GetFullPath(Path.Combine(_gameRoot, relativePath));
            if (!path.StartsWith(Path.GetFullPath(_gameRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
            IniSettings.RejectReparsePath(_gameRoot, path);
            return File.Exists(path);
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException) { return false; }
    }

    private static bool Write(string section, string key, string value) => WriteOptions((section, key, value));

    internal static bool WriteOptions(params (string Section, string Key, string Value)[] changes)
    {
        if (_ini == null) { Message = "Choice was not saved. Refresh saved settings and try again."; return false; }
        try
        {
            string proxy = Path.Combine(_gameRoot, "version.dll");
            IniSettings.RejectReparsePath(_gameRoot, proxy);
            if (!File.Exists(proxy) || IniSettings.Hash(File.ReadAllBytes(proxy)) != OptiScalerHash)
                throw new IOException("Optional proxy changed.");
            byte[] next = _ini.WithValues(changes);
            IniSettings.SaveAtomic(_gameRoot, _iniPath, _ini.Original, next, _backupRoot, _backupDirectory);
            _ini = new IniSettings(next);
            Message = "Settings saved. Restart Big Walk to apply bridge changes.";
            return true;
        }
        catch (Exception error) when (error is IOException || error is InvalidDataException || error is UnauthorizedAccessException || error is ArgumentException)
        {
            // Do not rebase an already drawn profile over another writer's changes.
            // Reload for the next deliberate choice, retaining the stale-write refusal.
            Reload();
            Message = _ini != null
                ? "Choice was not saved. Saved settings reloaded; review them and choose again."
                : "Choice was not saved. " + Message;
            return false;
        }
    }
}
