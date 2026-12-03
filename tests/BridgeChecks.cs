using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using BigWalkDLSS;

int assertions = 0;
void Check(bool value, string reason) { assertions++; if (!value) throw new Exception(reason); }
void Reject(Action action, string reason)
{
    bool rejected = false;
    try { action(); } catch (Exception error) when (error is IOException || error is InvalidDataException) { rejected = true; }
    Check(rejected, reason);
}
string original = "; untouched header\r\n[Upscalers]\r\n Dx11Upscaler = dlss_12  ; keep this comment\r\nOther=keep\r\n\r\n[DLSS]\r\nRenderPresetOverride=true\r\nRenderPresetForAll=12\r\n[Other]\r\nOpaque=unchanged";
byte[] bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(original)).ToArray();
var ini = new IniSettings(bytes);
Check(ini.Get("upscalers", "DX11UPSCALER") == "dlss_12", "Read must be case-insensitive and omit inline comments");
byte[] changed = ini.WithValue("Upscalers", "Dx11Upscaler", "fsr31");
Check(changed.Take(3).SequenceEqual(Encoding.UTF8.GetPreamble()), "UTF-8 BOM lost");
Check(Encoding.UTF8.GetString(changed, 3, changed.Length - 3) == original.Replace("dlss_12", "fsr31"), "Unrelated INI bytes, whitespace, comments or line endings changed");
var next = new IniSettings(changed);
byte[] ownership = next.WithValue("DLSS", "RenderPresetOverride", "false");
Check(Encoding.UTF8.GetString(ownership, 3, ownership.Length - 3) == original.Replace("dlss_12", "fsr31").Replace("RenderPresetOverride=true", "RenderPresetOverride=false"), "Ownership edit changed other preset options");
Check(new IniSettings(bytes).Original.SequenceEqual(bytes), "Original snapshot changed");
var profile = new IniSettings(bytes).WithValues(("FrameGen", "Enabled", "true"), ("FrameGen", "FGOutput", "XeFG"),
    ("FrameGen", "FGInput", "Upscaler"), ("FrameGen", "FGNvngxReplacement", "None"));
Check(new IniSettings(profile).Get("FrameGen", "Enabled") == "true" && new IniSettings(profile).Get("FrameGen", "FGOutput") == "XeFG", "Provider profile did not stage every option");
Check(Encoding.UTF8.GetString(profile).Contains("Other=keep\r\n"), "Batch changed unrelated values");
Reject(() => new IniSettings(bytes).WithValues(("FrameGen", "Enabled", "true"), ("FRAMEGEN", "ENABLED", "false")), "Conflicting batch accepted");
var ambiguousLater = new IniSettings(Encoding.UTF8.GetBytes("[FrameGen]\nEnabled=false\nFGOutput=DLSSG\nFGOutput=XeFG\n"));
Reject(() => ambiguousLater.WithValues(("FrameGen", "Enabled", "true"), ("FrameGen", "FGOutput", "FSRFG")), "Malformed later option accepted");
Check(ambiguousLater.Get("FrameGen", "Enabled") == "false", "Failed profile mutated original snapshot");
foreach (Encoding encoding in new Encoding[] { new UnicodeEncoding(false, true, true), new UnicodeEncoding(true, true, true) })
{
    byte[] encoded = encoding.GetPreamble().Concat(encoding.GetBytes(original)).ToArray();
    byte[] result = new IniSettings(encoded).WithValue("Upscalers", "Dx11Upscaler", "xess_12");
    Check(result.SequenceEqual(encoding.GetPreamble().Concat(encoding.GetBytes(original.Replace("dlss_12", "xess_12")))), "UTF-16 BOM or content changed");
}
var missing = new IniSettings(Encoding.UTF8.GetBytes("[Upscalers]\nOther=yes\n[Other]\nKeep=1"));
Check(Encoding.UTF8.GetString(missing.WithValue("Upscalers", "Dx11Upscaler", "fsr31")) == "[Upscalers]\nOther=yes\nDx11Upscaler=fsr31\n[Other]\nKeep=1", "Missing key inserted into wrong section or with wrong newline");
Check(Encoding.UTF8.GetString(missing.WithValue("DLSS", "RenderPresetOverride", "false")) == "[Upscalers]\nOther=yes\n[Other]\nKeep=1\n[DLSS]\nRenderPresetOverride=false\n", "Missing section appended incorrectly");
var emptyValue = new IniSettings(Encoding.UTF8.GetBytes("[DLSS]\nRenderPresetOverride= ; preserve\n"));
Check(new IniSettings(emptyValue.WithValue("DLSS", "RenderPresetOverride", "false")).Get("DLSS", "RenderPresetOverride") == "false", "An empty value's comment became part of the replacement value");
foreach (string ambiguous in new[] {
    "[Upscalers]\nDx11Upscaler=dlss_12\nDx11Upscaler=fsr31\n",
    "[Upscalers]\nDx11Upscaler=dlss_12\n[UPSCALERS]\nOther=1\n" })
    Reject(() => new IniSettings(Encoding.UTF8.GetBytes(ambiguous)).WithValue("Upscalers", "Dx11Upscaler", "xess_12"), "Ambiguous target key or section accepted");

string root = Path.Combine(Path.GetTempPath(), "big-walk-bridge-checks-" + Guid.NewGuid().ToString("N"));
var links = new System.Collections.Generic.List<string>();
// A Windows junction, or a symbolic link elsewhere. False only where the platform denies links.
bool Link(string link, string target)
{
    if (OperatingSystem.IsWindows())
    {
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("New-Item -ItemType Junction -Path '" + link.Replace("'", "''") + "' -Target '" + target.Replace("'", "''") + "' -ErrorAction Stop | Out-Null");
        using var process = Process.Start(start) ?? throw new Exception("Could not start junction fixture creator");
        process.WaitForExit();
        Check(process.ExitCode == 0, "Could not create Windows junction fixture");
        links.Add(link);
        return true;
    }
    try { Directory.CreateSymbolicLink(link, target); links.Add(link); return true; }
    catch (UnauthorizedAccessException) { Console.WriteLine("Reparse fixture unavailable: this platform denies symbolic-link creation."); }
    catch (PlatformNotSupportedException) { Console.WriteLine("Reparse fixture unavailable on this platform."); }
    return false;
}
Directory.CreateDirectory(root);
try
{
    string path = Path.Combine(root, "OptiScaler.ini"), backup = Path.Combine(root, "backups");
    File.WriteAllBytes(path, bytes);
    IniSettings.SaveAtomic(root, path, bytes, changed, root, backup);
    Check(File.ReadAllBytes(path).SequenceEqual(changed), "Atomic edit did not replace the intended bytes");
    Check(Directory.GetFiles(backup).Length == 1, "Original was not backed up exactly once");
    Check(File.ReadAllBytes(Directory.GetFiles(backup)[0]).SequenceEqual(bytes), "Original backup differs");
    Reject(() => IniSettings.SaveAtomic(root, path, bytes, ownership, root, backup), "Stale snapshot overwrote external changes");
    Check(File.ReadAllBytes(path).SequenceEqual(changed), "Stale edit changed the file");
    Check(Directory.GetFiles(backup).Length == 1, "Failed stale edit created an extra backup");
    File.WriteAllBytes(path, bytes);
    IniSettings.SaveAtomic(root, path, bytes, ownership, root, backup);
    Check(Directory.GetFiles(backup).Length == 1, "Identical original snapshot backed up more than once");
    string blocker = Path.Combine(root, "not-a-directory");
    File.WriteAllText(blocker, "blocked");
    Reject(() => IniSettings.SaveAtomic(root, path, ownership, changed, root, blocker), "Backup failure did not abort the write");
    Check(File.ReadAllBytes(path).SequenceEqual(ownership), "Backup failure changed the target");
    Check(Directory.GetFiles(root, "*.tmp").Length == 0, "Temporary INI leaked");
    Reject(() => IniSettings.RejectReparsePath(Path.Combine(root, "backups"), path), "A path outside its root was accepted");
    string link = Path.Combine(root, "linked-backups");
    if (Link(link, backup))
    {
        Reject(() => IniSettings.SaveAtomic(root, path, ownership, changed, root, link), "Linked backup directory accepted");
        Check(File.ReadAllBytes(path).SequenceEqual(ownership), "Linked backup refusal changed the target");

        // A Steam library behind a junction, as Setup accepts: links above the game root are the
        // user's choice, while links below the game root or the backup root are still refused.
        string library = Path.Combine(root, "library"), game = Path.Combine(library, "steamapps", "common", "Big Walk");
        Directory.CreateDirectory(game);
        Check(Link(Path.Combine(root, "junctioned-library"), library), "Library junction fixture unavailable");
        string linkedGame = Path.Combine(root, "junctioned-library", "steamapps", "common", "Big Walk");
        string linkedIni = Path.Combine(linkedGame, "OptiScaler.ini"), backupRoot = Path.Combine(linkedGame, "BepInEx", "BigWalkDLSS");
        File.WriteAllBytes(linkedIni, bytes);
        IniSettings.RejectReparsePath(linkedGame, linkedIni);
        IniSettings.SaveAtomic(linkedGame, linkedIni, bytes, changed, backupRoot, Path.Combine(backupRoot, "config-backups"));
        Check(File.ReadAllBytes(Path.Combine(game, "OptiScaler.ini")).SequenceEqual(changed), "Settings behind a junctioned library were not saved");
        Check(Directory.GetFiles(Path.Combine(game, "BepInEx", "BigWalkDLSS", "config-backups")).Length == 1, "Backup behind a junctioned library was not written");
        Check(Link(Path.Combine(root, "junctioned-game"), game), "Game-root junction fixture unavailable");
        IniSettings.RejectReparsePath(Path.Combine(root, "junctioned-game"), Path.Combine(root, "junctioned-game", "OptiScaler.ini"));
        string elsewhere = Path.Combine(root, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        File.WriteAllBytes(Path.Combine(elsewhere, "OptiScaler.ini"), changed);
        Check(Link(Path.Combine(game, "OptiScaler"), elsewhere), "Below-root junction fixture unavailable");
        Reject(() => IniSettings.RejectReparsePath(linkedGame, Path.Combine(linkedGame, "OptiScaler", "libxess.dll")), "Junction below a junctioned game root accepted");
        Reject(() => IniSettings.SaveAtomic(linkedGame, Path.Combine(linkedGame, "OptiScaler", "OptiScaler.ini"), changed, ownership, backupRoot, Path.Combine(backupRoot, "config-backups")),
            "INI behind a junction below the game root was rewritten");
        Check(File.ReadAllBytes(Path.Combine(elsewhere, "OptiScaler.ini")).SequenceEqual(changed), "Below-root junction refusal changed the target");
        Check(Link(Path.Combine(backupRoot, "linked-backups"), backup), "Below-backup-root junction fixture unavailable");
        Reject(() => IniSettings.SaveAtomic(linkedGame, linkedIni, changed, ownership, backupRoot, Path.Combine(backupRoot, "linked-backups")), "Junction below the backup root accepted");
        Check(File.ReadAllBytes(linkedIni).SequenceEqual(changed), "Below-backup-root junction refusal changed the target");
    }
    bool invalid = false;
    try { new IniSettings(new byte[] { 0xff, 0xfd }); } catch (DecoderFallbackException) { invalid = true; }
    Check(invalid, "Invalid encoding was silently rewritten");
}
finally
{
    // Remove links first so cleanup never descends into a link target.
    for (int i = links.Count - 1; i >= 0; i--) if (Directory.Exists(links[i])) Directory.Delete(links[i]);
    Directory.Delete(root, true);
}
Console.WriteLine($"Bridge checks passed: {assertions} assertions covering lossless INI editing, encoding, ambiguity, stale writes, atomic replacement, backups and the linked-path policy.");
