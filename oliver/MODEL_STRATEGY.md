# Model strategy

Oliver's general question answering must stay available when Windows is off. Run an open-weight model under our control on the always-on host or a separate always-on private inference machine. Claude, Gemini and ChatGPT integrations are optional task capabilities. The OpenAI, Anthropic and Google accounts do not provide Oliver's core inference.

The Rust runtime sends a bounded context and schema through the inference interface. The Python service returns text or a structured proposal and runtime metadata. The coordinator owns validation, timeouts and all side effects. A stub provider supports integration tests. Timeout or malformed output enters a clear failure or clarification state. Deterministic commands remain available when inference is down.

Benchmark two or more candidates with confirmed license fit. Compare CPU and GPU configurations on the proposed host. Measure cold and warm time to first output, total latency, peak RAM or VRAM, schema adherence, correctness and refusals caused by invalid assumptions. Evaluate quantized variants, which store model weights at lower numerical precision to reduce memory use. Use a held-out test set and record model, quantization, runtime and hardware versions.

Laptop hardware observed during planning is an Intel i7-13650HX, 16 GB RAM and an RTX 3050 Laptop GPU with 6 GB VRAM. Local inference may help with Windows-only perception later. Host sizing needs a separate measurement. Include simultaneous speech or app activity when measuring any proposed laptop model.

Training, distillation, reinforcement learning and continual learning are research tracks. Use Python and PyTorch experiments with licensed data and benchmark against the same release baseline. Record exactly which model weights, retrieval strategy or procedure changed and how performance moved.
