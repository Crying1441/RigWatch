using VRAMbo.Core.Platform;

namespace VRAMbo.Core.Tests;

public sealed class ShortcutTests : IDisposable
{
    private readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"vrambo-tests-{Guid.NewGuid():N}")).FullName;

    private string In(string name) => Path.Combine(_dir, name);
    private string Icons => In("icons");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Exe(string name)
    {
        File.WriteAllText(In(name), "");
        return In(name);
    }

    private int Set(string exe, string? icon) => Shortcuts.SetIcon(new[] { _dir, In("missing") }, exe, icon, Icons);

    [Fact]
    public void ShortcutFollowsTheChosenIconAndGoesBack()
    {
        var (exe, link) = (Exe("VRAMbo.exe"), In("VRAMbo.lnk"));
        var (first, second) = (Path.Combine(Icons, "a.ico"), Path.Combine(Icons, "b.ico"));
        Shortcuts.Create(link, exe);

        Assert.Equal(0, Set(exe, null)); // Already shows the icon of the exe.
        Assert.Equal(1, Set(exe, first));
        Assert.Equal((first, "--minimized"), Shortcuts.Read(link));
        Assert.Equal(0, Set(exe, first));
        Assert.Equal(1, Set(exe, second));
        Assert.Equal(second, Shortcuts.Read(link).Icon);
        Assert.Equal(1, Set(exe, null));
        Assert.Equal(exe, Shortcuts.Read(link).Icon);
    }

    [Fact]
    public void OtherShortcutsAndIconsStayAsTheyAre()
    {
        var (exe, other, mine) = (Exe("VRAMbo.exe"), Exe("Other.exe"), In("mine.ico"));
        Shortcuts.Create(In("other.lnk"), other);
        Shortcuts.Create(In("own icon.lnk"), exe, mine);
        File.WriteAllText(In("broken.lnk"), "not a shortcut");

        Assert.Equal(0, Set(exe, Path.Combine(Icons, "a.ico")));
        Assert.Equal("", Shortcuts.Read(In("other.lnk")).Icon);
        Assert.Equal(mine, Shortcuts.Read(In("own icon.lnk")).Icon);
    }
}
