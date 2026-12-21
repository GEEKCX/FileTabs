using Microsoft.Win32;
using System.IO;

namespace FileTabs;

/// <summary>
/// Phase 2 takeover: registry redirect so "open folder" verbs launch FileTabs
/// instead of Explorer. Everything is per-user (HKCU\Software\Classes), no
/// admin rights needed.
///
/// Windows resolves folder opening through three classes: Directory for
/// filesystem folders, Drive for drive roots, Folder as the base class. Only
/// Directory and Drive are redirected. Folder is deliberately left alone:
/// "show in folder" (SHOpenFolderAndSelectItems, used by every app's
/// reveal-in-explorer action) resolves the containing folder through the
/// Folder base class, and an external command only receives that folder's
/// path — the selected item never reaches it, so the target was lost. Letting
/// the shell keep that class restores reveal requests (and the Explorer window
/// can still be taken over by ExplorerCaptureService, which can read the
/// selection).
///
/// On Win11 25H2/26200 HKLM\...\Directory\shell and Drive\shell both have
/// (Default) = "none", so HKCR falls through to Folder\shell\open unless HKCU
/// overrides (Default) = "open". Because the redirected command now receives
/// --shell-open and acts as a transient IShellWindows browser, the shell's
/// reveal handshake still reaches us; that is why the default verb override
/// is safe now (the old "bare command line" redirect lost the selection).
///
/// The stock handler is a COM object referenced by a "DelegateExecute" GUID.
///
/// Where that GUID lives matters (verified on this machine): it sits in the
/// verb's *command* subkey, not on the verb key itself —
/// HKCU\Software\Classes\Folder\shell\open\command has DelegateExecute =
/// {11dbb47c-a525-400b-9e80-a54615a090c0} plus a fallback command line. As
/// long as that value is non-empty the shell uses the COM handler and ignores
/// our command line, so we overwrite it with an empty string, which makes the
/// shell fall back to the default value we wrote.
///
/// We do not remove anything: values are overwritten and the original state
/// (including "this key/value did not exist") is saved under
/// HKCU\Software\FileTabs\NativeRedirectBackup. Uninstall restores it exactly.
/// </summary>
public static class NativeRedirect
{
    private const string ProductionClassesRoot = @"Software\Classes";
    private const string ProductionBackupRoot = @"Software\FileTabs\NativeRedirectBackup";

    private static NativeRedirectContext CreateDefault() => new(
        Registry.CurrentUser,
        ProductionClassesRoot,
        ProductionBackupRoot,
        Environment.ProcessPath ?? string.Empty,
        notify: true,
        log: AppStorage.Log,
        displayRoot: "HKCU\\");

    public static bool IsInstalled() => CreateDefault().IsInstalled();

    public static void Install() => CreateDefault().Install();

    public static void Uninstall() => CreateDefault().Uninstall();

    /// <summary>
    /// Restore the Folder base-class verbs older builds hijacked. Runs on
    /// startup so existing installs converge without the user re-tuning the
    /// setting; it is a no-op unless such a patch (with its backup) exists.
    /// </summary>
    public static void RestoreBaseClassRedirect() => CreateDefault().RestoreBaseClassRedirect();

    /// <summary>
    /// Upgrade an old redirect install (bare "&lt;exe&gt; \"%1\"" command,
    /// no --shell-open, no Directory\shell default verb) to the current shape
    /// in one pass. No-op unless a legacy FileTabs redirect is present.
    /// </summary>
    public static void UpgradeIfLegacyInstalled() => CreateDefault().UpgradeIfLegacyInstalled();

    /// <summary>
    /// Dry-run for <see cref="Install"/>. Reads the current state and prints
    /// exactly which keys and values Install would write, without touching a
    /// single write API on HKCU\Software\Classes or the backup root. Pure
    /// read-only: OpenSubKey / GetValue only. Callers printing to stdout
    /// should attach a console first (see Program.EnsureConsole).
    /// </summary>
    public static void PreviewInstall() => CreateDefault().PreviewInstall();

    /// <summary>
    /// Dry-run for <see cref="Uninstall"/>. Reports whether a backup exists
    /// and what each saved slot holds, read-only, so the caller can see what
    /// an uninstall would restore without performing it.
    /// </summary>
    public static void PreviewUninstall() => CreateDefault().PreviewUninstall();
}

/// <summary>
/// Testable core of <see cref="NativeRedirect"/>: every registry access goes
/// through an injectable root key and class/backup path prefix, so unit tests
/// can exercise Install / Uninstall against a sandbox key without ever
/// touching the real HKCU\Software\Classes.
/// </summary>
internal sealed class NativeRedirectContext
{
    /// <summary>Verb suffixes under the class root that receive
    /// "&lt;exe&gt; --shell-open \"%1\"" (folder/drive path argument).</summary>
    private static readonly string[] RedirectVerbRelatives =
    {
        @"Directory\shell\open",
        @"Directory\shell\opennewwindow",
        @"Drive\shell\open",
        @"Drive\shell\opennewwindow",
    };

    /// <summary>
    /// Patched by older installs, restored on Install. See the class comment:
    /// hijacking the Folder base class breaks "show in folder" everywhere.
    /// </summary>
    private static readonly string[] RestoredBaseVerbRelatives =
    {
        @"Folder\shell\open",
        @"Folder\shell\opennewwindow",
    };

    /// <summary>Win+E's OpenNewWindow verb; gets "&lt;exe&gt;" with no argument.</summary>
    private const string WinEVerbRelative =
        @"CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}\shell\OpenNewWindow";

    /// <summary>
    /// Shell keys whose (Default) must be "open" so the shell picks our
    /// redirected open verb instead of falling through to Folder.
    /// </summary>
    private static readonly string[] DefaultVerbShellRelatives =
    {
        @"Directory\shell",
        @"Drive\shell",
    };

    // Shell 的文件夹打开关联是进程内缓存：注册表写完不广播，正在运行的
    // explorer.exe（桌面就是它）会继续用旧的处理程序——表现为"勾了重定向，
    // 桌面双击文件夹还是先弹原生资源管理器窗口，再被接管收成标签"
    // （GitHub issue #2）。SHCNE_ASSOCCHANGED 正是资源管理器自己刷新关联时
    // 用的通知，Install / Uninstall 改完键必须广播一次。
    private const uint ShcneAssocChanged = 0x08000000;
    private const uint ShcnfIdList = 0x0000;

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern void SHChangeNotify(uint wEventId, uint uFlags,
        IntPtr dwItem1, IntPtr dwItem2);

    private readonly RegistryKey _root;
    private readonly string _classesRoot;
    private readonly string _backupRoot;
    private readonly string _exePath;
    private readonly bool _notify;
    private readonly Action<string> _log;
    private readonly string _displayRoot;
    private readonly string[] _redirectVerbs;
    private readonly string[] _restoredBaseVerbs;
    private readonly string _winEVerb;
    private readonly string[] _defaultVerbShells;

    internal NativeRedirectContext(
        RegistryKey root,
        string classesRoot,
        string backupRoot,
        string exePath,
        bool notify,
        Action<string>? log = null,
        string displayRoot = "")
    {
        _root = root;
        _classesRoot = classesRoot.TrimEnd('\\');
        _backupRoot = backupRoot.TrimEnd('\\');
        _exePath = exePath;
        _notify = notify;
        _log = log ?? (_ => { });
        _displayRoot = displayRoot;
        _redirectVerbs = Prefix(RedirectVerbRelatives);
        _restoredBaseVerbs = Prefix(RestoredBaseVerbRelatives);
        _winEVerb = ClassesPath(WinEVerbRelative);
        _defaultVerbShells = Prefix(DefaultVerbShellRelatives);
    }

    private string[] Prefix(string[] relatives)
    {
        var result = new string[relatives.Length];
        for (int i = 0; i < relatives.Length; i++)
        {
            result[i] = ClassesPath(relatives[i]);
        }
        return result;
    }

    private string ClassesPath(string relative) => $@"{_classesRoot}\{relative}";

    internal bool IsInstalled()
    {
        using var command = _root.OpenSubKey(ClassesPath(@"Directory\shell\open\command"));
        if (command?.GetValue(null) as string is not { } cmd ||
            !cmd.Contains("FileTabs.exe", StringComparison.OrdinalIgnoreCase) ||
            !cmd.Contains("--shell-open", StringComparison.Ordinal))
        {
            return false;
        }
        // A non-empty DelegateExecute means the shell still hands off to the
        // Explorer COM handler, so the redirect would not actually work.
        if (command.GetValue("DelegateExecute") is string { Length: > 0 }) return false;
        // ProgrammaticAccessOnly hides "open" from the interactive shell, so
        // desktop double-click falls back to the first visible verb (for
        // example VLC's "Add to playlist") instead of our redirect.
        using var directoryOpen = _root.OpenSubKey(ClassesPath(@"Directory\shell\open"));
        using var driveOpen = _root.OpenSubKey(ClassesPath(@"Drive\shell\open"));
        if (directoryOpen?.GetValue("ProgrammaticAccessOnly") is not null ||
            driveOpen?.GetValue("ProgrammaticAccessOnly") is not null) return false;
        using var shell = _root.OpenSubKey(ClassesPath(@"Directory\shell"));
        return shell?.GetValue(null) as string is { } defaultVerb &&
               string.Equals(defaultVerb, "open", StringComparison.OrdinalIgnoreCase);
    }

    internal void Install()
    {
        if (string.IsNullOrEmpty(_exePath))
        {
            _log("NativeRedirect.Install: ProcessPath unavailable, aborting.");
            return;
        }

        // Older versions also patched the Folder base class. Put those keys
        // back before installing, so an update converges without the user
        // touching the registry.
        foreach (var verb in _restoredBaseVerbs)
        {
            UnpatchVerb(verb);
        }

        foreach (var verb in _redirectVerbs)
        {
            PatchVerb(verb, $"\"{_exePath}\" --shell-open \"%1\"");
        }

        // Win+E has no path argument.
        PatchVerb(_winEVerb, $"\"{_exePath}\"");

        // Override the default verb for Directory and Drive so Explorer does
        // not fall through to Folder's stock open handler on Win11.
        foreach (var shell in _defaultVerbShells)
        {
            SetDefaultOpen(shell);
        }

        if (_notify) NotifyAssociationsChanged();
        _log("NativeRedirect installed.");
    }

    internal void Uninstall()
    {
        bool touched = false;
        foreach (var verb in _redirectVerbs)
        {
            touched |= UnpatchVerb(verb);
        }
        foreach (var verb in _restoredBaseVerbs)
        {
            touched |= UnpatchVerb(verb);
        }
        touched |= UnpatchVerb(_winEVerb);
        foreach (var shell in _defaultVerbShells)
        {
            if (RestoreValue(shell, null))
            {
                touched = true;
                TrimEmptyKeys(shell);
            }
        }
        // 恢复到系统默认同样要广播，否则桌面还按旧关联继续拉起 FileTabs。
        if (touched && _notify) NotifyAssociationsChanged();

        try
        {
            _root.DeleteSubKeyTree(_backupRoot, throwOnMissingSubKey: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            _log($"NativeRedirect: backup cleanup failed: {ex.Message}");
        }
        _log("NativeRedirect uninstalled.");
    }

    internal void RestoreBaseClassRedirect()
    {
        bool touched = false;
        foreach (var verb in _restoredBaseVerbs)
        {
            touched |= UnpatchVerb(verb);
        }
        if (touched)
        {
            if (_notify) NotifyAssociationsChanged();
            _log("NativeRedirect: restored Folder base-class verbs.");
        }
    }

    internal void UpgradeIfLegacyInstalled()
    {
        using var command = _root.OpenSubKey(ClassesPath(@"Directory\shell\open\command"));
        if (command?.GetValue(null) as string is not { } cmd ||
            !cmd.Contains("FileTabs.exe", StringComparison.OrdinalIgnoreCase) ||
            command.GetValue("DelegateExecute") is string { Length: > 0 })
        {
            return;
        }
        if (IsInstalled()) return;
        _log("NativeRedirect: upgrading legacy redirect to --shell-open + default verb.");
        Install();
    }

    internal IReadOnlyList<string> BuildInstallPreviewLines()
    {
        var lines = new List<string>
        {
            "dry-run: FileTabs redirect install preview",
            "no registry writes were performed.",
            string.Empty,
        };
        string exe = _exePath.Length > 0 ? _exePath : "<ProcessPath unavailable>";
        foreach (var verb in _redirectVerbs)
        {
            AppendPlannedWrite(lines, verb, $"\"{exe}\" --shell-open \"%1\"");
            using var key = _root.OpenSubKey(verb);
            if (key?.GetValue("ProgrammaticAccessOnly") is not null)
            {
                lines.Add($"  ProgrammaticAccessOnly                   =>  <removed>");
            }
        }
        AppendPlannedWrite(lines, _winEVerb, $"\"{exe}\"");
        foreach (var shell in _defaultVerbShells)
        {
            lines.Add($"{_displayRoot}{shell}");
            AppendPlannedValue(lines, shell, null, "\"open\"");
            lines.Add(string.Empty);
        }
        lines.Add("dry-run: complete (nothing changed).");
        return lines;
    }

    internal void PreviewInstall()
    {
        foreach (var line in BuildInstallPreviewLines())
        {
            Console.WriteLine(line);
        }
    }

    internal void PreviewUninstall()
    {
        Console.WriteLine("dry-run: FileTabs redirect uninstall preview");
        Console.WriteLine("no registry writes were performed.");
        Console.WriteLine();

        using (var backup = _root.OpenSubKey(_backupRoot))
        {
            if (backup is null)
            {
                Console.WriteLine(
                    $"no backup found under {_displayRoot}{_backupRoot}; " +
                    "uninstall would restore nothing.");
            }
            else
            {
                Console.WriteLine($"backup located at {_displayRoot}{_backupRoot}, " +
                                  $"with the following saved slots:");
                foreach (string slot in backup.GetSubKeyNames())
                {
                    using var slotKey = backup.OpenSubKey(slot);
                    string state = slotKey?.GetValue("state") as string
                        ?? "unknown";
                    string data = slotKey?.GetValue("data")?.ToString() ?? "";
                    Console.WriteLine($"  {slot,-70} state={state}" +
                                      (data.Length == 0 ? "" : $", data={data}"));
                }
            }
        }

        Console.WriteLine("dry-run: complete (nothing changed).");
    }

    private void SetDefaultOpen(string shellKeyPath)
    {
        BackupValue(shellKeyPath, null);
        using var shell = _root.CreateSubKey(shellKeyPath);
        shell.SetValue(null, "open", RegistryValueKind.String);
    }

    /// <summary>Prints one key's current values and what Install would set
    /// them to, for the given verb's command subkey.</summary>
    private void AppendPlannedWrite(List<string> lines, string verbKeyPath, string commandLine)
    {
        string commandKeyPath = $@"{verbKeyPath}\command";
        lines.Add($"{_displayRoot}{commandKeyPath}");
        AppendPlannedValue(lines, commandKeyPath, null, commandLine);
        AppendPlannedValue(lines, commandKeyPath, "DelegateExecute", string.Empty);
        // Install also deletes a stale verb-level DelegateExecute when it is
        // an empty string; show it so the plan is honest about that too.
        using (var verb = _root.OpenSubKey(verbKeyPath))
        {
            if (verb?.GetValue("DelegateExecute") is string { Length: 0 })
            {
                lines.Add(
                    $"  (would delete empty DelegateExecute on {_displayRoot}{verbKeyPath})");
            }
        }
        lines.Add(string.Empty);
    }

    /// <summary>Records one value's current content and what would be written.
    /// Read-only: OpenSubKey without write access.</summary>
    private void AppendPlannedValue(List<string> lines, string keyPath, string? valueName,
        string plannedValue)
    {
        string display = valueName is null ? "(default)" : valueName;
        using var key = _root.OpenSubKey(keyPath);
        object? current = key?.GetValue(valueName);
        string currentText = current switch
        {
            null => "<not present>",
            string s => $"\"{s}\"",
            _ => $"\"{current}\"",
        };
        lines.Add($"  {display,-16} {currentText,-40} =>  {plannedValue}");
    }

    private void NotifyAssociationsChanged()
        => SHChangeNotify(ShcneAssocChanged, ShcnfIdList, IntPtr.Zero, IntPtr.Zero);

    private void PatchVerb(string verbKeyPath, string commandLine)
    {
        string commandKeyPath = $@"{verbKeyPath}\command";
        BackupValue(commandKeyPath, null);
        BackupValue(commandKeyPath, "DelegateExecute");
        // Slot written by the first iteration of this feature, which put the
        // value on the verb key where the shell never reads it.
        BackupValue(verbKeyPath, "DelegateExecute");
        // ProgrammaticAccessOnly makes the shell skip "open" when resolving
        // the interactive default verb: desktop double-click then lands on
        // whatever other verb sorts first (VLC's playlist enqueue on the
        // machine that reported this). Remove it so "open" stays the default.
        BackupValue(verbKeyPath, "ProgrammaticAccessOnly");

        using var command = _root.CreateSubKey(commandKeyPath);
        command.SetValue(null, commandLine, RegistryValueKind.String);
        // An empty DelegateExecute disables the COM handler; without it the
        // shell ignores our command line and keeps launching Explorer.
        command.SetValue("DelegateExecute", string.Empty, RegistryValueKind.String);

        // Drop the useless verb-level leftover so installs converge on the
        // shape Uninstall restores from.
        using var verb = _root.OpenSubKey(verbKeyPath, writable: true);
        if (verb?.GetValue("DelegateExecute") is string { Length: 0 })
        {
            verb.DeleteValue("DelegateExecute", throwOnMissingValue: false);
        }
        verb?.DeleteValue("ProgrammaticAccessOnly", throwOnMissingValue: false);
    }

    /// <summary>Runs in reverse order of PatchVerb: deepest keys first, so the
    /// verb key can be deleted again once its command subkey is gone.
    /// Returns true when anything was actually backed up and restored.</summary>
    private bool UnpatchVerb(string verbKeyPath)
    {
        bool touched = RestoreValue($@"{verbKeyPath}\command", null);
        touched |= RestoreValue($@"{verbKeyPath}\command", "DelegateExecute");
        touched |= RestoreValue(verbKeyPath, "DelegateExecute");
        touched |= RestoreValue(verbKeyPath, "ProgrammaticAccessOnly");
        // Only trim when we actually had backups, so a spurious uninstall on a
        // clean machine never deletes anything.
        if (touched) TrimEmptyKeys($@"{verbKeyPath}\command");
        return touched;
    }

    /// <summary>
    /// Store the current value, or record that the key/value did not exist,
    /// so Uninstall can restore the exact prior state.
    /// </summary>
    private void BackupValue(string keyPath, string? valueName)
    {
        string slot = SlotName(keyPath, valueName);
        // Already backed up by an earlier Install call - keep the original.
        using (var existing = _root.OpenSubKey($@"{_backupRoot}\{slot}"))
        {
            if (existing is not null) return;
        }
        using var backup = _root.CreateSubKey($@"{_backupRoot}\{slot}");
        using var key = _root.OpenSubKey(keyPath);
        if (key is null)
        {
            backup.SetValue("state", "no-key");
            return;
        }
        var value = key.GetValue(valueName);
        if (value is null)
        {
            backup.SetValue("state", "no-value");
            return;
        }
        backup.SetValue("state", "value");
        backup.SetValue("data", value, key.GetValueKind(valueName!));
    }

    /// <summary>Restores one backed-up value; false when nothing was ever
    /// backed up for it.</summary>
    private bool RestoreValue(string keyPath, string? valueName)
    {
        string slot = SlotName(keyPath, valueName);
        using var backup = _root.OpenSubKey($@"{_backupRoot}\{slot}");
        if (backup is null) return false;
        string state = backup.GetValue("state") as string ?? "no-key";

        // Drop what we wrote first, whatever the prior state was; the "value"
        // branch below puts the original back.
        ClearValue(keyPath, valueName);

        switch (state)
        {
            case "value":
                using (var key = _root.OpenSubKey(keyPath, writable: true))
                {
                    var data = backup.GetValue("data");
                    if (key is null || data is null) return true;
                    RegistryValueKind kind = RegistryValueKind.String;
                    try { kind = backup.GetValueKind("data"); } catch (IOException) { }
                    key.SetValue(valueName, data, kind);
                }
                return true;
            case "no-key":
                // Nothing existed before us; drop the key we may have created
                // (only when empty, to never delete unrelated values).
                TryDeleteEmptyKey(keyPath);
                return true;
        }
        return true;
    }

    /// <summary>Deletes a value, tolerating a missing key or value and the
    /// unnamed (default) value, which cannot be removed on every Windows
    /// version.</summary>
    private void ClearValue(string keyPath, string? valueName)
    {
        using var key = _root.OpenSubKey(keyPath, writable: true);
        if (key is null) return;
        try
        {
            key.DeleteValue(valueName ?? string.Empty, throwOnMissingValue: false);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            _log($"NativeRedirect: clearing {keyPath}\\{valueName ?? "(default)"} failed: {ex.Message}");
        }
    }

    private void TryDeleteEmptyKey(string keyPath)
    {
        _ = TryDeleteEmptyKeyCore(keyPath);
    }

    /// <summary>Returns true when the key is gone (deleted now or never
    /// existed), false when it still exists with content or could not be
    /// deleted.</summary>
    private bool TryDeleteEmptyKeyCore(string keyPath)
    {
        try
        {
            using var key = _root.OpenSubKey(keyPath);
            if (key is null) return true;
            bool empty = key.SubKeyCount == 0 && key.ValueCount == 0;
            key.Close();
            if (empty)
            {
                _root.DeleteSubKey(keyPath, throwOnMissingSubKey: false);
                return true;
            }
            return false;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            _log($"NativeRedirect: delete {keyPath} failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Walks up from the patched key and removes the empty keys we created on
    /// the way (command, verb, shell, CLSID instance), so an uninstall leaves
    /// the class tree exactly as it was. Never removes the class root itself
    /// (Directory, Drive, Folder, CLSID).
    /// </summary>
    private void TrimEmptyKeys(string keyPath)
    {
        string root = _classesRoot + "\\";
        if (!keyPath.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return;
        string[] segments = keyPath[root.Length..].Split('\\');
        for (int count = segments.Length; count > 1; count--)
        {
            if (!TryDeleteEmptyKeyCore(root + string.Join('\\', segments, 0, count))) return;
        }
    }

    private string SlotName(string keyPath, string? valueName)
        => keyPath.Replace('\\', '_') + (valueName is null ? "_default" : $"_{valueName}");
}
