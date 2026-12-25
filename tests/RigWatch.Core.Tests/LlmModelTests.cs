using System.Text.Json;
using RigWatch.Core.Model;
using RigWatch.Core.Notifications;
using RigWatch.Core.Sessions;
using RigWatch.Core.Storage;

namespace RigWatch.Core.Tests;

public class LlmModelTests
{
    private static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement;

    [Fact]
    public void Reads_loaded_and_downloaded_models_from_lm_studio()
    {
        var (loaded, library) = LlmModelProbe.ParseLmStudioApi(Json("""
            {"models":[
              {"type":"llm","key":"qwen/qwen3.5-9b","display_name":"Qwen3.5 9B","quantization":{"name":"Q4_K_M"},"size_bytes":6548927711,
               "params_string":"9B","max_context_length":262144,"loaded_instances":[{"id":"my-name","config":{"context_length":32768}}]},
              {"type":"llm","key":"big","display_name":"Big","quantization":null,"size_bytes":44551871104,"loaded_instances":[]},
              {"type":"embedding","key":"embed","display_name":"Embed","size_bytes":1,"loaded_instances":[{"id":"embed"}]}]}
            """));
        var m = Assert.Single(loaded);
        Assert.Equal(("qwen/qwen3.5-9b", "my-name", "Qwen3.5 9B · Q4_K_M · 32k ctx"), (m.Id, m.InstanceId, m.Description));
        Assert.Equal(new[] { "qwen/qwen3.5-9b", "big" }, library.Select(l => l.Id));
        Assert.Equal(6.10, library[0].FileGb, 2);
    }

    [Fact]
    public void Reads_loaded_models_from_the_lms_cli()
    {
        var m = Assert.Single(LlmModelProbe.ParseLmsLoaded(Json("""
            [{"type":"llm","modelKey":"qwen/qwen3.5-9b","displayName":"Qwen3.5 9B","sizeBytes":6548927711,"quantization":{"name":"Q4_K_M","bits":4},
              "identifier":"qwen/qwen3.5-9b","contextLength":32768}]
            """)));
        Assert.Equal("Qwen3.5 9B · Q4_K_M · 32k ctx", m.Description);
    }

    [Fact]
    public void Ollama_reports_how_much_of_a_model_is_on_the_gpu()
    {
        var m = Assert.Single(LlmModelProbe.ParseOllamaLoaded(Json("""
            {"models":[{"name":"llama3:70b","size":40000000000,"size_vram":10000000000,"context_length":8192,"details":{"quantization_level":"Q4_0"}}]}
            """)));
        Assert.Equal(0.25, m.GpuFraction);
        Assert.Equal("Q4_0", m.Quant);
    }

    [Fact]
    public void Speed_reader_takes_only_numbers_from_the_stream()
    {
        var stat = LmStudioSpeedReader.Parse("""
            {"timestamp":1798225055602,"data":{"type":"llm.prediction.output","output":"private text","stats":{"stopReason":"eosFound",
             "tokensPerSecond":101.3,"timeToFirstTokenSec":0.041,"totalTimeSec":1.2,"promptTokensCount":19,"predictedTokensCount":120},
             "modelIdentifier":"qwen/qwen3.5-9b"}}
            """.ReplaceLineEndings(""))!;
        Assert.Equal((19, 120, 101.3), (stat.PromptTokens, stat.OutputTokens, stat.TokensPerSecond));
        Assert.DoesNotContain("private", stat.ToString());
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"timestamp":1,"data":{"type":"llm.prediction.input","input":"hi"}}""")]
    [InlineData("""{"timestamp":1,"data":{"stats":{"tokensPerSecond":0}}}""")]
    public void Speed_reader_ignores_other_lines(string line) => Assert.Null(LmStudioSpeedReader.Parse(line));

    [Theory]
    [InlineData(6.1, 7.6, 13.4, FitVerdict.Fits)]      // measured
    [InlineData(6.1, null, 13.4, FitVerdict.Fits)]     // estimated 7.6
    [InlineData(11.0, null, 13.4, FitVerdict.Tight)]   // estimated 12.5, too close to call
    [InlineData(13.0, null, 13.4, FitVerdict.NeedsRoom)]
    [InlineData(41.5, null, 13.4, FitVerdict.TooBig)]
    public void Fit_verdicts(double file, double? measured, double available, FitVerdict expected) =>
        Assert.Equal(expected, ModelFit.Evaluate(file, measured, available, 15.92).Verdict);

    [Fact]
    public void Idle_clock_counts_from_last_work_and_clears_on_unload()
    {
        var clock = new LlmIdleClock();
        Assert.Null(clock.Update(0, modelLoaded: false, working: false));
        Assert.Equal(0, clock.Update(60_000, true, false));
        Assert.Equal(2, clock.Update(180_000, true, false));
        Assert.Equal(0, clock.Update(240_000, true, true));
        Assert.Null(clock.Update(300_000, false, false));
        Assert.Equal(0, clock.Update(360_000, true, false));
    }

    [Fact]
    public void Session_recap_has_speed_energy_and_cost()
    {
        var s = new LlmSessionSummary
        {
            Process = "LM Studio", Model = "Qwen3.5 9B", DurationSeconds = 600, OutputTokens = 1000, Replies = 2, AvgTokensPerSecond = 100,
            EnergyWh = 10, AvgPowerW = 200, PeakGpuCore = 60, PeakVramGb = 9.9,
        };
        var text = RemoteNotifier.DescribeSession(s, 0.20, "$");
        Assert.Contains("1,000 tokens in 2 replies · 100 tok/s · 36.0 J per token", text);
        Assert.Contains("10 Wh ($0.002)", text);
        Assert.DoesNotContain("$", RemoteNotifier.DescribeSession(s, 0, "$"));
    }

    [Fact]
    public void Model_speed_is_weighted_by_tokens_and_footprint_keeps_the_latest()
    {
        var dir = Directory.CreateTempSubdirectory("rigwatch-test");
        try
        {
            var db = new RigWatchDb(Path.Combine(dir.FullName, "t.db"));
            db.AddReply(new GenerationStat(1000, "LM Studio", "m", 10, 900, 100, 0.1, 9));
            db.AddReply(new GenerationStat(2000, "LM Studio", "m", 10, 100, 50, null, 2));
            var speed = db.QueryModelSpeeds()["m"];
            Assert.Equal(1000 / 11.0, speed.TokensPerSecond!.Value, 3);
            Assert.Equal((2, 1000L, 2000L), (speed.Replies, speed.OutputTokens, speed.LastUsedMs));

            db.SaveFootprint(new ModelFootprint("m", 32768, 9, 1));
            db.SaveFootprint(new ModelFootprint("m", 8192, 7, 2));
            Assert.Equal(7, db.QueryFootprints()["m"].VramGb);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            dir.Delete(recursive: true);
        }
    }
}
