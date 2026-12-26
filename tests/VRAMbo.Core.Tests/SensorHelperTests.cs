using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml.Linq;
using VRAMbo.Core.Model;
using VRAMbo.Core.Platform;
using VRAMbo.Core.Sensors;
using VRAMbo.Helper;

namespace VRAMbo.Core.Tests;

public class SensorHelperTests
{
    private static readonly HelperReading Cpu = new(SensorKeys.CpuTempPackage, "CPU package", "°C", "Some CPU", SensorCategory.Temperature, 61.5);

    private static string NewPipe() => $"VRAMbo.Test.{Guid.NewGuid():N}";

    private static Task<HelperReading[]> Decode(byte[] message) => HelperProtocol.ReadAsync(new MemoryStream(message), CancellationToken.None);

    private static byte[] Message(string json) => [.. BitConverter.GetBytes(Encoding.UTF8.GetByteCount(json)), .. Encoding.UTF8.GetBytes(json)];

    private static async Task<bool> Until(Func<bool> done, int seconds = 10)
    {
        for (var i = 0; i < seconds * 20 && !done(); i++)
            await Task.Delay(50);
        return done();
    }

    [Fact]
    public async Task Readings_arrive_as_they_were_sent() => Assert.Equal([Cpu], await Decode(HelperProtocol.Encode([Cpu])));

    [Fact]
    public async Task Readings_the_helper_is_not_there_for_are_dropped()
    {
        var gpu = Cpu with { Key = SensorKeys.GpuTempCore };
        var odd = Cpu with { Category = (SensorCategory)99 };
        Assert.Equal([Cpu], await Decode(HelperProtocol.Encode([gpu, odd, Cpu])));
        Assert.Empty(await Decode(Message("""[null,{"Key":"cpu.x","Value":1}]""")));
        Assert.Empty(await Decode(Message("null")));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(HelperProtocol.MaxBytes + 1)]
    [InlineData(int.MaxValue)]
    public Task Impossible_lengths_are_refused_before_reading_on(int length) =>
        Assert.ThrowsAsync<InvalidDataException>(() => Decode(BitConverter.GetBytes(length)));

    [Fact]
    public Task Text_that_is_no_reading_is_refused() => Assert.ThrowsAsync<InvalidDataException>(() => Decode(Message("not json")));

    [Fact]
    public async Task Feed_reaches_the_app_and_ends_when_nobody_listens()
    {
        var pipe = NewPipe();
        var reads = 0;
        var feed = new SensorFeed(pipe, () => { Interlocked.Increment(ref reads); return [Cpu]; }).RunAsync(TimeSpan.FromSeconds(1), CancellationToken.None);
        var values = new Dictionary<string, double>();
        using (var source = new HelperSource(pipe, () => { }, TimeSpan.FromSeconds(10)))
        {
            Assert.True(await Until(() => { source.Read(values); return values.Count > 0; }));
            Assert.Equal(61.5, values[SensorKeys.CpuTempPackage]);
            Assert.Equal("CPU package", Assert.Single(source.Sensors).Name);
            // Longer than the feed waits for a listener: having one keeps it going.
            await Task.Delay(2_500);
            Assert.False(feed.IsCompleted);
        }
        await feed.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(reads > 1);
    }

    [Fact]
    public async Task Nothing_is_read_from_the_hardware_without_a_listener()
    {
        var reads = 0;
        await new SensorFeed(NewPipe(), () => { reads++; return [Cpu]; }).RunAsync(TimeSpan.FromSeconds(1), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, reads);
    }

    [Fact]
    public async Task Listeners_can_only_read_and_a_second_helper_can_not_join()
    {
        var pipe = NewPipe();
        using var stop = new CancellationTokenSource();
        var feed = new SensorFeed(pipe, () => [Cpu]).RunAsync(TimeSpan.FromMinutes(1), stop.Token);
        using var writer = new NamedPipeClientStream(".", pipe, PipeDirection.Out);
        Assert.Throws<UnauthorizedAccessException>(() => writer.Connect(2_000));
        await Assert.ThrowsAnyAsync<Exception>(() => new SensorFeed(pipe, () => [Cpu]).RunAsync(TimeSpan.FromSeconds(1), CancellationToken.None));
        stop.Cancel();
        await feed.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Old_readings_are_not_shown_as_current()
    {
        var pipe = NewPipe();
        using var stop = new CancellationTokenSource();
        var feed = new SensorFeed(pipe, () => [Cpu]).RunAsync(TimeSpan.FromMinutes(1), stop.Token);
        using var source = new HelperSource(pipe, () => { }, TimeSpan.FromSeconds(2));
        var values = new Dictionary<string, double>();
        Assert.True(await Until(() => { source.Read(values); return values.Count > 0; }));
        stop.Cancel();
        await feed.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(2_500);
        Assert.Throws<IOException>(() => source.Read(values));
    }

    [Fact]
    public void A_different_version_offers_an_update()
    {
        Assert.Equal(SensorHelperState.Installed, SensorHelper.StateFor(HelperProtocol.HelperVersion + ".0"));
        Assert.Equal(SensorHelperState.Outdated, SensorHelper.StateFor("0.9.0.0"));
        Assert.Equal(SensorHelperState.Outdated, SensorHelper.StateFor(null));
    }

    [Fact]
    public void Both_places_name_the_same_version()
    {
        static string Here([CallerFilePath] string path = "") => path;
        var file = Path.Combine(Path.GetDirectoryName(Here())!, "..", "..", "src", "VRAMbo.SensorHelper", "VRAMbo.SensorHelper.csproj");
        // Release builds replace the folder in that path.
        if (File.Exists(file))
            Assert.Equal(HelperProtocol.HelperVersion, XDocument.Load(file).Descendants("Version").Single().Value);
    }
}
