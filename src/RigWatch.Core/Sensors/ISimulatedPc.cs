#if DEMO
using RigWatch.Core.Sessions;

namespace RigWatch.Core.Sensors;

/// <summary>Made-up hardware and LLM apps for screenshots and the demo video. Not part of a normal build.</summary>
public interface ISimulatedPc : ISensorSource
{
    string GpuName { get; }
    IReadOnlyList<GpuProcess> Programs { get; }
    LlmRuntimeState Models { get; }

    /// <summary>A reply that finished since the last call.</summary>
    GenerationStat? TakeReply();
}
#endif
