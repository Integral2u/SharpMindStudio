using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using SharpMind.Inference;
using SharpMind.Inference.Agent;
using SharpMind.Inference.Chat;
#if SHARPMIND_AUDIO
using SharpMind.Model.Audio;
using SharpMind.Model.Speech;
#endif
#if SHARPMIND_SOURCE
using SharpMind.Model.Vision;
#endif
using SharpMind.Studio.Core.Speech;
using SharpMind.Studio.Core.Agents;
using SharpMind.Studio.Core.A2ui;
using SharpMind.Studio.Core.Chat;
using SharpMind.Studio.Core.Compute;
using SharpMind.Studio.Core.Inference;
using SharpMind.Studio.Core.OpenRouter;
using SharpMind.Studio.Core.Runs;
using SharpMind.Studio.Core.Sharing;
using SharpMind.Studio.Core.Training;
using SharpMind.Studio.Core.Work;
using SharpMind.Studio.Services.Chat;

namespace SharpMind.Studio.Services;

public sealed class StudioChatService : IAsyncDisposable
{
    private readonly StudioWorkspaceService _workspace;
    private readonly ModelCatalogService _catalog;
    private readonly InferenceSettingsService _inference;
    private readonly StudioAgentService _agents;
    private readonly StudioAgentRunner _agentRunner;
    private readonly OpenRouterSettingsService _openRouter;
    private readonly OpenRouterChatBackend _openRouterBackend;
    private readonly ComputeProviderService _compute;
    private readonly ComputeActivityService _activity;
    private readonly ComputeChatBackend _computeBackend;
    private readonly StudioModelHost _host;
    private readonly StudioWorkService _work;
    private readonly StudioDeviceAccess _device;
    private readonly WorkChatEntitlementService _workChatLimits;
    private readonly ShareStore _shares;
    private readonly GuestToolPolicyStore _guestTools;
    private readonly StudioPluginService _plugins;
    private readonly ThemeService _theme;
    private readonly StudioA2uiService _a2ui;
    private readonly StudioSafetyService _safety;
    private readonly EmbeddedPluginHost _embedded;
    private readonly ModelToolPermissionStore _modelTools;
    private readonly ToolIoGate _ioGate;
    private ChatSessionStore _store;
    private ChatSessionStore _projectStore;
    private readonly ChatSessionStore _chatStore;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IChatSession? _session;
    private LoadedStudioModel? _loaded;
#if SHARPMIND_AUDIO
    private SpeechModel? _speechModel;
    private string? _speechModelKey;
    private SpeechCapabilities? _speechCaps;
    private IReadOnlyList<string>? _ttsVoiceOptions;
    private string? _ttsRuntimeSummary;
    private string? _speechArchitecture;
    private bool? _supportsAudio;
    private bool? _supportsTts;
    private bool? _isTtsModel;
    private bool? _isAudioModel;
#endif
#if SHARPMIND_SOURCE
    private bool? _supportsVision;
#endif
    private readonly SemaphoreSlim _audioGate = new(1, 1);
    private CancellationTokenSource? _streamCts;
    private ChatSessionDocument? _document;
    private ResolvedInference? _resolved;
    private ModelDescriptor? _model;
    private string _status = "Choose a model to start chatting.";
    private string? _error;
    private string? _cacheWarning;
    private bool _streaming;
    private bool _loading;
    private bool _a2uiActionInFlight;
    private double? _loadProgress;
    private string? _loadDetail;
    private CancellationTokenSource? _loadCts;

    public StudioChatService(
        StudioWorkspaceService workspace,
        ModelCatalogService catalog,
        InferenceSettingsService inference,
        OpenRouterSettingsService openRouter,
        OpenRouterChatBackend openRouterBackend,
        ComputeProviderService compute,
        ComputeActivityService activity,
        ComputeChatBackend computeBackend,
        StudioModelHost host,
        StudioWorkService work,
        StudioAgentService agents,
        StudioAgentRunner agentRunner,
        StudioDeviceAccess device,
        WorkChatEntitlementService workChatLimits,
        ShareStore shares,
        GuestToolPolicyStore guestTools,
        StudioPluginService plugins,
        ThemeService theme,
        StudioA2uiService a2ui,
        StudioSafetyService safety,
        EmbeddedPluginHost embedded,
        ModelToolPermissionStore modelTools,
        ToolIoGate gate)
    {
        _workspace = workspace;
        _catalog = catalog;
        _inference = inference;
        _agents = agents;
        _agentRunner = agentRunner;
        _openRouter = openRouter;
        _openRouterBackend = openRouterBackend;
        _compute = compute;
        _computeBackend = computeBackend;
        _activity = activity;
        _host = host;
        _work = work;
        _device = device;
        _workChatLimits = workChatLimits;
        _shares = shares;
        _guestTools = guestTools;
        _plugins = plugins;
        _theme = theme;
        _a2ui = a2ui;
        _safety = safety;
        _embedded = embedded;
        _modelTools = modelTools;
        _ioGate = gate;
        _store = new ChatSessionStore(workspace.Project.ChatsDirectory);
        _projectStore = _store;
        // Chat is global: it always lives in the default project, never in the
        // work project that happens to be open.
        string defaultRoot = workspace.Projects
            .FirstOrDefault(project => project.IsDefault)?.Path ?? workspace.Project.Root;
        _chatStore = new ChatSessionStore(Path.Combine(defaultRoot, "chats"));
        _work.AgentToolExecutor = ExecuteAgentToolAsync;
    }

    public event Action? Changed;

    public ChatSessionDocument? Document => _document;
    public ModelDescriptor? Model => _model;
    public ResolvedInference? Resolved => _resolved;
    public bool IsStreaming => _streaming;
    public bool IsLoading => _loading;
    public bool IsA2uiActionInFlight => _a2uiActionInFlight;
    public bool IsOpenRouter => string.Equals(_document?.Provider, "openrouter", StringComparison.OrdinalIgnoreCase);
    public bool IsCompute => string.Equals(_document?.Provider, "compute", StringComparison.OrdinalIgnoreCase);
    public bool IsRemote => IsOpenRouter || IsCompute;
#if SHARPMIND_AUDIO
    public bool SupportsAudio => _supportsAudio ??= ComputeSupportsAudio();
    public bool SupportsTts => _supportsTts ??= ComputeSupportsTts();
#else
    public bool SupportsAudio => false;
    public bool SupportsTts => false;
#endif
    /// <summary>Latest structured transcription (text, words, segments, language, speech flag).</summary>
    public TranscriptionResult? LastTranscription { get; private set; }

    /// <summary>True when the selected speech model supports cache-aware streaming.</summary>
    public bool SupportsSpeechStreaming =>
#if SHARPMIND_AUDIO
        InspectSelectedSpeech()?.Streaming == true;
#else
        false;
#endif

    /// <summary>Warning when the optional VAD sidecar used by speech models is missing.</summary>
    public string? SpeechDiagnostic
    {
        get
        {
#if SHARPMIND_AUDIO
            if (IsRemote || _model is null) return null;
            SpeechCapabilities? caps = InspectSelectedSpeech();
            if (caps is null) return null;
            return SpeechAssets.Diagnostic(_model.Path, caps.ProjectorPath);
#else
            return null;
#endif
        }
    }
    /// <summary>Voices offered by the selected model's speech projector.</summary>
    public IReadOnlyList<string> TtsVoiceOptions => _ttsVoiceOptions ??= ComputeTtsVoiceOptions();

    /// <summary>
    /// One-line description of the speech path the selected model will use, so the
    /// runtime, sample rate and projector are unambiguous before synthesizing.
    /// </summary>
    public string TtsRuntimeSummary => _ttsRuntimeSummary ??= ComputeTtsRuntimeSummary();

    private string ComputeTtsRuntimeSummary()
    {
#if SHARPMIND_AUDIO
        if (IsRemote) return "remote model - local speech unavailable";
        if (_model is null) return "no model selected";
        SpeechCapabilities? caps = InspectSelectedSpeech();
        if (caps is null) return "no speech projector (mmproj) found";
        string kind = caps.Kind switch
        {
            SpeechModelKind.Asr => "ASR",
            SpeechModelKind.AudioLlmAsr => "Audio LLM ASR",
            SpeechModelKind.Tts => "TTS",
            _ => caps.Kind.ToString(),
        };
        string rate = (caps.SampleRate / 1000.0).ToString("0.#") + " kHz";
        string projector = string.IsNullOrWhiteSpace(caps.ProjectorPath)
            ? "built-in"
            : Path.GetFileName(caps.ProjectorPath);
        string voices = caps.Kind == SpeechModelKind.Tts && caps.Voices.Count > 0
            ? " - voices: " + string.Join(", ", caps.Voices)
            : "";
        string streaming = caps.Streaming ? " - streaming" : "";
        string words = caps.WordTimestamps ? " - word timestamps" : "";
        string context = caps.ContextBiasing ? " - context biasing" : "";
        return $"{kind} - {rate} - {projector}{voices}{streaming}{words}{context}";
#else
        return "speech unavailable";
#endif
    }

    /// <summary>The first (and default) voice of the selected model.</summary>
    public string DefaultTtsVoice => TtsVoiceOptions.Count > 0 ? TtsVoiceOptions[0] : "female";

    private IReadOnlyList<string> ComputeTtsVoiceOptions() =>
        IsRemote || _model is null
            ? ["female", "male"]
            : TtsVoiceOptionsFor(_model.Path, ResolveSpeechArchitecture());

    /// <summary>True when the selected speech runtime is ZONOS3.</summary>
    private bool IsZonosRuntime
    {
        get
        {
#if SHARPMIND_AUDIO
            if (InspectSelectedSpeech() is { Kind: SpeechModelKind.Tts } caps && caps.ProjectorPath is { } path)
            {
                try { if (Zonos3TtsRuntime.IsTtsProjector(path)) return true; }
                catch { }
            }
            return IsZonos(ResolveSpeechArchitecture());
#else
            return false;
#endif
        }
    }

    /// <summary>Effective frame budget when the override is blank.</summary>
    public int DefaultTtsMaxFrames => IsZonosRuntime ? 256 : 128;

    /// <summary>Effective sampling temperature when the override is blank.</summary>
    public float DefaultTtsTemperature => IsZonosRuntime ? 0.75f : 1.0f;

    /// <summary>Frame duration in milliseconds (ZONOS3 is 67 ms, LFM3 80 ms).</summary>
    public int TtsFrameMilliseconds => IsZonosRuntime ? 67 : 80;

    /// <summary>Language and top-k are LFM3-only settings.</summary>
    public bool TtsUsesLfmOptions => !IsZonosRuntime && !IsRemote;
#if SHARPMIND_SOURCE
    public bool SupportsVision => _supportsVision ??= ComputeSupportsVision();
#else
    public bool SupportsVision => false;
#endif
    public string? ComputeProviderId => IsCompute ? _document?.RemoteProvider : null;
    public string? RemoteProviderId => IsCompute
        ? null
        : IsOpenRouter
            ? RemoteProviders.NormalizeId(_document?.RemoteProvider)
            : null;
    public string? RemoteProviderName => IsCompute
        ? _compute.Find(_document?.RemoteProvider)?.Name ?? "SharpMind Compute"
        : IsOpenRouter
            ? RemoteProviders.Find(_document?.RemoteProvider).Name
            : null;
    public bool IsWorkMode => string.Equals(_document?.Mode, "work", StringComparison.OrdinalIgnoreCase);
    public bool IsChatActive => (_loading || _streaming) && !IsWorkMode;
    public bool IsWorkActive => (_loading || _streaming) && IsWorkMode;
    public double? LoadProgress => _loadProgress;
    public string? LoadDetail => _loadDetail;
    public bool IsOpen => _document is not null;
    public string? RemoteModel => _document?.RemoteModel;
    public bool OpenRouterConfigured => _openRouter.IsConfiguredFor(
        IsOpenRouter ? _document?.RemoteProvider : null);
    public string Status => _status;
    public string? Error => _error;
    public string? CacheWarning => _cacheWarning;
    public double? LastTokensPerSecond => _document?.LastTokensPerSecond;
    public decimal? LastCost => _document?.LastCost;
    public string? LastCostCurrency => _document?.LastCostCurrency;
    public int? LastPromptTokens => _document?.LastPromptTokens;
    public int? LastCompletionTokens => _document?.LastCompletionTokens;

#if SHARPMIND_AUDIO
    private SpeechCapabilities? InspectSelectedSpeech()
    {
        if (IsRemote || _model is null) return null;
        return _speechCaps ??= SpeechAssets.Inspect(_model.Path);
    }

    private static SpeechCapabilities? InspectSpeech(string? modelPath) =>
        SpeechAssets.Inspect(modelPath);

    private string? ResolveSpeechArchitecture()
    {
        if (_loaded is not null && !string.IsNullOrWhiteSpace(_loaded.Config.Architecture))
            return _loaded.Config.Architecture;
        if (!string.IsNullOrWhiteSpace(_model?.Architecture))
            return _model.Architecture;
        if (_speechArchitecture is not null || _model is null) return _speechArchitecture;
        try
        {
            var meta = SharpMind.Model.Format.GgufLoader.LoadMeta(_model.Path);
            _speechArchitecture = SharpMind.Model.Format.GgufLoader.LoadConfig(meta)?.Architecture;
        }
        catch
        {
            // A missing or locked file leaves the architecture unknown.
        }
        return _speechArchitecture;
    }

    private void InvalidateTtsResolution()
    {
        _ttsRuntimeSummary = null;
        _speechArchitecture = null;
        _speechCaps = null;
#if SHARPMIND_AUDIO
        _ttsVoiceOptions = null;
        _supportsTts = null;
        _supportsAudio = null;
        _isTtsModel = null;
        _isAudioModel = null;
#endif
    }

    private static bool IsZonos(string? architecture) =>
        architecture?.StartsWith("zonos3", StringComparison.OrdinalIgnoreCase) == true;

    private bool ComputeSupportsAudio()
    {
        SpeechCapabilities? caps = InspectSelectedSpeech();
        return caps is not null && caps.Kind != SpeechModelKind.Tts;
    }

    private bool ComputeSupportsTts()
    {
        SpeechCapabilities? caps = InspectSelectedSpeech();
        return caps is not null && caps.Kind == SpeechModelKind.Tts;
    }

    public bool SupportsAudioFor(string? modelPath)
    {
        SpeechCapabilities? caps = InspectSpeech(modelPath);
        return caps is not null && caps.Kind != SpeechModelKind.Tts;
    }

    public bool SupportsTtsFor(string? modelPath, string? architecture = null)
    {
        SpeechCapabilities? caps = InspectSpeech(modelPath);
        return caps is not null && caps.Kind == SpeechModelKind.Tts;
    }

    public IReadOnlyList<string> TtsVoiceOptionsFor(string? modelPath, string? architecture = null)
    {
        SpeechCapabilities? caps = InspectSpeech(modelPath);
        if (caps is { Kind: SpeechModelKind.Tts, Voices.Count: > 0 })
            return caps.Voices;
        return ["female", "male"];
    }

    private bool IsTtsModel() => _isTtsModel ??= InspectSelectedSpeech()?.Kind == SpeechModelKind.Tts;

    private bool IsAudioModel() => _isAudioModel ??=
        InspectSelectedSpeech() is { Kind: not SpeechModelKind.Tts };
#endif
#if SHARPMIND_SOURCE
    private bool ComputeSupportsVision()
    {
        if (IsRemote || _model is null) return false;
        return Lfm3VlRuntime.FindProjector(_model.Path) is not null;
    }

    /// <summary>
    /// True when the model path has an LFM3-VL projector. The welcome composer
    /// uses this before NewChatAsync has created the document.
    /// </summary>
    public bool SupportsVisionFor(string? modelPath)
    {
        if (string.IsNullOrWhiteSpace(modelPath)) return false;
        return Lfm3VlRuntime.FindProjector(modelPath) is not null;
    }
#endif

    /// <summary>
    /// Transcribes a WAV artifact with SpeechModel (conformer ASR, audio-LLM ASR
    /// such as Qwen3-ASR, with VAD and structured results). The old string API
    /// remains for existing callers.
    /// </summary>
    public async Task<string> TranscribeAsync(
        ChatArtifact artifact,
        string language = "English",
        CancellationToken cancellationToken = default)
    {
        TranscriptionResult result = await TranscribeResultAsync(
            artifact, BuildAsrOptions(language), cancellationToken)
            .ConfigureAwait(false);
        return result.Text;
    }

    private AsrOptions BuildAsrOptions(string? language)
    {
        string? chosen = language;
        string? configured = _resolved?.AsrLanguage ?? _document?.Overrides.AsrLanguage;
        if (string.IsNullOrWhiteSpace(chosen) ||
            (string.Equals(chosen, "English", StringComparison.OrdinalIgnoreCase) &&
             !string.IsNullOrWhiteSpace(configured)))
        {
            chosen = configured;
        }

        return new AsrOptions
        {
            Language = string.IsNullOrWhiteSpace(chosen) ? "English" : chosen!,
            Context = _resolved?.AsrContext ?? _document?.Overrides.AsrContext,
            Vad = _resolved?.AsrVad ?? _document?.Overrides.AsrVad ?? true,
            WordTimestamps = _resolved?.AsrWordTimestamps
                ?? _document?.Overrides.AsrWordTimestamps ?? true,
        };
    }

    /// <summary>
    /// Structured transcription: returns Text, Words, Segments, Language and
    /// IsSpeech. VAD is on by default; pass options to tune it or pass
    /// Vad = false for the pre-1.1.4 path.
    /// </summary>
    public async Task<TranscriptionResult> TranscribeResultAsync(
        ChatArtifact artifact,
        AsrOptions? options = null,
        CancellationToken cancellationToken = default)
    {
#if SHARPMIND_AUDIO
        ArgumentNullException.ThrowIfNull(artifact);
        if (IsRemote || _model is null)
            throw new InvalidOperationException("Load a local speech model before transcribing.");
        await _audioGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            SpeechModel speech = await EnsureSpeechModelAsync(tts: false, cancellationToken)
                .ConfigureAwait(false);
            SpeechCapabilities caps = speech.Capabilities;
            AsrOptions opts = options ?? BuildAsrOptions(null);
            if (!caps.WordTimestamps) opts = opts with { WordTimestamps = false };
            if (string.Equals(opts.Language, "English", StringComparison.OrdinalIgnoreCase)
                && caps.Languages.Count > 0
                && !caps.Languages.Any(code => code.Equals("English", StringComparison.OrdinalIgnoreCase))
                && caps.Languages.Any(code => code.Equals("en", StringComparison.OrdinalIgnoreCase)))
            {
                opts = opts with { Language = "en" };
            }

            _status = "Transcribing audio...";
            _error = null;
            Notify();
            TranscriptionResult result = await Task.Run(
                () => speech.TranscribeWav(artifact.Content, opts), cancellationToken)
                .ConfigureAwait(false);
            LastTranscription = result;
            _status = !result.IsSpeech || string.IsNullOrWhiteSpace(result.Text)
                ? "No speech detected."
                : "Transcript ready.";
            return result;
        }
        catch (OperationCanceledException)
        {
            _error = null;
            _status = "Stopped.";
            throw;
        }
        catch (Exception ex)
        {
            _error = $"{ex.GetType().Name}: {ex.Message}";
            _status = "Could not transcribe audio.";
            throw;
        }
        finally
        {
            _audioGate.Release();
            Notify();
        }
#else
        await Task.CompletedTask;
        throw new NotSupportedException(
            "Audio transcription needs the SharpMind source build (the sibling repository).");
#endif
    }
    /// <summary>
    /// Synthesizes text with SpeechModel's TTS runtime (ZONOS3 or LFM3-Audio),
    /// caching the opened speech model until the selected model is released.
    /// </summary>
    public async Task<ChatArtifact> SynthesizeAsync(
        string text,
        string? fileName = null,
        CancellationToken cancellationToken = default,
        InferenceOverrides? speechOverrides = null)
    {
#if SHARPMIND_AUDIO
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (IsRemote || _model is null)
            throw new InvalidOperationException("Load a local speech model before synthesizing speech.");

        await _audioGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        ITtsRuntime? runtime = null;
        try
        {
            SpeechModel speech = await EnsureSpeechModelAsync(tts: true, cancellationToken)
                .ConfigureAwait(false);
            runtime = speech.Tts;
            ApplyTtsOptions(runtime, speechOverrides);
            runtime.FrameSampled = (index, _) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                _status = $"Synthesizing speech... frame {index}";
                Notify();
            };
            runtime.EndOfSpeech = (index, _) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                _status = $"Synthesizing speech... {index} frames";
                Notify();
            };
            _status = "Synthesizing speech...";
            _error = null;
            Notify();

            float[] audio = await Task.Run(
                () => runtime.Synthesize(text, cancellationToken), cancellationToken)
                .ConfigureAwait(false);

            if (audio.Length == 0)
                throw new InvalidOperationException("The model produced no speech for this text.");

            using var buffer = new MemoryStream();
            WavFile.Write(buffer, audio, speech.SampleRate);
            _status = "Speech ready.";
            return new ChatArtifact
            {
                Type = "audio",
                FileName = fileName ?? "speech.wav",
                Content = buffer.ToArray(),
            };
        }
        catch (OperationCanceledException)
        {
            _error = null;
            _status = "Stopped.";
            throw;
        }
        catch (Exception ex)
        {
            _error = $"{ex.GetType().Name}: {ex.Message}";
            _status = "Could not synthesize speech.";
            throw;
        }
        finally
        {
            if (runtime is not null)
            {
                runtime.FrameSampled = null;
                runtime.EndOfSpeech = null;
            }
            _audioGate.Release();
            Notify();
        }
#else
        await Task.CompletedTask;
        throw new NotSupportedException(
            "Speech synthesis needs the SharpMind source build (the sibling repository).");
#endif
    }

#if SHARPMIND_AUDIO
    private async Task<SpeechModel> EnsureSpeechModelAsync(bool tts, CancellationToken cancellationToken)
    {
        if (IsRemote || _model is null)
            throw new InvalidOperationException("Load a local speech model first.");
        string path = _model.Path;
        if (_speechModel is not null && string.Equals(_speechModelKey, path, StringComparison.OrdinalIgnoreCase))
            return _speechModel;

        SpeechCapabilities caps = await Task.Run(() => SpeechModel.Inspect(path), cancellationToken)
            .ConfigureAwait(false);
        if (tts && caps.Kind != SpeechModelKind.Tts)
            throw new NotSupportedException("This model has no native speech-output path.");
        if (!tts && caps.Kind == SpeechModelKind.Tts)
            throw new NotSupportedException(
                "This model is a speech-output model; use a speech-to-text model to transcribe audio.");

        SpeechModel opened = await Task.Run(
            () => SpeechModel.Open(path, null, new SpeechOpenOptions { QuantizedResident = true }),
            cancellationToken).ConfigureAwait(false);
        _speechModel?.Dispose();
        _speechModel = opened;
        _speechModelKey = path;
        _speechCaps = opened.Capabilities;
        return opened;
    }
#endif

#if SHARPMIND_AUDIO
    /// <summary>Applies the chat's speech overrides to the cached TTS runtime.</summary>
    private void ApplyTtsOptions(ITtsRuntime runtime, InferenceOverrides? speechOverrides = null)
    {
        InferenceOverrides overrides = speechOverrides ?? _document?.Overrides ?? new InferenceOverrides();
        bool zonos3 = runtime is Zonos3TtsRuntime;
        runtime.MaxFrames = Math.Clamp(
            overrides.TtsMaxFrames ?? 128, 1, zonos3 ? 1024 : 512);
        runtime.Temperature = overrides.TtsTemperature is { } temperature
            ? Math.Clamp(temperature, 0.1f, 3f)
            : (zonos3 ? 0.75f : 1.0f);

        if (runtime is Lfm3TtsRuntime lfm)
        {
            lfm.Voice = string.IsNullOrWhiteSpace(overrides.TtsVoice) ? "female" : overrides.TtsVoice!;
            lfm.Language = string.IsNullOrWhiteSpace(overrides.TtsLanguage)
                ? "American English"
                : overrides.TtsLanguage!;
            lfm.TopK = Math.Clamp(overrides.TtsTopK ?? 128, 1, 1024);
            lfm.Seed = overrides.TtsSeed;
        }
        else if (runtime is Zonos3TtsRuntime z3)
        {
            string? requested = overrides.TtsVoice;
            z3.Voice = !string.IsNullOrWhiteSpace(requested) && z3.Voices.Contains(requested)
                ? requested
                : Zonos3TtsRuntime.DefaultVoice;
            z3.Seed = overrides.TtsSeed;
        }
    }
#endif

    private static bool HasAudioArtifact(IReadOnlyList<ChatArtifact>? artifacts) =>
        artifacts?.Any(item =>
            item.Type.Contains("audio", StringComparison.OrdinalIgnoreCase)) == true;

    /// <summary>
    /// Audio in, text out: the transcription becomes the assistant reply, and the
    /// attached audio stays on the user message for playback.
    /// </summary>
    private Task SendTranscriptionTurnAsync(
        string typedText, string transcript, IReadOnlyList<ChatArtifact>? artifacts)
    {
        ChatSessionDocument document = _document!;
        _error = null;
        ChatMessage user = ChatMessage.User(
            string.IsNullOrWhiteSpace(typedText) ? "Audio" : typedText.Trim(), "You");
        user.Artifacts = artifacts?.ToArray();
        document.Messages.Add(user);
        document.Messages.Add(ChatMessage.Agent(transcript.Trim()));
        _status = "Transcribed.";
        _store.Save(document);
        Notify();
        return Task.CompletedTask;
    }

    /// <summary>
    /// A text prompt on a speech model is a text-to-speech request: the user's words are
    /// synthesized into the assistant's audio artifact, with no text reply and no
    /// manual Speak step.
    /// </summary>
    private async Task SendSpeechTurnAsync(string text, IReadOnlyList<ChatArtifact>? artifacts)
    {
        string speech = SpeechText.ToSpeech(text);
        if (speech.Length == 0)
        {
            _error = "Nothing to synthesize: the message has no speakable text.";
            _status = "Enter some words to generate audio.";
            Notify();
            return;
        }

        if (_model is null)
        {
            _error = "Load a local speech model before generating speech.";
            _status = "No audio model is loaded.";
            Notify();
            return;
        }

        ChatSessionDocument document = _document!;
        _streaming = true;
        _error = null;
        _status = "Synthesizing speech...";
        _streamCts = new CancellationTokenSource();

        ChatMessage userMessage = ChatMessage.User(text, "You");
        userMessage.Artifacts = artifacts?.ToArray();
        document.Messages.Add(userMessage);
        ChatMessage assistant = ChatMessage.Agent(
            "", StudioAgentNaming.ForTemperature(_document?.Overrides.Temperature));
        document.Messages.Add(assistant);
        Notify();
        await Task.Yield();

        try
        {
            ChatArtifact audio = await SynthesizeAsync(
                speech, $"speech-{DateTime.Now:HHmmss}.wav", _streamCts.Token)
                .ConfigureAwait(false);
            assistant.Artifacts = [audio];
            _status = "Audio ready.";
        }
        catch (OperationCanceledException)
        {
            _status = "Stopped.";
        }
        catch (Exception ex)
        {
            _error = $"{ex.GetType().Name}: {ex.Message}";
            _status = "Could not synthesize speech.";
        }
        finally
        {
            _streamCts?.Dispose();
            _streamCts = null;
            _streaming = false;
            _store.Save(document);
            Notify();
        }
    }

    /// <summary>Synthesizes a reply and attaches the WAV artifact to the message.</summary>
    public async Task<ChatArtifact?> SpeakAsync(ChatMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.Role is not (ChatRole.Agent or ChatRole.User)) return null;
        if (string.IsNullOrWhiteSpace(message.Content)) return null;
        string speech = SpeechText.ToSpeech(message.Content);
        if (speech.Length == 0) return null;
        string fileName = $"speech-{DateTime.Now:HHmmss}.wav";
        ChatArtifact artifact = await SynthesizeAsync(speech, fileName, cancellationToken).ConfigureAwait(false);
        message.Artifacts = [.. (message.Artifacts ?? []), artifact];
        if (_document is not null) _store.Save(_document);
        Notify();
        return artifact;
    }



    public int? LastToolCalls => _document?.LastToolCalls;
    public string? PendingPrompt { get; set; }

    /// <summary>Attachments for the first turn of a chat started from the welcome composer.</summary>
    public IReadOnlyList<ChatArtifact> PendingArtifacts { get; set; } = [];

    public IReadOnlyList<ChatSessionSummary> Sessions => _store.List();

    /// <summary>Full-text search across saved chat/work sessions.</summary>
    public IReadOnlyList<ChatSessionSummary> SearchSessions(string query) =>
        _store.Search(query);

    public string? TakePendingPrompt()
    {
        string? prompt = PendingPrompt;
        PendingPrompt = null;
        return prompt;
    }

    public IReadOnlyList<ChatArtifact> TakePendingArtifacts()
    {
        IReadOnlyList<ChatArtifact> artifacts = PendingArtifacts;
        PendingArtifacts = [];
        return artifacts;
    }
    public IReadOnlyList<ChatMessage> DisplayMessages =>
        ChatTranscriptFilter.Visible(_document?.Messages ?? [], _streaming);

    public async Task NewChatAsync(ModelDescriptor model, string? systemPrompt, InferenceOverrides? overrides = null, string mode = "chat", string? tunePreset = null, string? tuneTarget = null)
    {
        if (!CanGuestCreate(mode, out string createError))
        {
            _error = createError;
            _status = "Choose a conversation from the sidebar.";
            Notify();
            return;
        }

        if (!CanCreateWorkChat(mode, out string? workError))
        {
            _error = workError;
            _status = "Choose a conversation from the sidebar.";
            Notify();
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            EndSession();
            _document = _store.Create(
                model.Path, model.Family.Id, model.Family.DisplayName,
                typeof(IChatSession).Assembly.GetName().Version?.ToString(), systemPrompt, mode, tunePreset, tuneTarget,
                _device.IsGuest ? _device.GuestAccountId : null);
            _document.Overrides = overrides ?? new InferenceOverrides();
            _document.Messages = [];
            if (!string.IsNullOrWhiteSpace(systemPrompt))
                _document.Messages.Add(ChatMessage.System(systemPrompt.Trim()));
            _model = model;
            _resolved = ResolveInference(model.Family.Id, model.Path, _document.Overrides);
            _error = null;
            _status = "Ready.";
            _cacheWarning = null;
            await _theme.SetLastRemoteProviderAsync(null).ConfigureAwait(false);
            Notify();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Starts a chat backed by a remote provider. No local weights are loaded;
    /// the document keeps the same transcript/history shape as a local chat.
    /// </summary>
    public async Task NewRemoteChatAsync(
        string modelId,
        string? systemPrompt,
        string mode = "chat",
        InferenceOverrides? overrides = null,
        string? providerId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);

        if (!CanGuestCreate(mode, out string createError))
        {
            _error = createError;
            _status = "Choose a conversation from the sidebar.";
            Notify();
            return;
        }

        if (!CanCreateWorkChat(mode, out string? workError))
        {
            _error = workError;
            _status = "Choose a conversation from the sidebar.";
            Notify();
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            RemoteProviderPreset preset = RemoteProviders.Find(providerId);
            EndSession();
            _document = _store.CreateRemote(
                modelId.Trim(), systemPrompt, mode, preset.Id,
                _device.IsGuest ? _device.GuestAccountId : null);
            _document.Overrides = overrides ?? new InferenceOverrides();
            _model = null;
            _resolved = null;
            _error = null;
            _status = $"Ready ({preset.Name}).";
            _cacheWarning = null;
            _openRouter.RememberModelFor(preset.Id, modelId);
            _openRouter.SetDefaultModelFor(preset.Id, modelId.Trim());
            await _theme.SetLastRemoteProviderAsync(preset.Id).ConfigureAwait(false);
            Notify();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Switches an open local chat to another local model. The transcript,
    /// system prompt and mode stay; the session is rebuilt and the next turn
    /// loads the new weights and re-prefills the history.
    /// </summary>
    public async Task SwitchLocalModelAsync(
        ModelDescriptor model,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_document is null || _streaming || _loading) return;
            if (!string.Equals(_document.Provider, "local", StringComparison.OrdinalIgnoreCase))
                return;

            EndSession();
            TuneTarget target = string.Equals(
                _document.Mode, "work", StringComparison.OrdinalIgnoreCase)
                ? TuneTarget.Work
                : TuneTarget.Chat;
            TuneProfile? tune = _inference.TuneProfile(model.Path, target, TunePreset.Balanced);

            _document.ModelPath = model.Path;
            _document.FamilyId = model.Family.Id;
            _document.FamilyName = model.Family.DisplayName;
            _document.ModelFingerprint = TuneFingerprint.ForModel(model.Path);
            _document.Overrides = tune?.Overrides ?? new InferenceOverrides();
            _document.TunePreset = tune is null ? null : TunePreset.Balanced.ToString();
            _document.TuneTarget = tune is null ? null : target.ToString();
            _document.LastCost = null;
            _document.LastCostCurrency = null;
            _document.LastTokensPerSecond = null;

            _model = model;
            _resolved = ResolveInference(model.Family.Id, model.Path, _document.Overrides);
#if SHARPMIND_AUDIO
            _supportsAudio = null;
            _supportsTts = null;
            InvalidateTtsResolution();
            _isTtsModel = null;
            _isAudioModel = null;
#endif
#if SHARPMIND_SOURCE
            _supportsVision = null;
#endif
            _error = null;
            _status = "Ready.";
            _cacheWarning = null;
            _store.Save(_document);
            Notify();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Switches an open remote chat to another model on the same provider or
    /// Compute host. The next turn uses the new model id; no weights reload.
    /// </summary>
    public async Task SwitchRemoteModelAsync(
        string modelId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_document is null || _streaming || _loading || !IsRemote) return;

            string clean = modelId.Trim();
            _document.RemoteModel = clean;

            if (IsOpenRouter)
            {
                string providerId = RemoteProviders.NormalizeId(_document.RemoteProvider);
                _openRouter.RememberModelFor(providerId, clean);
                _openRouter.SetDefaultModelFor(providerId, clean);
            }
            else if (IsCompute && _document.RemoteProvider is { } hostId)
            {
                _compute.RememberModel(hostId, clean);
            }

            _document.LastCost = null;
            _document.LastCostCurrency = null;
            _document.LastTokensPerSecond = null;
            _error = null;
            _status = "Ready.";
            _store.Save(_document);
            Notify();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Moves an open chat to another provider source without clearing the
    /// transcript. <paramref name="source"/> is "local", "openrouter" or
    /// "compute"; a remote router still uses the openrouter backend.
    /// </summary>
    public async Task<bool> SwitchSourceAsync(
        string source,
        string? modelId,
        string? providerId = null,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_document is null || _streaming || _loading) return false;
            EndSession();
            _error = null;
            _cacheWarning = null;
            _document.UpdatedUtc = DateTimeOffset.UtcNow;
            _document.LastCost = null;
            _document.LastCostCurrency = null;
            _document.LastTokensPerSecond = null;
            _document.LastPromptTokens = null;
            _document.LastCompletionTokens = null;
            _document.LastToolCalls = null;

            if (string.Equals(source, "local", StringComparison.OrdinalIgnoreCase))
            {
                ModelDescriptor? model = _catalog.Find(modelId);
                if (model is null)
                {
                    _error = "That local model was not found.";
                    return false;
                }

                TuneTarget target = string.Equals(
                    _document.Mode, "work", StringComparison.OrdinalIgnoreCase)
                    ? TuneTarget.Work
                    : TuneTarget.Chat;
                TuneProfile? tune = _inference.TuneProfile(
                    model.Path, target, TunePreset.Balanced);
                InferenceOverrides previous = _document.Overrides;

                _document.Provider = "local";
                _document.ModelPath = model.Path;
                _document.RemoteModel = null;
                _document.RemoteProvider = null;
                _document.FamilyId = model.Family.Id;
                _document.FamilyName = model.Family.DisplayName;
                _document.ModelFingerprint = TuneFingerprint.ForModel(model.Path);
                _document.Overrides = (tune?.Overrides ?? new InferenceOverrides()) with
                {
                    TtsVoice = previous.TtsVoice,
                    TtsLanguage = previous.TtsLanguage,
                    TtsMaxFrames = previous.TtsMaxFrames,
                    TtsTemperature = previous.TtsTemperature,
                    TtsTopK = previous.TtsTopK,
                    TtsSeed = previous.TtsSeed,
                };
                _document.TunePreset = tune is null ? null : TunePreset.Balanced.ToString();
                _document.TuneTarget = tune is null ? null : target.ToString();

                _model = model;
                _resolved = ResolveInference(model.Family.Id, model.Path, _document.Overrides);
                await _theme.SetLastRemoteProviderAsync(null).ConfigureAwait(false);
                _status = "Ready.";
            }
            else if (string.Equals(source, "compute", StringComparison.OrdinalIgnoreCase))
            {
                ComputeProvider? host = _compute.Resolve(providerId)
                    ?? throw new InvalidOperationException("The Compute host was not found.");
                string model = string.IsNullOrWhiteSpace(modelId)
                    ? host.DefaultModel ?? host.Models.FirstOrDefault() ?? ""
                    : modelId.Trim();

                _document.Provider = "compute";
                _document.ModelPath = "compute";
                _document.RemoteProvider = host.Id;
                _document.RemoteModel = model;
                _document.FamilyId = host.Id;
                _document.FamilyName = host.Name;
                _document.ModelFingerprint = null;
                _document.TunePreset = null;
                _document.TuneTarget = null;

                _model = null;
                _resolved = null;
                if (model.Length > 0)
                    _compute.RememberModel(host.Id, model);
                await _theme.SetLastRemoteProviderAsync(null).ConfigureAwait(false);
                _status = model.Length > 0
                    ? $"Ready ({host.Name})."
                    : $"{host.Name} has no models yet. Add one in Settings.";
            }
            else
            {
                RemoteProviderPreset preset = RemoteProviders.Find(providerId ?? source);
                string model = modelId?.Trim() ?? "";
                if (model.Length == 0)
                {
                    _error = $"Choose a {preset.Name} model first.";
                    return false;
                }

                _document.Provider = "openrouter";
                _document.ModelPath = "openrouter";
                _document.RemoteProvider = preset.Id;
                _document.RemoteModel = model;
                _document.FamilyId = preset.Id;
                _document.FamilyName = preset.Name;
                _document.ModelFingerprint = null;
                _document.TunePreset = null;
                _document.TuneTarget = null;

                _model = null;
                _resolved = null;
                _openRouter.RememberModelFor(preset.Id, model);
                _openRouter.SetDefaultModelFor(preset.Id, model);
                await _theme.SetLastRemoteProviderAsync(preset.Id).ConfigureAwait(false);
                _status = $"Ready ({preset.Name}).";
            }

            _store.Save(_document);
            Notify();
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Starts a chat backed by a SharpMind Compute host. The host streams an
    /// OpenAI-compatible completion; no local weights are loaded.
    /// </summary>
    public async Task NewComputeChatAsync(
        string providerId,
        string modelId,
        string? systemPrompt,
        string mode = "chat",
        InferenceOverrides? overrides = null)
    {
        ComputeProvider provider = _compute.Resolve(providerId)
            ?? throw new InvalidOperationException("The Compute host was not found.");

        string model = string.IsNullOrWhiteSpace(modelId)
            ? provider.DefaultModel ?? provider.Models.FirstOrDefault() ?? ""
            : modelId.Trim();
        if (string.IsNullOrWhiteSpace(model))
        {
            throw new InvalidOperationException(
                "The Compute host has no model yet. Add one in Settings → Providers.");
        }

        if (!CanGuestCreate(mode, out string createError))
        {
            _error = createError;
            _status = "Choose a conversation from the sidebar.";
            Notify();
            return;
        }

        if (!CanCreateWorkChat(mode, out string? workError))
        {
            _error = workError;
            _status = "Choose a conversation from the sidebar.";
            Notify();
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            EndSession();
            _document = _store.CreateCompute(
                provider.Id, provider.Name, model, systemPrompt, mode,
                _device.IsGuest ? _device.GuestAccountId : null);
            _document.Overrides = overrides ?? new InferenceOverrides();
            _model = null;
            _resolved = null;
            _error = null;
            _status = $"Ready ({provider.Name}).";
            _cacheWarning = null;
            _compute.RememberModel(provider.Id, model);
            await _theme.SetLastRemoteProviderAsync(null).ConfigureAwait(false);
            Notify();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task OpenAsync(string id)
    {
        if (_document?.Id.Equals(id, StringComparison.OrdinalIgnoreCase) == true)
            return;

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            EndSession();
            ChatSessionDocument document = _store.Open(id);
            if (!CanGuestAccess(document))
            {
                _error = "This conversation is not shared with you.";
                _status = "Choose a conversation from the sidebar.";
                return;
            }

            _document = document;
            if (string.Equals(document.Provider, "openrouter", StringComparison.OrdinalIgnoreCase))
            {
                _model = null;
                _resolved = null;
                _error = null;
                _status = "Ready (OpenRouter).";
                _cacheWarning = null;
                Notify();
                return;
            }

            if (string.Equals(document.Provider, "compute", StringComparison.OrdinalIgnoreCase))
            {
                _model = null;
                _resolved = null;
                _error = null;
                _status = $"Ready ({_compute.Find(document.RemoteProvider)?.Name ?? "Compute"}).";
                _cacheWarning = null;
                Notify();
                return;
            }

            _model = _catalog.Find(document.ModelPath)
                ?? throw new FileNotFoundException("The model for this chat was not found.", document.ModelPath);
            _resolved = ResolveInference(document.FamilyId, document.ModelPath, document.Overrides);
            _error = null;
            _status = "Ready.";
            _cacheWarning = null;
            Notify();
        }
        catch (Exception ex)
        {
            bool missingChat = ex is FileNotFoundException &&
                ex.Message.StartsWith("Chat '", StringComparison.Ordinal);
            _error = missingChat
                ? "That conversation is no longer available."
                : $"{ex.GetType().Name}: {ex.Message}";
            _status = missingChat
                ? "Choose another conversation."
                : "Could not open chat.";
            EndSession();
        }
        finally
        {
            _gate.Release();
            Notify();
        }
    }

    /// <summary>
    /// True for the owner, and for a guest only when the chat is shared with them directly,
    /// or it belongs to a Work project shared with them.
    /// </summary>
    private bool CanGuestAccess(ChatSessionDocument document)
    {
        if (!_device.IsGuest) return true;

        string guestId = _device.GuestAccountId;
        if (string.IsNullOrWhiteSpace(guestId)) return false;

        if (string.Equals(document.CreatedByGuestId, guestId, StringComparison.Ordinal))
            return true;

        IReadOnlyList<ShareEntry> grants = _shares.ForGuest(guestId);

        if (grants.Any(entry =>
            string.Equals(entry.ResourceKind, ShareKinds.Chat, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(entry.ResourceId, document.Id, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return string.Equals(document.Mode, "work", StringComparison.OrdinalIgnoreCase) &&
            grants.Any(entry =>
                string.Equals(entry.ResourceKind, ShareKinds.WorkProject, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(entry.ResourceId, _workspace.ProjectId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A guest may start a new Work chat only in a project the owner shared with them,
    /// and only when the owner allowed Work-create. Chat conversations are owner-only.
    /// </summary>
    private bool CanGuestCreate(string mode, out string error)
    {
        IReadOnlyList<ShareEntry> grants = _device.IsGuest
            ? _shares.ForGuest(_device.GuestAccountId)
            : [];

        return GuestConversationPolicy.CanStart(
            _device.IsGuest,
            mode,
            _device.AllowWorkCreate,
            _device.GuestAccountId,
            _workspace.ProjectId,
            grants,
            out error);
    }

    private bool CanCreateWorkChat(string mode, out string? error)
    {
        error = null;
        if (!string.Equals(mode, "work", StringComparison.OrdinalIgnoreCase))
            return true;

        WorkChatEntitlement entitlement = _workChatLimits.Get();
        if (entitlement.CanCreate)
            return true;

        error = entitlement.LimitMessage;
        return false;
    }

    private bool IsGuestCreator(string id)
    {
        if (!_device.IsGuest) return true;

        try
        {
            return string.Equals(
                _store.Open(id).CreatedByGuestId,
                _device.GuestAccountId,
                StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    public async Task SendAsync(string text, IReadOnlyList<ChatArtifact>? artifacts = null)
    {
        bool audioAttached = artifacts?.Any(item =>
            item.Type.Contains("audio", StringComparison.OrdinalIgnoreCase)) == true;
        bool audioOnly = string.IsNullOrWhiteSpace(text) &&
            audioAttached && !IsRemote && SupportsAudio;
        bool textContext = artifacts?.Any(item =>
            item.Type is "text" or "code" or "json") == true;
        if (string.IsNullOrWhiteSpace(text) && textContext)
            text = "Use the attached context.";
        if ((string.IsNullOrWhiteSpace(text) && !audioOnly) || _document is null || _streaming)
            return;

        if (_document is { } openDocument && !CanGuestAccess(openDocument))
        {
            _error = "This conversation is not shared with you.";
            _status = "Choose a conversation from the sidebar.";
            Notify();
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            string typedText = text;
            string? audioTranscript = null;
            if (IsRemote && artifacts is { Count: > 0 } &&
                artifacts.Any(item => item.Type.Contains("audio", StringComparison.OrdinalIgnoreCase)))
            {
                _error = "A remote provider cannot take an audio file. Attach text, or load a local audio model to transcribe it first.";
                _status = "Audio attachments need a local audio model.";
                Notify();
                return;
            }

            if (artifacts is { Count: > 0 } && SupportsAudio)
            {
                ChatArtifact? audio = artifacts.FirstOrDefault(
                    item => item.Type.Contains("audio", StringComparison.OrdinalIgnoreCase));
                if (audio is not null)
                {
                    try
                    {
                        string transcript = await TranscribeAsync(audio).ConfigureAwait(false);
                        audioTranscript = string.IsNullOrWhiteSpace(transcript) ? null : transcript;
                        if (audioTranscript is not null)
                        {
                            text = string.IsNullOrWhiteSpace(text)
                                ? transcript
                                : transcript + "\n\n" + text;
                        }
                    }
                    catch
                    {
                        // TranscribeAsync records the error; do not send an audio-only prompt.
                        return;
                    }

                    if (audioTranscript is null && string.IsNullOrWhiteSpace(typedText))
                    {
                        _status = "No speech detected.";
                        Notify();
                        return;
                    }
                }
            }

#if SHARPMIND_AUDIO
            // Audio in, text out: an audio model's transcription is the answer,
            // not a prompt for the text generator (which would just answer ":").
            if (audioTranscript is not null && IsAudioModel())
            {
                await SendTranscriptionTurnAsync(typedText, audioTranscript, artifacts)
                    .ConfigureAwait(false);
                return;
            }
#endif

#if SHARPMIND_SOURCE
            if (SupportsVision && artifacts?.FirstOrDefault(
                    item => item.Type.Contains("image", StringComparison.OrdinalIgnoreCase)) is { } image)
            {
                await SendVisionTurnAsync(text.Trim(), image).ConfigureAwait(false);
                return;
            }
#endif

            if (IsOpenRouter)
            {
                await SendRemoteTurnAsync(text.Trim(), _openRouterBackend, artifacts)
                    .ConfigureAwait(false);
                return;
            }

            if (IsCompute)
            {
                await SendRemoteTurnAsync(text.Trim(), _computeBackend, artifacts)
                    .ConfigureAwait(false);
                return;
            }

            // A native speech model is a TTS request: a text prompt generates
            // audio directly instead of a text reply plus a manual Speak button.
            // Audio attachments still go through transcription above. Work uses
            // the same path so a speech model works there too.
#if SHARPMIND_AUDIO
            if (IsTtsModel() && !HasAudioArtifact(artifacts))
            {
                await SendSpeechTurnAsync(text.Trim(), artifacts).ConfigureAwait(false);
                return;
            }
#endif

            if (_session is null)
            {
                ChatSessionSnapshot? snapshot = string.Equals(
                    _document.Mode, "work", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : _store.BuildSnapshot(_document);
                await OpenCoreAsync(snapshot).ConfigureAwait(false);
                if (_session is null) return;
            }

            _streaming = true;
            _error = null;
            _status = "Thinking...";
            _streamCts = new CancellationTokenSource();
            ChatMessage userMessage = ChatMessage.User(text.Trim(), "You");
            userMessage.Artifacts = artifacts?.ToArray();
            _document.Messages.Add(userMessage);
            ChatMessage assistant = ChatMessage.Agent(
                "", StudioAgentNaming.ForTemperature(_document?.Overrides.Temperature));
            _document.Messages.Add(assistant);
            Notify();
            await Task.Yield();

            var stopwatch = Stopwatch.StartNew();
            var lastNotify = TimeSpan.Zero;
            double? lastTps = null;
            try
            {
                _safety.BeginToolWatch();
                await foreach (ChatStreamEntry entry in _session
                    .GetResponseStreamAsync(
                        text.Trim(), artifacts?.ToArray(), ct: _streamCts.Token)
                    .WithCancellation(_streamCts.Token).ConfigureAwait(false))
                {
                    if (!string.IsNullOrEmpty(entry.Error))
                        _error = entry.Error;
                    if (entry.TokensPerSecond is { } entryTps) lastTps = entryTps;

                    if (entry.Artifact is { } artifact)
                    {
                        assistant.Artifacts = [.. (assistant.Artifacts ?? []), artifact];
                        _status = "Artifact ready.";
                    }
                    else if (entry.Status == ChatStatus.Responding && entry.Token is not null)
                    {
                        assistant.Content += entry.Token;
                        _status = entry.TokensPerSecond is { } tps
                            ? $"{tps:F1} tok/s"
                            : "Writing...";
                    }
                    else if (entry.Status == ChatStatus.Thinking)
                    {
                        _status = "Thinking...";
                    }
                    else if (entry.Status == ChatStatus.Executing)
                    {
                        _status = $"Running {entry.Token ?? "tool"}...";
                    }

                    if (entry.IsComplete || lastNotify == TimeSpan.Zero ||
                        stopwatch.Elapsed - lastNotify > TimeSpan.FromMilliseconds(40))
                    {
                        lastNotify = stopwatch.Elapsed;
                        Notify();
                        await Task.Yield();
                    }
                }

                _document.Messages = [.. _session.History];
                _document.LastTokensPerSecond = lastTps ?? _session.TokensPerSecond;
                _status = "Ready.";
            }
            catch (OperationCanceledException)
            {
                _document.Messages = [.. _session.History];
                _document.LastTokensPerSecond = lastTps ?? _session.TokensPerSecond;
                _status = "Stopped.";
            }
            catch (Exception ex)
            {
                _document.Messages = [.. _session.History];
                _document.LastTokensPerSecond = lastTps ?? _session.TokensPerSecond;
                _error = $"{ex.GetType().Name}: {ex.Message}";
                _status = "Generation failed.";
            }
            finally
            {
                _safety.EndToolWatch();
                _streamCts?.Dispose();
                _streamCts = null;
                _streaming = false;
                ApplyA2ui(_document.Messages);
                await SaveSnapshotAsync().ConfigureAwait(false);
                Notify();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

#if SHARPMIND_SOURCE
    /// <summary>
    /// Runs one native LFM3-VL turn. The image is decoded and described directly instead
    /// of going through ChatSession, which is a text-only prompt pipeline; the transcript
    /// keeps the image artifact and the answer, and the next text turn rebuilds the session
    /// from the document so the vision turn stays in context.
    /// </summary>
    private async Task SendVisionTurnAsync(string text, ChatArtifact image)
    {
        if (_document is null || _model is null) return;

        _streaming = true;
        _error = null;
        _status = "Reading image...";
        _streamCts = new CancellationTokenSource();
        ChatMessage userMessage = ChatMessage.User(text, "You");
        userMessage.Artifacts = [image];
        _document.Messages.Add(userMessage);
        ChatMessage assistant = ChatMessage.Agent(
            "", StudioAgentNaming.ForTemperature(_document?.Overrides.Temperature));
        _document.Messages.Add(assistant);
        Notify();

        LoadedStudioModel? loaded = _loaded;
        bool borrowed = false;
        try
        {
            if (loaded is null)
            {
                ResolvedInference resolved = _resolved
                    ?? ResolveInference(_model.Family.Id, _model.Path, _document.Overrides);
                loaded = await _host.LoadAsync(_model, resolved, cancellationToken: _streamCts.Token)
                    .ConfigureAwait(false);
                borrowed = true;
            }

            LoadedStudioModel model = loaded
                ?? throw new InvalidOperationException("The vision model is not loaded.");
            string projector = Lfm3VlRuntime.FindProjector(_model.Path)
                ?? throw new NotSupportedException(
                    "No LFM3-VL vision projector (mmproj) was found next to this model. " +
                    "Put mmproj-*.gguf in the model folder.");
            InferenceOverrides visionOverrides = _document.Overrides;
            int maxSide = Math.Clamp(visionOverrides.VisionMaxSide ?? 512, 128, 1536);
            int maxAnswerTokens = Math.Clamp(visionOverrides.VisionMaxTokens ?? 128, 16, 1024);
            float[] chw = StudioImageInput.Decode(image.Content, maxSide, out int height, out int width);
            _status = $"Describing image ({height}x{width})...";
            Notify();

            CancellationToken token = _streamCts.Token;
            string answer = await Task.Run(() =>
            {
                using var runtime = new Lfm3VlRuntime(
                    model.Model, model.Tokenizer, model.Config, projector);
                return runtime.Describe(chw, height, width, text, maxAnswerTokens, token);
            }, token).ConfigureAwait(false);

            assistant.Content = answer.Trim();
            _status = "Ready.";
        }
        catch (OperationCanceledException)
        {
            _status = "Stopped.";
        }
        catch (Exception ex)
        {
            _error = $"{ex.GetType().Name}: {ex.Message}";
            _status = "Image understanding failed.";
        }
        finally
        {
            if (borrowed && loaded is not null) _host.Release(loaded);
            _streamCts?.Dispose();
            _streamCts = null;
            _streaming = false;
            DisposeSession(_session);
            _session = null;
            ApplyA2ui(_document.Messages);
            await SaveSnapshotAsync().ConfigureAwait(false);
            Notify();
        }
    }
#endif

    /// <summary>
    /// Shared turn setup for the remote backends: validate, append the user row
    /// and the empty assistant row, stream through the provider, then persist.
    /// </summary>
    private async Task SendRemoteTurnAsync(
        string text,
        IChatBackend backend,
        IReadOnlyList<ChatArtifact>? artifacts = null)
    {
        if (_document is null) return;

        string? validation = backend.Validate(_document);
        if (validation is not null)
        {
            _error = validation;
            _status = validation;
            Notify();
            return;
        }

        _streaming = true;
        _error = null;
        _status = "Thinking...";
        _streamCts = new CancellationTokenSource();
        bool computeTurn = IsCompute;
        string? computeProvider = ComputeProviderId;
        if (computeTurn) _activity.BeginChat(computeProvider);

        var embedded = BuildEmbeddedSelection();
        IAgentBuilder? agent = _work.CreateAgent(
            _document?.Mode ?? "chat",
            _document?.Overrides.Temperature,
            ToolProfile(),
            BuildToolCallFilter(),
            embedded.Tools,
            embedded.Disabled,
            _document?.Id,
            _document?.FamilyId,
            _document?.ModelPath,
            _document?.CommandLine);
        ChatMessage userMessage = ChatMessage.User(text, "You");
        userMessage.Artifacts = artifacts?.ToArray();
        _document.Messages.Add(userMessage);
        ChatMessage assistant = ChatMessage.Agent("", agent?.AgentName);
        _document.Messages.Add(assistant);
        Notify();
        await Task.Yield();

        var context = new ChatBackendContext
        {
            Document = _document,
            Assistant = assistant,
            UserText = text,
            Agent = agent,
            SetStatus = status => _status = status,
            Notify = Notify,
        };

        try
        {
            _safety.BeginToolWatch();
            await backend.RunTurnAsync(context, _streamCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            RemoveEmptyAssistant(assistant);
            _status = "Stopped.";
        }
        catch (Exception ex)
        {
            RemoveEmptyAssistant(assistant);
            _error = ex.Message;
            _status = "Generation failed.";
        }
        finally
        {
            _safety.EndToolWatch();
            _streamCts?.Dispose();
            _streamCts = null;
            _streaming = false;
            ApplyA2ui(_document.Messages, assistant);
            _store.Save(_document);
            if (computeTurn) _activity.EndChat(computeProvider);
            Notify();
        }
    }

    /// <summary>
    /// Turns fenced A2UI blocks into surface artifacts. Pending surfaces come
    /// from MCP tools. Runs in both Chat and Work.
    /// </summary>
    private void ApplyA2ui(IReadOnlyList<ChatMessage> messages, ChatMessage? assistant = null)
    {
        if (!_a2ui.Enabled) return;
        _a2ui.ApplyToMessages(messages);
        ChatMessage? target = assistant
            ?? messages.LastOrDefault(message => message.Role == ChatRole.Agent);
        if (target is not null) _a2ui.AttachPending(target);
    }

    /// <summary>
    /// Removes the placeholder row when a turn produced neither text nor tool
    /// metadata. ChatMessage.Metadata is init-only, so the row is replaced in
    /// place when tool calls are attached.
    /// </summary>
    private void RemoveEmptyAssistant(ChatMessage assistant)
    {
        if (_document is null) return;
        if (string.IsNullOrWhiteSpace(assistant.Content) && assistant.Metadata is null)
            _document.Messages.Remove(assistant);
    }

    /// <summary>
    /// Sends a rendered-interface action back to the agent as a normal user
    /// turn. The action never executes a tool directly; the usual permission
    /// gate still applies to anything the agent decides to do next.
    /// </summary>
    public async Task SubmitA2uiActionAsync(A2uiActionRequest action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_document is null || _streaming || _loading || _a2uiActionInFlight) return;

        string text = FormatA2uiAction(action);
        if (action.Origin.Equals("mcp", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(action.ServerId) &&
            !string.IsNullOrWhiteSpace(action.ActionTool))
        {
            await SubmitMcpActionAsync(action, text).ConfigureAwait(false);
            return;
        }

        await SendAsync(text).ConfigureAwait(false);
    }

    private async Task SubmitMcpActionAsync(A2uiActionRequest action, string text)
    {
        if (_document is null) return;
        _a2uiActionInFlight = true;
        _status = "Applying interface action...";
        Notify();
        try
        {
            string summary = await _a2ui
                .ExecuteMcpActionAsync(action)
                .ConfigureAwait(false);

            ChatMessage user = ChatMessage.User(text, "You");
            ChatMessage assistant = ChatMessage.Agent(
                string.IsNullOrWhiteSpace(summary) ? "Action sent." : summary,
                "A2UI");
            _a2ui.AttachPending(assistant);
            _document.Messages.Add(user);
            _document.Messages.Add(assistant);
            _store.Save(_document);
            _status = "Interface action applied.";
        }
        catch (InvalidOperationException)
        {
            // The server may have gone idle; let the agent reconnect and call it.
            _a2uiActionInFlight = false;
            await SendAsync(text).ConfigureAwait(false);
            return;
        }
        catch (Exception ex)
        {
            _error = ex.Message;
            _status = "Interface action failed.";
        }
        finally
        {
            _a2uiActionInFlight = false;
            Notify();
        }
    }

    private static string FormatA2uiAction(A2uiActionRequest action)
    {
        var payload = new JsonObject
        {
            ["name"] = action.Name,
            ["surfaceId"] = action.SurfaceId,
            ["sourceComponentId"] = action.SourceComponentId,
            ["context"] = action.Context.DeepClone(),
        };
        if (action.DataModel is not null)
            payload["dataModel"] = action.DataModel.DeepClone();

        string json = payload.ToJsonString();
        if (json.Length > 64_000)
        {
            payload.Remove("dataModel");
            json = payload.ToJsonString();
        }
        return $"UI action: {action.Name}\n{json}";
    }

    public void Stop()
    {
        _streamCts?.Cancel();
        _work.CancelPermission();
        _work.CancelChoice();
        _session?.Interrupt();
    }

    public void Interrupt()
    {
        if (_loading)
            _loadCts?.Cancel();
        else
            Stop();
    }

    /// <summary>Permissions saved for the current model's embedded tools.</summary>
    public ToolPermissionSet ModelToolPermissions =>
        _modelTools.For(ModelIdentity.For(_document?.ModelPath).Id);

    public void SaveModelToolPermissions(ToolPermissionSet permissions)
    {
        ModelIdentity identity = ModelIdentity.For(_document?.ModelPath);
        if (!identity.IsKnown) return;
        _modelTools.Save(identity.Id, permissions);
        Notify();
    }

    /// <summary>
    /// Tool objects from embedded assemblies the user has enabled, plus the
    /// names to hide. A model with no saved entry enables nothing, so a new
    /// model's embedded tools start off.
    /// </summary>
    private (IReadOnlyList<object> Tools, IReadOnlyList<string> Disabled) BuildEmbeddedSelection()
    {
        if (_document is null) return ([], []);

        ModelIdentity identity = ModelIdentity.For(_document.ModelPath);
        if (!identity.IsKnown) return ([], []);

        IReadOnlyList<EmbeddedToolInfo> catalog = EmbeddedToolCatalog.Read(_document.ModelPath);
        if (catalog.Count == 0) return ([], []);

        ToolPermissionSet saved = _modelTools.For(identity.Id);
        var assemblies = new List<string>();
        var disabled = new List<string>();

        foreach (EmbeddedToolInfo tool in catalog)
        {
            WorkToolPermission permission = saved.TryTool(tool.Tool, out WorkToolPermission value)
                ? value
                : WorkToolPermission.Off;

            if (permission == WorkToolPermission.Off)
            {
                disabled.Add(tool.Tool);
                continue;
            }

            if (!assemblies.Contains(tool.Assembly, StringComparer.OrdinalIgnoreCase))
                assemblies.Add(tool.Assembly);
        }

        if (assemblies.Count == 0) return ([], disabled);
        return (_embedded.Resolve(_document.ModelPath, assemblies, out _), disabled);
    }

    /// <summary>
    /// Saves the session's tool permissions. The next turn picks them up because
    /// the profile is rebuilt from the document each time.
    /// </summary>
    public async Task ApplyToolPermissionsAsync(ToolPermissionSet permissions)    {
        ArgumentNullException.ThrowIfNull(permissions);
        if (_device.IsMobile || _document is null || _streaming) return;

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _document.ToolPermissions = permissions;
            _store.Save(_document);
            _status = "Tool permissions applied.";
            Notify();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Saves the session command layer and rebuilds Work tools on the next turn.</summary>
    public async Task ApplyCommandLineAsync(CommandAccessLayer? layer)
    {
        if (_device.IsMobile || _document is null || _streaming) return;

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _document.CommandLine = layer is null || layer.IsEmpty ? null : layer;
            _store.Save(_document);
            _status = "Command access applied.";
            Notify();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ApplyOptionsAsync(InferenceOverrides overrides)
    {
        if (_device.IsMobile || _document is null || _streaming) return;

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _document.Overrides = overrides;
            if (IsRemote)
            {
                _store.Save(_document);
                _error = null;
                _status = "Options applied.";
                return;
            }

            ResolvedInference next = ResolveInference(_document.FamilyId, _document.ModelPath, overrides);
            ResolvedInference previous = _resolved ?? next;
            _resolved = next;
            _store.Save(_document);

            if (_session is null)
            {
                _error = null;
                _status = "Options applied.";
                return;
            }

            if (LoadAffectingChanged(previous, next))
            {
                ChatSessionSnapshot snapshot = _session.GetSnapshot();
                EndSession();
                await RebuildAsync(snapshot).ConfigureAwait(false);
                await SaveSnapshotAsync().ConfigureAwait(false);
            }
            else
            {
                ApplyLive(_session, next, _loaded?.Config.IsLooped == true);
            }

            _error = null;
            _status = "Options applied.";
        }
        catch (Exception ex)
        {
            _error = $"{ex.GetType().Name}: {ex.Message}";
            _status = "Could not apply options.";
        }
        finally
        {
            _gate.Release();
            Notify();
        }
    }

    public async Task<bool> UpdateSystemPromptAsync(string? prompt)
    {
        if (_device.IsMobile || _document is null || _streaming) return false;
        if (!IsRemote && _session is null) return false;
        if (_document.Messages.Any(message => message.Role != ChatRole.System))
            return false;

        _document.SystemPrompt = string.IsNullOrWhiteSpace(prompt) ? null : prompt.Trim();
        _document.Messages.RemoveAll(message => message.Role == ChatRole.System);
        if (_document.SystemPrompt is not null)
            _document.Messages.Add(ChatMessage.System(_document.SystemPrompt));
        _store.Save(_document);

        if (IsRemote)
        {
            _error = null;
            _status = "System prompt applied.";
            Notify();
            return true;
        }

        EndSession();
        _resolved = ResolveInference(_document.FamilyId, _document.ModelPath, _document.Overrides);
        await RebuildAsync(snapshot: null).ConfigureAwait(false);
        await SaveSnapshotAsync().ConfigureAwait(false);
        Notify();
        return true;
    }

    public async Task DeleteAsync(string id)
    {
        if (_device.IsMobile) return;
        if (_device.IsGuest && !IsGuestCreator(id)) return;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_document?.Id.Equals(id, StringComparison.OrdinalIgnoreCase) == true)
            {
                EndSession();
                _document = null;
                _resolved = null;
                _model = null;
                _status = "Choose a model to start chatting.";
            }

            _store.Delete(id);
        }
        finally
        {
            _gate.Release();
            Notify();
        }
    }

    public async Task RenameAsync(string id, string name)
    {
        if (_device.IsMobile) return;
        if (_device.IsGuest && !IsGuestCreator(id)) return;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _store.Rename(id, name);
            if (_document?.Id.Equals(id, StringComparison.OrdinalIgnoreCase) == true)
                _document.Name = name.Trim();
        }
        finally
        {
            _gate.Release();
            Notify();
        }
    }

    public async Task ClearAllAsync()
    {
        if (_device.IsMobile || _device.IsGuest) return;
        await _gate.WaitAsync().ConfigureAwait(false);        try
        {
            EndSession();
            _document = null;
            _resolved = null;
            _model = null;
            _store.Clear();
            _error = null;
            _status = "All chats cleared.";
        }
        finally
        {
            _gate.Release();
            Notify();
        }
    }
    public async Task CloseAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            EndSession();
            _document = null;
            _resolved = null;
            _model = null;
            _error = null;
            _status = "Choose a model to start chatting.";
        }
        finally
        {
            _gate.Release();
            Notify();
        }
    }

    public async Task SuspendAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_session is not null)
                await SaveSnapshotAsync().ConfigureAwait(false);
            EndSession();
            _document = null;
            _resolved = null;
            _model = null;
            _error = null;
            _status = "Ready.";
        }
        finally
        {
            _gate.Release();
            Notify();
        }
    }
    /// <summary>
    /// Points the store at the right place for the mode about to run: Work uses
    /// the open project, Chat always uses the default project, because Chat is
    /// not part of a work project.
    /// </summary>
    public void EnsureStoreFor(string? mode) =>
        _store = string.Equals(mode, "work", StringComparison.OrdinalIgnoreCase)
            ? _projectStore
            : _chatStore;

    public async Task UseProjectAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            EndSession();
            _document = null;
            _resolved = null;
            _model = null;
            _error = null;
            _status = "Choose a model to start chatting.";
            _store = new ChatSessionStore(_workspace.Project.ChatsDirectory);
            _projectStore = _store;
        }
        finally
        {
            _gate.Release();
            Notify();
        }
    }

    public async Task ReloadWorkContextAsync()
    {
        if (IsRemote) return;
        if (_session is null || _document is null ||
            !string.Equals(_document.Mode, "work", StringComparison.OrdinalIgnoreCase))
            return;

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            List<ChatMessage> history = [.. _session.History
                .Where(message => message.Role != ChatRole.System)];
            EndSession();
            _resolved = ResolveInference(_document.FamilyId, _document.ModelPath, _document.Overrides);
            await RebuildWorkSessionAsync(history).ConfigureAwait(false);
            await SaveSnapshotAsync().ConfigureAwait(false);
            _status = "Project settings applied.";
        }
        catch (Exception ex)
        {
            _error = $"{ex.GetType().Name}: {ex.Message}";
            _status = "Could not apply project settings.";
        }
        finally
        {
            _gate.Release();
            Notify();
        }
    }

    public ValueTask DisposeAsync()
    {
        Stop();
        EndSession();
        _audioGate.Dispose();
        _gate.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task OpenCoreAsync(ChatSessionSnapshot? snapshot)
    {
        DisposeAudioRuntime();
        if (IsRemote)
        {
            _session = null;
            _loaded = null;
            _error = null;
            _status = "Ready (OpenRouter).";
            _loadDetail = "Ready";
            _loadProgress = 1;
            Notify();
            return;
        }

        if (_document is null || _model is null || _resolved is null) return;

        _loading = true;
        _loadProgress = 0;
        _loadDetail = "Reading model";
        _loadCts = new CancellationTokenSource();
        _status = $"Loading {_model.FileName}...";
        Notify();
        try
        {
            var progress = new Progress<ModelLoadProgress>(report =>
            {
                _status = report.Message;
                _loadDetail = report.Message;
                _loadProgress = report.Fraction;
                Notify();
            });

            LoadedStudioModel loaded = await _host.LoadAsync(
                _model, _resolved, progress, _loadCts.Token).ConfigureAwait(false);
            _loaded = loaded;
            InvalidateTtsResolution();

            _loadDetail = "Initializing chat";
            _loadProgress = 0.95;
            _status = "Initializing chat...";
            Notify();
            _session = string.Equals(_document.Mode, "work", StringComparison.OrdinalIgnoreCase)
                ? await BuildWorkSessionAsync(loaded, _resolved,
                    [.. _document.Messages.Where(message => message.Role != ChatRole.System)]).ConfigureAwait(false)
                : await BuildSessionAsync(loaded, _resolved, snapshot).ConfigureAwait(false);
            _status = "Ready.";
            _loadDetail = "Ready";
            _loadProgress = 1;
            _error = null;
            await SaveSnapshotAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _error = null;
            _status = "Load interrupted.";
            EndSession();
        }
        catch (Exception ex)
        {
            _error = $"{ex.GetType().Name}: {ex.Message}";
            _status = "Could not load the model.";
            EndSession();
        }
        finally
        {
            _loading = false;
            _loadCts?.Dispose();
            _loadCts = null;
            _loadProgress = null;
            Notify();
        }
    }
    private async Task RebuildWorkSessionAsync(IReadOnlyList<ChatMessage> history)
    {
        DisposeAudioRuntime();
        if (_document is null || _model is null || _resolved is null) return;
        LoadedStudioModel loaded = await _host.LoadAsync(_model, _resolved).ConfigureAwait(false);
        _loaded = loaded;
        InvalidateTtsResolution();
        try
        {
            _session = await BuildWorkSessionAsync(loaded, _resolved, history).ConfigureAwait(false);
        }
        catch
        {
            _host.Release(loaded);
            _loaded = null;
            throw;
        }
    }

    private async Task<IChatSession> BuildWorkSessionAsync(
        LoadedStudioModel loaded,
        ResolvedInference profile,
        IReadOnlyList<ChatMessage> history)
    {
        IChatSession session = await Task.Run(
            () => CreateSession(loaded, profile)).ConfigureAwait(false);
        try
        {
            Configure(session, loaded, profile);
            await Task.Run(() => session.InitializeChat()).ConfigureAwait(false);
            foreach (ChatMessage message in history)
                session.AddMessage(message);
            await Task.Run(session.WarmupPrefillAsync).ConfigureAwait(false);
            return session;
        }
        catch
        {
            DisposeSession(session);
            throw;
        }
    }
    private async Task RebuildAsync(ChatSessionSnapshot? snapshot)
    {
        DisposeAudioRuntime();
        if (_document is null || _model is null || _resolved is null) return;
        LoadedStudioModel loaded = await _host.LoadAsync(_model, _resolved).ConfigureAwait(false);
        _loaded = loaded;
        InvalidateTtsResolution();
        try
        {
            _session = string.Equals(_document.Mode, "work", StringComparison.OrdinalIgnoreCase)
                ? await BuildWorkSessionAsync(loaded, _resolved,
                    [.. _document.Messages.Where(message => message.Role != ChatRole.System)]).ConfigureAwait(false)
                : await BuildSessionAsync(loaded, _resolved, snapshot).ConfigureAwait(false);
        }
        catch
        {
            _host.Release(loaded);
            _loaded = null;
            throw;
        }
    }

    /// <summary>
    /// Builds the user prompt sent by /capabilities: a deterministic live
    /// snapshot of tools, permissions, command access and working directory.
    /// </summary>
    public string BuildCapabilitiesPrompt()
    {
        if (_document is null) return "";

        bool work = string.Equals(_document.Mode, "work", StringComparison.OrdinalIgnoreCase)
            && !_device.IsMobile;
        ToolPermissionProfile profile = ToolProfile();
        EffectiveCommandAccess commandAccess = _work.ResolveCommandAccess(
            _document.FamilyId, _document.ModelPath, _document.CommandLine);

        IReadOnlyList<string>? registered = null;
        try
        {
            var embedded = BuildEmbeddedSelection();
            IAgentBuilder? agent = _work.CreateAgent(
                _document.Mode,
                _document.Overrides.Temperature,
                profile,
                BuildToolCallFilter(),
                embedded.Tools,
                embedded.Disabled,
                _document.Id,
                _document.FamilyId,
                _document.ModelPath,
                _document.CommandLine);
            if (agent is AgentBuilder builder)
                registered = builder.RegisteredToolNames;
        }
        catch
        {
            // The snapshot still works from the tool catalog if probing fails.
        }

        string cwd = work
            ? _work.GetShellDirectory(_document.Id)
            : _work.ProjectRoot;
        string snapshot = _work.DescribeCapabilities(
            profile,
            commandAccess,
            registered,
            _document.Mode,
            cwd,
            includePaths: !_device.IsGuest);
        return "Current SharpMind capabilities (live snapshot):\n"
            + snapshot
            + "\n\nUse this as the current tool and permission state. Earlier tool "
            + "descriptions or permissions in this conversation may be stale. "
            + "Acknowledge briefly and apply the current state to the task.";
    }

    /// <summary>
    /// The session, model and family tool layers. The project and system layers
    /// are added by <see cref="StudioWorkService"/>, which owns the project's
    /// tool list.
    /// </summary>
    private ToolPermissionProfile ToolProfile()
    {
        ToolPermissionProfile profile = _inference.ToolProfile(
            _document?.FamilyId,
            _document?.ModelPath,
            _document?.ToolPermissions);

        // A guest policy is a ceiling: the resolver takes the stricter of the owner's
        // resolved value and the guest's entry. An empty set inherits everything.
        return _device.IsGuest
            ? profile with { Guest = _guestTools.For(_device.GuestAccountId) }
            : profile;
    }

    /// <summary>
    /// The safety gate for this turn. Only the system prompt and the user's own
    /// words authorise a host; tool results are excluded so a poisoned file
    /// cannot name its own destination.
    /// </summary>
    private IToolCallFilter? BuildToolCallFilter()
    {
        if (_document is null) return null;

        var text = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(_document.SystemPrompt))
            text.AppendLine(_document.SystemPrompt);

        foreach (ChatMessage message in _document.Messages
                     .Where(message => message.Role == ChatRole.User)
                     .TakeLast(4))
        {
            text.AppendLine(message.Content);
        }

        return new StudioToolCallFilter(_safety, text.ToString());
    }

    private async Task<IChatSession> BuildSessionAsync(
        LoadedStudioModel loaded,
        ResolvedInference profile,
        ChatSessionSnapshot? snapshot)
    {
        IChatSession session = await Task.Run(
            () => CreateSession(loaded, profile)).ConfigureAwait(false);
        try
        {
            Configure(session, loaded, profile);
            await Task.Run(() => session.InitializeChat()).ConfigureAwait(false);

            if (snapshot is not null && snapshot.History.Count > 0)
            {
                session.LoadSnapshot(snapshot);
                try
                {
                    await Task.Run(session.WarmupPrefillAsync).ConfigureAwait(false);
                }
                catch when (snapshot.KVCache is not null)
                {
                    DisposeSession(session);
                    session = await Task.Run(() => CreateSession(loaded, profile)).ConfigureAwait(false);
                    Configure(session, loaded, profile);
                    await Task.Run(() => session.InitializeChat()).ConfigureAwait(false);
                    session.LoadSnapshot(new ChatSessionSnapshot { History = [.. snapshot.History] });
                    await Task.Run(session.WarmupPrefillAsync).ConfigureAwait(false);
                }
            }

            if (snapshot is null && !string.IsNullOrWhiteSpace(_document?.SystemPrompt))
            {
                session.AddMessage(ChatRole.System, _document!.SystemPrompt!);
            }

            return session;
        }
        catch
        {
            DisposeSession(session);
            throw;
        }
    }

    private IChatSession CreateSession(LoadedStudioModel loaded, ResolvedInference profile)
    {
        var builders = _workspace.Builders;
        GeneratorOption generator = builders.Generators.FirstOrDefault(option =>
            option.Name.Equals(profile.Generator, StringComparison.OrdinalIgnoreCase))
            ?? builders.Generators.First(option =>
                option.Name.Equals("StandardGeneratorBuilder", StringComparison.OrdinalIgnoreCase));
        CacheOption cache = builders.Caches.FirstOrDefault(option =>
            option.Name.Equals(profile.Cache, StringComparison.OrdinalIgnoreCase))
            ?? builders.Caches.First(option =>
                option.Name.Equals("KVCacherBuilder", StringComparison.OrdinalIgnoreCase));

        Type cacheType = generator.CacheType ?? cache.Type;
        var embedded = BuildEmbeddedSelection();
        var agent = _work.CreateAgent(
            _document?.Mode ?? "chat",
            _document?.Overrides.Temperature,
            ToolProfile(),
            BuildToolCallFilter(),
            embedded.Tools,
            embedded.Disabled,
            _document?.Id,
            _document?.FamilyId,
            _document?.ModelPath,
            _document?.CommandLine);
        if (agent is AgentBuilder builder)
        {
            builder.PluginCompactors = _plugins.Compactors;
            builder.PluginPreProcessors = _plugins.PreProcessors;
            builder.PluginPostProcessors = _plugins.PostProcessors;
            builder.Compactor = CompactorResolver.Resolve(profile.Compactor, _plugins.Compactors)
                ?? _plugins.FindCompactor(_theme.PluginCompactor);
        }

        IChatSession session = ChatSessionFactory.CreateChatSession(
            generator.BuilderType,
            cacheType,
            loaded.Model,
            loaded.Tokenizer,
            loaded.Meta,
            agentBuilder: agent,
            preProcessor: _plugins.PreProcessor,
            postProcessor: _plugins.PostProcessor,
            formatter: ChatFormatterFactory.Create(profile.Formatter, loaded.Meta),
            permissions: _work.CheckToolPermissionAsync,
            fileSystem: _ioGate.Files,
            networkHandler: _ioGate.Network,
            seed: profile.Seed,
            configureBuilder: new DelegateBuilderConfigurator(
                builder => ConfigureBuilder(builder, profile, loaded)));
        session.ProcessToolRequest = HandleAgentToolAsync;
        session.MaxToolCallsPerTurn = int.MaxValue;
        return session;
    }

    /// <summary>
    /// Applies Medusa head options to the selected builder. Other builders have
    /// none of these properties, so the reflection setters are no-ops.
    /// </summary>
    private void ConfigureBuilder(object builder, ResolvedInference profile, LoadedStudioModel loaded)
    {
        if (!profile.Generator.Contains("Medusa", StringComparison.OrdinalIgnoreCase))
            return;

        string headsPath = string.IsNullOrWhiteSpace(profile.MedusaHeadsPath)
            ? StudioMedusaPaths.DefaultFor(loaded.Descriptor.Path, profile.MedusaNumHeads)
            : profile.MedusaHeadsPath;

        // Calibration only uses this when samples > 0; otherwise the builder
        // loads the sidecar or fails loudly when it is missing.
        string? prompt = profile.MedusaCalibrationPrompt;
        if (string.IsNullOrWhiteSpace(prompt) && profile.MedusaCalibrationSamples > 0)
        {
            prompt = string.Join("\n", (_document?.Messages ?? [])
                .Where(message => message.Role is ChatRole.System or ChatRole.User)
                .Take(2)
                .Select(message => message.Content)
                .Where(text => !string.IsNullOrWhiteSpace(text)));
            if (string.IsNullOrWhiteSpace(prompt))
                prompt = "The capital of France is";
        }

        SetBuildProperty(builder, "NumHeads", profile.MedusaNumHeads);
        SetBuildProperty(builder, "CalibrationSamples", profile.MedusaCalibrationSamples);
        SetBuildProperty(builder, "CalibrationSteps", profile.MedusaCalibrationSteps);
        SetBuildProperty(builder, "CalibrationLearningRate", profile.MedusaCalibrationLearningRate);
        SetBuildProperty(builder, "CalibrationPrompt", prompt);
        SetBuildProperty(builder, "MedusaHeadsPath", headsPath);
        SetBuildProperty(builder, "CalibrationFingerprint",
            profile.MedusaFingerprint ?? StudioMedusaPaths.FingerprintFor(loaded.Descriptor.Path));
    }

    private static void SetBuildProperty(object target, string name, object? value)
    {
        if (value is null) return;
        var property = target.GetType().GetProperty(
            name,
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        if (property is null || !property.CanWrite) return;
        if (!property.PropertyType.IsInstanceOfType(value)) return;
        property.SetValue(target, value);
    }

    /// <summary>
    /// Routes agent tools to <see cref="StudioAgentRunner"/>.
    /// <c>delegate</c> runs a defined agent, including one that borrows the current
    /// model. <c>spawn_agent</c> creates a temporary specialist from the call's
    /// name/purpose/rules/model/tool list; neither path registers the delegate tool
    /// on the nested run, so an agent cannot recurse through itself.
    /// </summary>
    private async Task<ToolRequestResult> HandleAgentToolAsync(
        string toolName, JsonObject arguments, CancellationToken cancellationToken)
    {
        if (string.Equals(toolName, "delegate", StringComparison.OrdinalIgnoreCase))
            return await HandleDelegateAsync(arguments, cancellationToken).ConfigureAwait(false);
        if (string.Equals(toolName, "spawn_agent", StringComparison.OrdinalIgnoreCase))
            return await HandleSpawnAgentAsync(arguments, cancellationToken).ConfigureAwait(false);
        return ToolRequestResult.Defer();
    }

    /// <summary>
    /// The backend-neutral executor used by OpenRouter and Compute sessions, whose
    /// tool loop calls the registered tool directly instead of ProcessToolRequest.
    /// </summary>
    private async Task<string> ExecuteAgentToolAsync(
        string toolName, JsonObject arguments, CancellationToken cancellationToken)
    {
        ToolRequestResult result = await HandleAgentToolAsync(
            toolName, arguments, cancellationToken).ConfigureAwait(false);
        return result.Result ?? "";
    }

    private async Task<ToolRequestResult> HandleDelegateAsync(
        JsonObject arguments, CancellationToken cancellationToken)
    {
        string name = arguments["agent"]?.GetValue<string>() ?? "";
        string task = arguments["task"]?.GetValue<string>() ?? "";
        StudioAgentDefinition? definition = _agents.Find(name);
        if (definition is null)
            return ToolRequestResult.Handled($"[agent '{name}' is not defined]");
        if (!definition.Enabled)
            return ToolRequestResult.Handled($"[agent '{definition.Name}' is disabled]");
        if (string.IsNullOrWhiteSpace(task))
            return ToolRequestResult.Handled("[delegate needs a task]");

        return await RunAgentAsync(definition, task, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ToolRequestResult> HandleSpawnAgentAsync(
        JsonObject arguments, CancellationToken cancellationToken)
    {
        string name = arguments["name"]?.GetValue<string>() ?? "";
        string rules = arguments["rules"]?.GetValue<string>() ?? "";
        string task = arguments["task"]?.GetValue<string>() ?? "";
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(rules) ||
            string.IsNullOrWhiteSpace(task))
        {
            return ToolRequestResult.Handled(
                "[spawn_agent needs a name, rules and task]");
        }

        string? model = arguments["model"]?.GetValue<string>();
        if (string.Equals(model, "current", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(model, "inherit", StringComparison.OrdinalIgnoreCase))
        {
            model = null;
        }

        List<string> allowedTools = [];
        if (arguments["allowed_tools"] is JsonArray tools)
        {
            foreach (JsonNode? node in tools)
            {
                if (node?.GetValue<string>() is { Length: > 0 } tool)
                    allowedTools.Add(tool);
            }
        }

        int maxToolCalls = 10;
        if (arguments["max_tool_calls"] is JsonNode budget &&
            int.TryParse(budget.ToString(), out int parsed))
        {
            maxToolCalls = Math.Clamp(parsed, 0, 1000);
        }

        var definition = new StudioAgentDefinition
        {
            Id = $"spawn-{Guid.NewGuid():n}",
            Name = name.Trim(),
            Description = arguments["purpose"]?.GetValue<string>() ?? "",
            Rules = rules.Trim(),
            ModelPath = string.IsNullOrWhiteSpace(model) ? null : model.Trim(),
            AllowedTools = allowedTools,
            MaxToolCalls = maxToolCalls,
            // A spawned specialist keeps the same safe Ask defaults as a defined agent.
            Permissions = new WorkPermissions
            {
                Read = WorkPermission.Ask,
                Write = WorkPermission.Ask,
                Delete = WorkPermission.Ask,
                Web = WorkPermission.Ask,
            },
        };

        return await RunAgentAsync(definition, task, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ToolRequestResult> RunAgentAsync(
        StudioAgentDefinition definition,
        string task,
        CancellationToken cancellationToken)
    {
        var failures = new List<string>();
        foreach (AgentModelChoice choice in definition.EffectiveModelChain())
        {
            try
            {
                string? result = await TryRunAgentChoiceAsync(
                    definition, choice, task, cancellationToken).ConfigureAwait(false);
                if (result is not null)
                    return ToolRequestResult.Handled(result);

                failures.Add($"{ChoiceLabel(choice)} (unavailable)");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                failures.Add($"{ChoiceLabel(choice)} ({ex.GetType().Name}: {ex.Message})");
            }
        }

        return ToolRequestResult.Handled(
            $"[agent {definition.Name} unavailable] No model target could run. Tried: " +
            (failures.Count == 0 ? "no targets" : string.Join(", ", failures)) + ".");
    }

    private async Task<string?> TryRunAgentChoiceAsync(
        StudioAgentDefinition definition,
        AgentModelChoice choice,
        string task,
        CancellationToken cancellationToken)
    {
        switch (choice.Kind)
        {
            case AgentModelKind.Inherit:
                if (string.Equals(_document?.Provider, "openrouter", StringComparison.OrdinalIgnoreCase))
                {
                    return await RunRemoteAgentAsync(
                        definition,
                        new AgentModelChoice
                        {
                            Kind = AgentModelKind.Remote,
                            ProviderId = _document.RemoteProvider,
                            Model = _document.RemoteModel,
                        },
                        task,
                        cancellationToken).ConfigureAwait(false);
                }

                if (string.Equals(_document?.Provider, "compute", StringComparison.OrdinalIgnoreCase))
                {
                    return await RunComputeAgentAsync(
                        definition,
                        new AgentModelChoice
                        {
                            Kind = AgentModelKind.Compute,
                            ProviderId = _document.RemoteProvider,
                            Model = _document.RemoteModel,
                        },
                        task,
                        cancellationToken).ConfigureAwait(false);
                }

                if (_loaded is null) return null;
                string? inherited = await _agentRunner.RunAsync(
                    definition with
                    {
                        ModelPath = null,
                        ModelChain = [new AgentModelChoice { Kind = AgentModelKind.Inherit }],
                    },
                    task,
                    _loaded,
                    _resolved,
                    cancellationToken,
                    sessionId: _document?.Id,
                    sessionCommands: _document?.CommandLine,
                    workMode: IsWorkMode).ConfigureAwait(false);
                return inherited is null
                    ? null
                    : await SpeakAgentReplyAsync(
                        definition, choice, inherited, cancellationToken).ConfigureAwait(false);

            case AgentModelKind.Local:
            {
                if (string.IsNullOrWhiteSpace(choice.Model)) return null;
                IReadOnlyList<ModelDescriptor> models = await _catalog.RefreshAsync(
                    force: false, cancellationToken).ConfigureAwait(false);
                ModelDescriptor? descriptor = models.FirstOrDefault(model =>
                    string.Equals(model.Path, choice.Model, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(model.FileName, choice.Model, StringComparison.OrdinalIgnoreCase));
                if (descriptor is null || !File.Exists(descriptor.Path)) return null;

                string? local = await _agentRunner.RunAsync(
                    definition with
                    {
                        ModelPath = descriptor.Path,
                        ModelChain =
                        [
                            new AgentModelChoice
                            {
                                Kind = AgentModelKind.Local,
                                Model = descriptor.Path,
                            },
                        ],
                    },
                    task,
                    _loaded,
                    _resolved,
                    cancellationToken,
                    sessionId: _document?.Id,
                    sessionCommands: _document?.CommandLine,
                    workMode: IsWorkMode).ConfigureAwait(false);
                return local is null
                    ? null
                    : await SpeakAgentReplyAsync(
                        definition, choice, local, cancellationToken).ConfigureAwait(false);
            }

            case AgentModelKind.Remote:
                return await RunRemoteAgentAsync(definition, choice, task, cancellationToken)
                    .ConfigureAwait(false);

            case AgentModelKind.Compute:
                return await RunComputeAgentAsync(definition, choice, task, cancellationToken)
                    .ConfigureAwait(false);

            default:
                return null;
        }
    }

    /// <summary>
    /// When an agent names a voice and runs on the same local speech model as the
    /// chat, add a spoken WAV of its reply to the current assistant message.
    /// A different model can still answer, but its voice list would not match the
    /// loaded projector, so it stays text-only.
    /// </summary>
    private async Task<string> SpeakAgentReplyAsync(
        StudioAgentDefinition definition,
        AgentModelChoice choice,
        string answer,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(definition.TtsVoice) ||
            string.IsNullOrWhiteSpace(answer) ||
            IsRemote || _loaded is null || _model is null || !SupportsTts)
        {
            return answer;
        }

        bool sameModel = choice.Kind == AgentModelKind.Inherit ||
            string.Equals(choice.Model, _model.Path, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(
                Path.GetFileName(choice.Model),
                _model.FileName,
                StringComparison.OrdinalIgnoreCase);
        if (!sameModel) return answer;

        string previousStatus = _status;
        try
        {
            InferenceOverrides speech = (_document?.Overrides ?? new InferenceOverrides())
                with { TtsVoice = definition.TtsVoice };
            string safeName = new([.. definition.Name.Where(char.IsLetterOrDigit)]);
            if (safeName.Length == 0) safeName = "agent";
            ChatArtifact audio = await SynthesizeAsync(
                answer,
                $"agent-{safeName}-{DateTime.Now:HHmmss}.wav",
                cancellationToken,
                speech).ConfigureAwait(false);

            ChatMessage? assistant = _document?.Messages
                .LastOrDefault(message => message.Role == ChatRole.Agent);
            if (assistant is not null)
            {
                assistant.Artifacts = [.. (assistant.Artifacts ?? []), audio];
                if (_document is not null) _store.Save(_document);
                Notify();
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // The agent's text is still the tool result; a missing voice must not
            // turn a successful delegation into a failed turn.
            _error = null;
        }
        finally
        {
            _status = previousStatus;
        }

        return answer;
    }

    private async Task<string?> RunRemoteAgentAsync(
        StudioAgentDefinition agent,
        AgentModelChoice target,
        string task,
        CancellationToken cancellationToken)
    {
        string providerId = RemoteProviders.NormalizeId(target.ProviderId);
        RemoteProviderPreset preset = RemoteProviders.Find(providerId);
        if (!_openRouter.ConnectionFor(providerId).IsUsable)
            return null;

        string model = target.Model?.Trim() ?? "";
        if (model.Length == 0) return null;

        var document = new ChatSessionDocument
        {
            Id = $"agent-{Guid.NewGuid():n}",
            Name = agent.Name,
            ModelPath = "openrouter",
            Provider = "openrouter",
            RemoteProvider = providerId,
            RemoteModel = model,
            FamilyId = providerId,
            FamilyName = preset.Name,
            Mode = _document?.Mode ?? "chat",
            SystemPrompt = AgentRules(agent),
            Messages =
            [
                ChatMessage.User(task, "You"),
                ChatMessage.Agent("", agent.Name),
            ],
            Overrides = new InferenceOverrides
            {
                Temperature = agent.Temperature,
                Seed = agent.Seed,
            },
        };
        ChatMessage assistant = document.Messages[^1];

        IAgentBuilder? tools = _work.CreateAgentTools(
            agent,
            sessionId: _document?.Id,
            familyId: providerId,
            modelPath: model,
            sessionCommands: _document?.CommandLine);
        if (tools is AgentBuilder builder)
        {
            builder.WithAdditionalSystemPrompt(AgentPromptText.DelegatedTask);
            builder.PluginCompactors = _plugins.Compactors;
            builder.PluginPreProcessors = _plugins.PreProcessors;
            builder.PluginPostProcessors = _plugins.PostProcessors;
        }

        string? validation = _openRouterBackend.Validate(document);
        if (validation is not null)
            throw new InvalidOperationException(validation);

        await _openRouterBackend.RunTurnAsync(
            new ChatBackendContext
            {
                Document = document,
                Assistant = assistant,
                UserText = task,
                Agent = tools,
                SetStatus = _ => { },
                Notify = () => { },
            },
            cancellationToken).ConfigureAwait(false);

        string answer = assistant.Content.Trim();
        return answer.Length == 0 ? $"Agent '{agent.Name}' produced no text." : answer;
    }

    private async Task<string?> RunComputeAgentAsync(
        StudioAgentDefinition agent,
        AgentModelChoice target,
        string task,
        CancellationToken cancellationToken)
    {
        string providerId = target.ProviderId?.Trim() ?? "";
        if (providerId.Length == 0) return null;
        ComputeProvider? host = _compute.Resolve(providerId);
        if (host is null || !host.IsUsable) return null;

        string model = target.Model?.Trim() ?? host.DefaultModel ?? host.Models.FirstOrDefault() ?? "";
        if (model.Length == 0) return null;

        var document = new ChatSessionDocument
        {
            Id = $"agent-{Guid.NewGuid():n}",
            Name = agent.Name,
            ModelPath = "compute",
            Provider = "compute",
            RemoteProvider = providerId,
            RemoteModel = model,
            FamilyId = "compute",
            FamilyName = host.Name,
            Mode = _document?.Mode ?? "chat",
            SystemPrompt = AgentRules(agent),
            Messages =
            [
                ChatMessage.User(task, "You"),
                ChatMessage.Agent("", agent.Name),
            ],
            Overrides = new InferenceOverrides
            {
                Temperature = agent.Temperature,
                Seed = agent.Seed,
            },
        };
        ChatMessage assistant = document.Messages[^1];

        string? validation = _computeBackend.Validate(document);
        if (validation is not null)
            throw new InvalidOperationException(validation);

        await _computeBackend.RunTurnAsync(
            new ChatBackendContext
            {
                Document = document,
                Assistant = assistant,
                UserText = task,
                Agent = null,
                SetStatus = _ => { },
                Notify = () => { },
            },
            cancellationToken).ConfigureAwait(false);

        string answer = assistant.Content.Trim();
        return answer.Length == 0 ? $"Agent '{agent.Name}' produced no text." : answer;
    }

    private static string AgentRules(StudioAgentDefinition agent) =>
        string.IsNullOrWhiteSpace(agent.Rules)
            ? $"You are {agent.Name}. {agent.Description}".Trim()
            : agent.Rules.Trim();

    private static string ChoiceLabel(AgentModelChoice choice) => choice.Kind switch
    {
        AgentModelKind.Inherit => "inherit",
        AgentModelKind.Local => $"local {choice.Model ?? "?"}",
        AgentModelKind.Remote => $"remote {choice.ProviderId ?? "?"}/{choice.Model ?? "?"}",
        AgentModelKind.Compute => $"compute {choice.ProviderId ?? "?"}/{choice.Model ?? "?"}",
        _ => choice.Kind.ToString(),
    };

    private ResolvedInference ResolveInference(
        string? familyId,
        string modelPath,
        InferenceOverrides? overrides) =>
        _inference.Resolve(
            familyId,
            modelPath,
            overrides,
            workMode: string.Equals(_document?.Mode, "work", StringComparison.OrdinalIgnoreCase));
    private static void Configure(IChatSession session, LoadedStudioModel loaded, ResolvedInference profile)
    {
        int maxContext = profile.MaxContextTokens is > 0
            ? profile.MaxContextTokens.Value
            : loaded.Config.MaxSeqLen;
        session.MaxTokens = Math.Clamp(maxContext, 64, Math.Max(64, loaded.Config.MaxSeqLen));
        ApplyLive(session, profile, loaded.Config.IsLooped);
    }

    private static void ApplyLive(IChatSession session, ResolvedInference profile, bool isLooped = false)
    {
        session.MaxNewTokens = Math.Max(1, profile.MaxNewTokens);
        session.Temperature = profile.Temperature;
        session.TopK = profile.TopK;
        session.TopP = profile.TopP;
        session.RepetitionPenalty = profile.RepetitionPenalty;
        session.RepetitionWindow = profile.RepetitionWindow;
#if SHARPMIND_SOURCE
        session.PromptLookupDraft = profile.PromptLookupDraft;
#endif
        session.ShowThinking = profile.ShowThinking;
        session.EnableThinking = profile.EnableThinking;
        session.MtpDraft = !isLooped && profile.MtpDraft;
        session.MtpDraftTokens = Math.Clamp(
            profile.MtpDraftTokens ?? SharpMind.Inference.GenerationConfig.Default.MtpDraftTokens,
            1,
            SharpMind.Inference.GenerationConfig.MaxMtpDraftTokens);
        session.ToolCallRecovery = profile.ToolCallRecovery;
    }

    private static bool LoadAffectingChanged(ResolvedInference a, ResolvedInference b) =>
        !a.Generator.Equals(b.Generator, StringComparison.OrdinalIgnoreCase) ||
        !a.Cache.Equals(b.Cache, StringComparison.OrdinalIgnoreCase) ||
        !a.Formatter.Equals(b.Formatter, StringComparison.OrdinalIgnoreCase) ||
        !a.LoadMode.Equals(b.LoadMode, StringComparison.OrdinalIgnoreCase) ||
        !a.HardwareTier.Equals(b.HardwareTier, StringComparison.OrdinalIgnoreCase) ||
        a.MaxParallelLoadDegree != b.MaxParallelLoadDegree ||
        a.UseParallelKernels != b.UseParallelKernels ||
        a.MaxContextTokens != b.MaxContextTokens ||
        a.Seed != b.Seed;

    private async Task SaveSnapshotAsync()
    {
        if (_document is null) return;
        if (IsRemote)
        {
            _store.Save(_document);
            _cacheWarning = null;
            return;
        }
        if (_session is null) return;
        try
        {
            ChatSessionSnapshot snapshot = _session.GetSnapshot();
            _document.Messages = [.. _session.History];
            ChatSessionDocument document = _document;
            await Task.Run(() => _store.SaveSnapshot(document, snapshot)).ConfigureAwait(false);
            long cacheSize = _store.SnapshotSize(document.Id);
            _cacheWarning = cacheSize > 50L * 1024 * 1024
                ? $"KV cache snapshot is {cacheSize / (1024.0 * 1024.0):F0} MB. It resumes faster but uses disk."
                : null;
        }
        catch (Exception ex)
        {
            _error = $"Session save failed: {ex.Message}";
        }
    }

    private void DisposeAudioRuntime()
    {
#if SHARPMIND_AUDIO
        _speechModel?.Dispose();
        _speechModel = null;
        _speechModelKey = null;
        LastTranscription = null;
        _supportsAudio = null;
        _supportsTts = null;
        InvalidateTtsResolution();
        _isTtsModel = null;
        _isAudioModel = null;
#endif
    }

    private void EndSession()
    {
        _work.CancelPermission();
        _work.CancelChoice();
        _streamCts?.Cancel();
        _streamCts?.Dispose();
        _streamCts = null;
        _streaming = false;
        DisposeSession(_session);
        _session = null;
        DisposeAudioRuntime();
        if (_loaded is not null)
        {
            _host.Release(_loaded);
            _loaded = null;
        }
    }

    private static void DisposeSession(IChatSession? session)
    {
        if (session is null) return;
        try { session.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        catch { }
    }
    private void Notify() => Changed?.Invoke();
}










































