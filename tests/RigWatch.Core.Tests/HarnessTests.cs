using RigWatch.Core.Model;
using RigWatch.Core.Platform;
using RigWatch.Core.Sensors;
using RigWatch.Core.Sessions;
using RigWatch.Core.Settings;

namespace RigWatch.Core.Tests;

public class HarnessTests
{
    private const string Home = @"C:\Users\me\";

    private static LlmProcessWatcher Watcher(IEnumerable<ProcessEntry> processes, Dictionary<int, string>? paths = null, IEnumerable<string>? names = null) =>
        new(names ?? LlmProcessWatcher.DefaultNames, TimeSpan.Zero, () => processes.ToList(), pid => paths?.GetValueOrDefault(pid));

    [Fact]
    public void Names_match_case_insensitively_without_exe_and_with_a_star()
    {
        var running = new[] { new ProcessEntry(1, 0, "explorer"), new ProcessEntry(2, 0, "OLLAMA"), new ProcessEntry(3, 0, "strata-inkling") };
        var watcher = Watcher(running, names: new[] { "Ollama.exe", "strata*" });
        Assert.Equal(new[] { "Ollama", "Strata" }, watcher.Running().Select(p => p.Harness));
        Assert.Equal("Strata", watcher.HarnessOf(3));
        Assert.Null(watcher.HarnessOf(1));
        watcher.SetNames(new[] { "koboldcpp" });
        Assert.Empty(watcher.Running());
    }

    [Theory]
    [InlineData(Home + @".lmstudio\extensions\backends\x\llama-server.exe", "LM Studio")]
    [InlineData(Home + @".unsloth\llama.cpp\build\bin\Release\llama-server.exe", "Unsloth")]
    [InlineData(@"D:\tools\llama-server.exe", "llama.cpp")]
    [InlineData(null, "llama.cpp")]
    public void The_same_engine_belongs_to_the_app_it_is_installed_with(string? path, string expected)
    {
        var watcher = Watcher(new[] { new ProcessEntry(5, 1, "llama-server") }, path == null ? null : new() { [5] = path });
        Assert.Equal(expected, watcher.HarnessOf(5));
    }

    [Fact]
    public void An_engine_is_also_recognized_by_what_started_it()
    {
        var watcher = Watcher(new[] { new ProcessEntry(1, 0, "Jan"), new ProcessEntry(2, 1, "llama-server") }, new() { [2] = @"D:\x\llama-server.exe" });
        Assert.Equal("Jan", watcher.HarnessOf(2));
    }

    [Fact]
    public void Python_counts_only_as_part_of_an_llm_app()
    {
        // Unsloth's Python runs from a shared install, but Unsloth's launcher started it.
        var processes = new[]
        {
            new ProcessEntry(1, 0, "unsloth-studio"), new ProcessEntry(2, 1, "python"), new ProcessEntry(3, 2, "python"),
            new ProcessEntry(9, 0, "python"),
        };
        var paths = new Dictionary<int, string> { [2] = Home + @".unsloth\studio\Scripts\python.exe", [3] = @"C:\Python\python.exe", [9] = @"C:\Python\python.exe" };
        var watcher = Watcher(processes, paths);
        Assert.Equal(new string?[] { "Unsloth", "Unsloth", null }, new[] { watcher.HarnessOf(2), watcher.HarnessOf(3), watcher.HarnessOf(9) });
        // Taking Unsloth off the list turns its Python off too.
        watcher.SetNames(new[] { "llama-server" });
        Assert.Null(watcher.HarnessOf(3));
    }

    [Fact]
    public void The_python_server_that_started_an_engine_is_searched_for_its_port()
    {
        var watcher = Watcher(new[] { new ProcessEntry(1, 0, "cmd"), new ProcessEntry(2, 1, "python"), new ProcessEntry(3, 2, "strata") });
        Assert.Equal(new[] { 2, 3 }, watcher.ServerPids("Strata").Order());
    }

    [Theory]
    [InlineData("LM Studio", "LM Studio")]
    [InlineData("llama-server", "llama.cpp")]
    [InlineData("ollama", "Ollama")]
    [InlineData("my-engine", "my-engine")]
    public void Older_sessions_get_a_readable_app_name(string stored, string shown) => Assert.Equal(shown, Harness.Display(stored));

    [Theory]
    [InlineData(@"D:\hub\Qwen4-35B-A3B-Uncensored-AD-Q5_K_M-00001-of-00003.gguf", "Qwen4-35B-A3B-Uncensored-AD", "Q5_K_M")]
    [InlineData("qwen3.8-flash-next-unsloth-ud-iq4_xs", "qwen3.8-flash-next-unsloth", "UD-IQ4_XS")]
    [InlineData("Qwen4-35B-A3B-NVFP4", "Qwen4-35B-A3B", "NVFP4")]
    [InlineData("my-alias", "my-alias", null)]
    public void Model_names_are_split_from_the_quantization(string raw, string name, string? quant) => Assert.Equal((name, quant), ModelNames.Split(raw));

    // ---- Strata and Basalt ----

    [Fact]
    public void Health_only_counts_from_the_expected_engine()
    {
        const string json = """{"status":"ok","max_context":65536,"model":"qwen4","api_key":true,"loaded":true,"service":"strata"}""";
        Assert.Equal(("qwen4", true, 65536L, true), EngineServerReader.ParseHealth(json, "strata")!.Value);
        Assert.Null(EngineServerReader.ParseHealth(json, "basalt"));
        Assert.Null(EngineServerReader.ParseHealth("<html>", "strata"));
        Assert.Null(EngineServerReader.ParseHealth("[]", "strata"));
    }

    private static string Metrics(string model, params string[] rows) => $$"""{"engine":{"model":"{{model}}"},"requests":[{{string.Join(',', rows)}}]}""";

    private static string Row(string id, double start, double seconds = 2, string speed = "50.5", int tokens = 100) =>
        FormattableString.Invariant($$"""{"id":"{{id}}","time":{{start}},"duration_s":{{seconds}},"prompt_tokens":30,"output_tokens":{{tokens}},"decode_tok_s":{{speed}},"ttft_s":0.4}""");

    [Fact]
    public void Each_finished_request_is_reported_once()
    {
        var reader = new EngineServerReader(Harness.Basalt, "basalt", startedMs: 1_000_000);
        // The first request ended before RigWatch started.
        var stat = Assert.Single(reader.NewReplies(Metrics("m", Row("r_2", 1000), Row("r_1", 900)), null));
        Assert.Equal(("Basalt", "m", 30, 100, 50.5, 0.4, 1_002_000L),
            (stat.Runtime, stat.ModelId, stat.PromptTokens, stat.OutputTokens, stat.TokensPerSecond, stat.FirstTokenSeconds!.Value, stat.TimestampMs));
        Assert.Equal(130, stat.ContextTokens);
        Assert.Empty(reader.NewReplies(Metrics("m", Row("r_2", 1000), Row("r_1", 900)), null));

        // The same id again after a server restart is a new request, and switching models back doesn't repeat old ones.
        Assert.Single(reader.NewReplies(Metrics("m", Row("r_1", 1100)), null));
        Assert.Single(reader.NewReplies(Metrics("other", Row("r_1", 1200)), null));
        Assert.Empty(reader.NewReplies(Metrics("m", Row("r_1", 1100), Row("r_2", 1000)), null));
    }

    [Fact]
    public void Requests_without_a_speed_and_broken_answers_are_ignored()
    {
        var reader = new EngineServerReader(Harness.Strata, "strata", startedMs: 0);
        Assert.Empty(reader.NewReplies(Metrics("m", Row("a", 1, speed: "null"), Row("b", 2, tokens: 0)), null));
        Assert.Empty(reader.NewReplies("""{"requests":""", null));
        Assert.Empty(reader.NewReplies("""{"requests":{}}""", null));
    }

    [Fact]
    public void Strata_log_gives_speed_when_its_server_needs_a_key()
    {
        var stat = EngineServerReader.ParseLogLine(
            "[strata] done: 1424 tokens in 45 s (34.2 tok/s) (cancel, cancel=True), expert cache 61.3% hit", Harness.Strata, "qwen", 5)!;
        Assert.Equal((1424, 34.2, 45d, "qwen"), (stat.OutputTokens, stat.TokensPerSecond, stat.TotalSeconds!.Value, stat.ModelId));
        Assert.Null(EngineServerReader.ParseLogLine("[strata] answering: 943 of max 5734 tokens, 32.8 tok/s, 32 s", Harness.Strata, "qwen", 5));
        Assert.Null(EngineServerReader.ParseLogLine("[strata] done: 0 tokens in 1 s (no speed) (stop, cancel=False)", Harness.Strata, "qwen", 5));
    }

    // ---- Unsloth ----

    private const string UnslothHead = """
        0.00.161.299 I srv    load_model: loading model 'D:\hub\models--x\snapshots\4f\Qwen4-35B-A3B-Q5_K_M-00001-of-00003.gguf'
        0.01.247.760 I print_info: file size   = 40.64 GiB (6.19 BPW)
        0.20.358.032 I srv    load_model: initializing, n_slots = 2, n_ctx_slot = 65536, kv_unified = 'true'

        """;

    private const string UnslothReply = """
        0.21.653.511 I slot print_timing: id  0 | task 7 | prompt eval time =    1222.43 ms /   168 tokens (    7.28 ms per token,   137.43 tokens per second)
        0.21.653.517 I slot print_timing: id  0 | task 7 |        eval time =    2000.00 ms /    90 tokens (   22.22 ms per token,    45.00 tokens per second)
        0.21.653.517 I slot print_timing: id  0 | task 7 |       total time =    3222.43 ms /   258 tokens
        0.21.653.600 I slot      release: id  0 | task 7 | stop processing: n_tokens = 1216, truncated = 0

        """;

    [Fact]
    public void Unsloth_log_is_followed_from_the_moment_rigwatch_starts()
    {
        var dir = Directory.CreateTempSubdirectory("rigwatch-test");
        try
        {
            var log = Path.Combine(dir.FullName, "llama-1-port-5000-try0.log");
            File.WriteAllText(log, UnslothHead + UnslothReply);
            File.WriteAllText(Path.Combine(dir.FullName, "llama-2-dictation-port-5000.log"), UnslothHead);
            var replies = new List<GenerationStat>();
            var ports = new HashSet<int> { 5000 };
            var poll = new HarnessPoll(Array.Empty<LlmProcess>(), new HashSet<int>(), ReadSpeed: true, 9_000);

            var reader = new UnslothReader(dir.FullName, startedMs: TimeUtil.NowMs() + 60_000);
            reader.PollLog(ports, poll, replies.Add);
            Assert.Empty(replies);
            Assert.Equal("Qwen4-35B-A3B · Q5_K_M · 64k ctx", Assert.Single(reader.Loaded).Description);

            // A reply that is only half written counts once it is complete.
            var half = UnslothReply.Length - 300;
            File.AppendAllText(log, UnslothReply[..half]);
            reader.PollLog(ports, poll, replies.Add);
            File.AppendAllText(log, UnslothReply[half..]);
            reader.PollLog(ports, poll, replies.Add);
            var stat = Assert.Single(replies);
            // The prompt count leaves out what was still in memory from the last turn; the context doesn't.
            Assert.Equal((168, 90, 45d, 1216), (stat.PromptTokens, stat.OutputTokens, stat.TokensPerSecond, stat.ContextTokens));
            Assert.Equal(1.22243, stat.FirstTokenSeconds!.Value, 5);
            Assert.Equal(reader.Loaded[0].Id, stat.ModelId);

            // The server is gone, so nothing is loaded any more.
            reader.PollLog(new HashSet<int>(), poll, replies.Add);
            Assert.Empty(reader.Loaded);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Unsloth_reply_still_counts_when_the_log_never_says_how_long_the_chat_is(bool started)
    {
        var dir = Directory.CreateTempSubdirectory("rigwatch-test");
        try
        {
            var noSize = UnslothReply[..UnslothReply.IndexOf("0.21.653.600", StringComparison.Ordinal)];
            var log = Path.Combine(dir.FullName, "llama-1-port-5000-try0.log");
            File.WriteAllText(log, UnslothHead + noSize);
            var replies = new List<GenerationStat>();
            var ports = new HashSet<int> { 5000 };
            var poll = new HarnessPoll(Array.Empty<LlmProcess>(), new HashSet<int>(), ReadSpeed: true, 9_000);

            // A reply from before RigWatch started stays out for good, not just for the first look.
            var reader = new UnslothReader(dir.FullName, startedMs: started ? 0 : TimeUtil.NowMs() + 60_000);
            for (var i = 0; i < 3; i++)
                reader.PollLog(ports, poll, replies.Add);
            Assert.Equal(started ? 1 : 0, replies.Count);
            replies.Clear();

            File.AppendAllText(log, noSize);
            for (var i = 0; i < 3; i++)
                reader.PollLog(ports, poll, replies.Add);
            var stat = Assert.Single(replies);
            Assert.Equal((90, (int?)null), (stat.OutputTokens, stat.ContextTokens));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void Strata_log_gives_the_size_of_the_chat_when_the_prompt_took_a_while()
    {
        var reader = new EngineServerReader(Harness.Strata, "strata", startedMs: 0);
        int? Context(params string[] lines) => lines.Select(l => reader.ReadLogLine(l, "qwen", 5)).OfType<GenerationStat>().Single().ContextTokens;
        const string done = "[strata] done: 100 tokens in 5 s (34.2 tok/s) (stop, cancel=False)";

        Assert.Equal(12_261, Context("[strata] reading the prompt: 40 of 12,161 tokens, 2 s so far", "[strata] reading the prompt: 12,148 of 12,161 tokens, 8 s so far", done));
        Assert.Equal(20_936, Context("[strata] max_tokens 13820 shortened to 11924: the prompt (20836 tokens) leaves that much of the context (32768)", done));
        // Nothing was said about this prompt, and the last one's size must not be used for it.
        Assert.Null(Context(done));
        Assert.Null(Context("[strata] reading the prompt: 2 of max 2867 tokens, 8.0 tok/s, 1 s", done));
    }

    // ---- Plain llama.cpp ----

    [Fact]
    public void Llama_server_counters_become_replies()
    {
        static LlamaServerReader.Counters C(int tokens, double seconds) => LlamaServerReader.ParseCounters(FormattableString.Invariant($"""
            # HELP llamacpp:tokens_predicted_total Number of generation tokens processed.
            llamacpp:prompt_tokens_total 40
            llamacpp:prompt_seconds_total 0.5
            llamacpp:tokens_predicted_total {tokens}
            llamacpp:tokens_predicted_seconds_total {seconds}
            """))!.Value;

        Assert.Null(LlamaServerReader.Difference(null, C(100, 2), "m", 1));
        Assert.Null(LlamaServerReader.Difference(C(100, 2), C(100, 2), "m", 1));
        Assert.Null(LlamaServerReader.Difference(C(100, 2), C(10, 1), "m", 1));
        var stat = LlamaServerReader.Difference(C(100, 2), C(300, 4), "m", 1)!;
        Assert.Equal((200, 100d), (stat.OutputTokens, stat.TokensPerSecond));
        Assert.Null(LlamaServerReader.ParseCounters("not metrics"));
    }

    [Fact]
    public void Llama_server_model_comes_from_its_public_list()
    {
        var m = LlamaServerReader.ParseModel("""{"data":[{"id":"C:\\m\\Tiny-Q8_0.gguf","meta":{"n_ctx":4096,"size":1073741824}}]}""")!;
        Assert.Equal(("Tiny · Q8_0 · 4k ctx", 1d), (m.Description, m.FileGb!.Value));
        Assert.Null(LlamaServerReader.ParseModel("""{"data":[]}"""));
        Assert.Null(LlamaServerReader.ParseModel("nope"));
    }

    // ---- Memory and activity by app ----

    private static GpuProcess P(int pid, string? harness, double own, double shared, double load) => new(pid, "x", own, shared, load, harness);

    [Fact]
    public void Engines_that_keep_models_in_ram_by_design_are_not_an_overflow()
    {
        double Spill(params GpuProcess[] list)
        {
            var values = new Dictionary<string, double> { [SensorKeys.GpuVramPct] = 97 };
            GpuProcessSource.AddLlmReadings(list, values);
            return values[SensorKeys.GpuVramSpill];
        }
        Assert.Equal(0, Spill(P(1, Harness.Strata, 14, 30, 90)));
        Assert.Equal(0, Spill(P(1, Harness.Basalt, 14, 30, 90)));
        Assert.Equal(3, Spill(P(1, Harness.LmStudio, 14, 3, 90)));
    }

    [Fact]
    public void The_working_app_owns_the_session_even_if_another_holds_more_memory()
    {
        var idle = P(1, "LM Studio", 9, 0, 0);
        Assert.Equal("Strata", GpuProcessSource.ActiveHarness(new[] { idle, P(2, "Strata", 4, 9, 80), P(3, null, 12, 0, 99) }));
        Assert.Equal("LM Studio", GpuProcessSource.ActiveHarness(new[] { idle, P(2, "Strata", 4, 9, 0) }));
        Assert.Null(GpuProcessSource.ActiveHarness(new[] { P(3, null, 12, 0, 99) }));
    }

    [Fact]
    public void Existing_settings_get_the_new_apps_once()
    {
        var s = new AppSettings { LlmProcesses = new() { "ollama" } };
        s.Normalize();
        Assert.Equal(new[] { "ollama", "unsloth*", "strata*", "basalt*", "Jan" }, s.LlmProcesses);
        s.LlmProcesses.Remove("Jan");
        s = s.Clone();
        s.Normalize();
        Assert.DoesNotContain("Jan", s.LlmProcesses);
    }

    [Fact]
    public void Overlay_settings_are_kept_in_range()
    {
        var s = new AppSettings { Overlay = new() { Keys = new() { "nonsense", OverlaySettings.TokenSpeed, SensorKeys.RamUsed }, Opacity = 400, Scale = 1, Left = double.NaN, Top = 5 } };
        s.Normalize();
        Assert.Equal(new[] { SensorKeys.RamUsed, OverlaySettings.TokenSpeed }, s.Overlay.Keys);
        Assert.Equal((100, 75, null, null), (s.Overlay.Opacity, s.Overlay.Scale, s.Overlay.Left, s.Overlay.Top));
    }
}
