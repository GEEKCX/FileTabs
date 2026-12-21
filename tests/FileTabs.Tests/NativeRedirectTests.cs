using System.IO;
using Microsoft.Win32;

namespace FileTabs.Tests;

public sealed class NativeRedirectTests
{
    private const string ExePath = @"C:\Apps\FileTabs\FileTabs.exe";
    private const string ExpectedCommand = "\"" + ExePath + "\" --shell-open \"%1\"";
    private const string WinEClsidKey =
        @"Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}";

    /// <summary>
    /// Isolated HKCU\Software\FileTabs\Tests_&lt;Guid&gt; subtree. Tests never
    /// touch the real Software\Classes tree.
    /// </summary>
    private sealed class Sandbox : IDisposable
    {
        private const string ParentPath = @"Software\FileTabs";
        private readonly string _path;
        private readonly bool _parentExisted;

        public RegistryKey Root { get; }
        public NativeRedirectContext Context { get; }

        public Sandbox()
        {
            using (var parent = Registry.CurrentUser.OpenSubKey(ParentPath))
            {
                _parentExisted = parent is not null;
            }
            _path = $@"{ParentPath}\Tests_{Guid.NewGuid():N}";
            Root = Registry.CurrentUser.CreateSubKey(_path)
                ?? throw new InvalidOperationException("Could not create test registry sandbox.");
            Context = new NativeRedirectContext(
                Root, "Classes", "Backup", ExePath, notify: false, log: _ => { });
        }

        public RegistryKey? Open(string relative) => Root.OpenSubKey(relative);

        public string? GetValue(string relativeKey, string? name)
        {
            using var key = Root.OpenSubKey(relativeKey);
            return key?.GetValue(name) as string;
        }

        public void SeedDefault(string relativeKey, string value)
        {
            using var key = Root.CreateSubKey(relativeKey);
            key.SetValue(null, value, RegistryValueKind.String);
        }

        public void SeedValue(string relativeKey, string name, string value)
        {
            using var key = Root.CreateSubKey(relativeKey);
            key.SetValue(name, value, RegistryValueKind.String);
        }

        public void Dispose()
        {
            Root.Dispose();
            Registry.CurrentUser.DeleteSubKeyTree(_path, throwOnMissingSubKey: false);
            if (!_parentExisted)
            {
                try
                {
                    Registry.CurrentUser.DeleteSubKey(ParentPath, throwOnMissingSubKey: false);
                }
                catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException or IOException)
                {
                    // Another parallel test still has a sandbox under the parent.
                }
            }
        }
    }

    [Fact]
    public void Install_WritesShellOpenVerbsAndDefaultVerb()
    {
        using var sandbox = new Sandbox();
        Assert.False(sandbox.Context.IsInstalled());

        sandbox.Context.Install();

        Assert.Equal(ExpectedCommand,
            sandbox.GetValue(@"Classes\Directory\shell\open\command", null));
        Assert.Equal(string.Empty,
            sandbox.GetValue(@"Classes\Directory\shell\open\command", "DelegateExecute"));
        Assert.Equal(ExpectedCommand,
            sandbox.GetValue(@"Classes\Directory\shell\opennewwindow\command", null));
        Assert.Equal(ExpectedCommand,
            sandbox.GetValue(@"Classes\Drive\shell\open\command", null));
        Assert.Equal(ExpectedCommand,
            sandbox.GetValue(@"Classes\Drive\shell\opennewwindow\command", null));
        Assert.Equal($"\"{ExePath}\"",
            sandbox.GetValue(WinEClsidKey + @"\shell\OpenNewWindow\command", null));
        Assert.Equal("open", sandbox.GetValue(@"Classes\Directory\shell", null));
        Assert.Equal("open", sandbox.GetValue(@"Classes\Drive\shell", null));

        Assert.True(sandbox.Context.IsInstalled());
        // Folder base class stays untouched: "show in folder" relies on it.
        Assert.Null(sandbox.Open(@"Classes\Folder"));
    }

    [Fact]
    public void Uninstall_RestoresEmptyTreeAndRemovesCreatedKeys()
    {
        using var sandbox = new Sandbox();
        sandbox.Context.Install();
        sandbox.Context.Uninstall();

        Assert.Null(sandbox.Open(@"Classes\Directory\shell"));
        Assert.Null(sandbox.Open(@"Classes\Drive\shell"));
        Assert.Null(sandbox.Open(WinEClsidKey));
        Assert.Null(sandbox.Open("Backup"));
        Assert.Null(sandbox.Open(@"Classes\Folder"));
        Assert.False(sandbox.Context.IsInstalled());
    }

    [Fact]
    public void Uninstall_RestoresNoValueAndValueStatesExactly()
    {
        using var sandbox = new Sandbox();
        const string oldOpenCommand = "\"C:\\Old\\open.exe\" \"%1\"";
        const string oldDelegate = "{11111111-1111-1111-1111-111111111111}";
        const string oldDriveCommand = "\"C:\\Old\\drive.exe\" \"%1\"";

        // Directory\shell: key exists, (Default) absent, unrelated value kept.
        sandbox.SeedValue(@"Classes\Directory\shell", "Keep", "1");
        // Directory\shell\open\command: existing command + DelegateExecute.
        sandbox.SeedDefault(@"Classes\Directory\shell\open\command", oldOpenCommand);
        sandbox.SeedValue(@"Classes\Directory\shell\open\command", "DelegateExecute", oldDelegate);
        // Drive\shell: existing default verb.
        sandbox.SeedDefault(@"Classes\Drive\shell", "custom-verb");
        // Drive\shell\open\command: existing command, no DelegateExecute.
        sandbox.SeedDefault(@"Classes\Drive\shell\open\command", oldDriveCommand);

        sandbox.Context.Install();
        Assert.Equal("open", sandbox.GetValue(@"Classes\Directory\shell", null));
        Assert.Equal("open", sandbox.GetValue(@"Classes\Drive\shell", null));
        Assert.Equal(ExpectedCommand,
            sandbox.GetValue(@"Classes\Directory\shell\open\command", null));
        Assert.Equal(string.Empty,
            sandbox.GetValue(@"Classes\Directory\shell\open\command", "DelegateExecute"));

        sandbox.Context.Uninstall();

        Assert.Null(sandbox.GetValue(@"Classes\Directory\shell", null));
        Assert.Equal("1", sandbox.GetValue(@"Classes\Directory\shell", "Keep"));
        Assert.Equal(oldOpenCommand,
            sandbox.GetValue(@"Classes\Directory\shell\open\command", null));
        Assert.Equal(oldDelegate,
            sandbox.GetValue(@"Classes\Directory\shell\open\command", "DelegateExecute"));
        Assert.Equal("custom-verb", sandbox.GetValue(@"Classes\Drive\shell", null));
        Assert.Equal(oldDriveCommand,
            sandbox.GetValue(@"Classes\Drive\shell\open\command", null));
        Assert.Null(sandbox.GetValue(@"Classes\Drive\shell\open\command", "DelegateExecute"));
        Assert.Null(sandbox.Open("Backup"));
    }

    [Fact]
    public void Uninstall_RestoresExistingCommandWhenOtherValuesWereNoKey()
    {
        using var sandbox = new Sandbox();
        const string oldCommand = "\"C:\\Old\\open.exe\" \"%1\"";
        sandbox.SeedDefault(@"Classes\Directory\shell\open\command", oldCommand);

        sandbox.Context.Install();
        sandbox.Context.Uninstall();

        Assert.Equal(oldCommand,
            sandbox.GetValue(@"Classes\Directory\shell\open\command", null));
        Assert.Null(sandbox.GetValue(@"Classes\Directory\shell\open\command", "DelegateExecute"));
        // The pre-existing shell key has a child (open) and must stay.
        Assert.NotNull(sandbox.Open(@"Classes\Directory\shell"));
        Assert.Null(sandbox.GetValue(@"Classes\Directory\shell", null));
        Assert.Null(sandbox.Open(@"Classes\Drive\shell"));
    }

    [Fact]
    public void UpgradeIfLegacyInstalled_UpgradesBareCommandAndDefaultVerb()
    {
        using var sandbox = new Sandbox();
        // Old redirect shape: bare "%1" command, no --shell-open, no default verb.
        sandbox.SeedDefault(@"Classes\Directory\shell\open\command",
            "\"C:\\Old\\FileTabs.exe\" \"%1\"");
        sandbox.SeedValue(@"Classes\Directory\shell\open\command", "DelegateExecute", "");

        Assert.False(sandbox.Context.IsInstalled());

        sandbox.Context.UpgradeIfLegacyInstalled();

        Assert.Equal(ExpectedCommand,
            sandbox.GetValue(@"Classes\Directory\shell\open\command", null));
        Assert.Equal(string.Empty,
            sandbox.GetValue(@"Classes\Directory\shell\open\command", "DelegateExecute"));
        Assert.Equal("open", sandbox.GetValue(@"Classes\Directory\shell", null));
        Assert.Equal("open", sandbox.GetValue(@"Classes\Drive\shell", null));
        Assert.True(sandbox.Context.IsInstalled());
    }

    [Fact]
    public void Install_ClearsProgrammaticAccessOnlyFromOpenVerb()
    {
        using var sandbox = new Sandbox();
        sandbox.SeedValue(@"Classes\Directory\shell\open", "ProgrammaticAccessOnly", "");
        sandbox.SeedValue(@"Classes\Drive\shell\open", "ProgrammaticAccessOnly", "");

        Assert.False(sandbox.Context.IsInstalled());

        sandbox.Context.Install();

        Assert.Null(sandbox.GetValue(@"Classes\Directory\shell\open", "ProgrammaticAccessOnly"));
        Assert.Null(sandbox.GetValue(@"Classes\Drive\shell\open", "ProgrammaticAccessOnly"));
        Assert.True(sandbox.Context.IsInstalled());

        sandbox.Context.Uninstall();

        Assert.Equal(string.Empty,
            sandbox.GetValue(@"Classes\Directory\shell\open", "ProgrammaticAccessOnly"));
        Assert.Equal(string.Empty,
            sandbox.GetValue(@"Classes\Drive\shell\open", "ProgrammaticAccessOnly"));
    }

    [Fact]
    public void UpgradeIfLegacyInstalled_IsNoOpOnCleanMachine()
    {
        using var sandbox = new Sandbox();

        sandbox.Context.UpgradeIfLegacyInstalled();

        Assert.Null(sandbox.Open(@"Classes\Directory\shell"));
        Assert.Null(sandbox.Open(@"Classes\Drive\shell"));
        Assert.Null(sandbox.Open("Backup"));
    }

    [Fact]
    public void RepeatedInstall_PreservesOriginalBackup()
    {
        using var sandbox = new Sandbox();
        sandbox.SeedDefault(@"Classes\Directory\shell", "none");

        sandbox.Context.Install();
        sandbox.Context.Install();
        sandbox.Context.UpgradeIfLegacyInstalled();
        sandbox.Context.Uninstall();

        Assert.Equal("none", sandbox.GetValue(@"Classes\Directory\shell", null));
    }

    [Fact]
    public void PreviewInstall_ListsShellOpenAndDefaultVerbWritesWithoutWriting()
    {
        using var sandbox = new Sandbox();

        var lines = sandbox.Context.BuildInstallPreviewLines();
        string text = string.Join("\n", lines);

        Assert.Contains("--shell-open \"%1\"", text, StringComparison.Ordinal);
        Assert.Contains(@"Classes\Directory\shell", text, StringComparison.Ordinal);
        Assert.Contains(@"Classes\Drive\shell", text, StringComparison.Ordinal);
        Assert.Contains("(default)", text, StringComparison.Ordinal);
        Assert.Contains("=>  \"open\"", text, StringComparison.Ordinal);
        Assert.Contains(ExpectedCommand, text, StringComparison.Ordinal);

        // Preview is strictly read-only.
        Assert.Null(sandbox.Open(@"Classes\Directory\shell"));
        Assert.Null(sandbox.Open(@"Classes\Drive\shell"));
        Assert.Null(sandbox.Open("Backup"));
    }
}
