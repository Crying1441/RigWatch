using VRAMbo.Core.Platform;
using Xunit.Abstractions;

namespace VRAMbo.Core.Tests;

public class UserProgramTests(ITestOutputHelper log)
{
    private const string Me = "S-1-5-21-1-2-3-1001", Admin = "S-1-5-21-1-2-3-500";

    [Fact]
    public void Without_admin_rights_programs_start_as_usual()
    {
        Assert.Equal(RunAs.Self, UserProgram.Decide(new Rights(false, Me), null));
        Assert.Equal(RunAs.Self, UserProgram.Decide(new Rights(false, Me), new Rights(false, Me)));
    }

    [Fact]
    public void With_admin_rights_programs_get_the_rights_of_the_desktop() =>
        Assert.Equal(RunAs.DesktopUser, UserProgram.Decide(new Rights(true, Me), new Rights(false, Me)));

    [Fact]
    public void With_admin_rights_and_no_lower_ones_to_give_nothing_starts()
    {
        var self = new Rights(true, Me);
        Assert.Equal(RunAs.Nobody, UserProgram.Decide(self, null));
        Assert.Equal(RunAs.Nobody, UserProgram.Decide(self, new Rights(true, Me)));
        Assert.Equal(RunAs.Nobody, UserProgram.Decide(self, new Rights(false, null)));
        Assert.Equal(RunAs.Nobody, UserProgram.Decide(new Rights(true, Admin), new Rights(false, Me)));
        Assert.Equal(RunAs.Nobody, UserProgram.Decide(new Rights(true, null), new Rights(false, null)));
    }

    /// <summary>Only proves the point when the tests themselves run as administrator; otherwise it checks the normal path.</summary>
    [Fact]
    public async Task A_started_program_has_no_admin_rights_and_its_output_is_read()
    {
        var available = UserProgram.IsAvailable;
        using var program = UserProgram.Start(Path.Combine(Environment.SystemDirectory, "whoami.exe"), "/groups /fo csv /nh");
        log.WriteLine($"Tests elevated: {Environment.IsPrivilegedProcess}, program started: {program != null}");
        Assert.Equal(available, program != null);
        if (program == null)
            return;
        using var job = ChildProcessJob.TryAttach(program.Process);
        var error = program.Error.ReadToEndAsync();
        var groups = await program.Output.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(program.Process.WaitForExit(20_000));
        Assert.Equal("", await error);
        Assert.Contains("S-1-16-", groups);
        // The labels of high and system integrity, which elevated programs run with.
        Assert.DoesNotContain("S-1-16-12288", groups);
        Assert.DoesNotContain("S-1-16-16384", groups);
    }
}
