# Future implementations

Ideas that are wanted but not built yet.

## App face-off

**Status:** set aside on December 25, 2026. Nothing is built.

Pick one model and see how each LLM app (LM Studio, Unsloth, Strata, Basalt, llama.cpp, Ollama) ran it, side by side.

**Until then:** on the LLM sessions page, Ctrl+click two sessions to compare them. On Insights, Efficiency, hover over a model to see its speed and energy per token in your other apps.

### What it shows for each app

- Tokens per second
- Time to the first token
- Joules per token, and the cost of a million tokens
- Peak VRAM and peak GPU temperature
- How many sessions and tokens the figures are based on

It should say so when an app has too little data, and only name a winner when the difference is bigger than the app's own ups and downs.

### Where it goes

A sixth tab on the Insights page. The math belongs in `src/RigWatch.Core/Insights/`, next to `Efficiency.cs`, which already groups sessions by app and model.

### Worth knowing before starting

- **Match models by name, not by name and quant.** Apps use different formats, so the same model is often Q6_K_XL in one app and NVFP4 in another. Requiring the same quant would leave almost nothing to compare. Show the quant for each app, and point out when they differ, because quality may differ too.
- **Spelling differs between apps:** "Qwen3.5 9B" in one is "Qwen3.5-9B" in another. `SameModel` in `InsightsPage.xaml.cs` ignores spaces and dashes and is a starting point.
- **A modified model is a different model.** Versions labeled "abliterated" or "uncensored" must not be matched with the original.
- **Chat length changes speed.** An app used for long chats looks slower than it is, so compare similar chat lengths or show the typical length for each app.
- **Peak VRAM in a session covers the whole graphics card,** including other programs. The per-app VRAM recorded since version 2.3 is the fairer figure.
- **Sessions that used several models** can't be split up and should be left out.
- **Ollama doesn't report its speed,** so it can only show temperature, power and VRAM.
