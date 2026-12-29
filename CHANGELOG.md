# Changelog

All notable changes to SharpMind Studio are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased]

## [1.1.6.0] - 2026-12-29

### Added

- **SharpMind 1.1.6 engine handoff support.** Studio now exposes the opt-in
  `F16KVCacherBuilder` when the loaded SharpMind engine provides it (the
  cache planner estimates f16 at 2 bytes per element), while keeping
  `KVCacherBuilder`/f32 as the default and labelling f16's memory/accuracy
  tradeoff in the profile and tune editors. The Studio Compute host now
  supports SharpMind prompt-lookup drafting: optional per-request
  `prompt_lookup` / `prompt_lookup_draft` fields, host defaults via
  `SHARPMIND_PROMPT_LOOKUP=true` (6 tokens) or
  `SHARPMIND_PROMPT_LOOKUP_DRAFT=<1-16>`, and Studio remote chat forwards a
  session's prompt-lookup override. Both features are off by default and
  output remains identical when drafting is enabled. Existing Studio chat
  already exposed prompt lookup, and Studio had no hybrid/recurrent
  `--no-chat-batching` workaround to remove now that 1.1.6 batches those
  models; `SHARPMIND_THREADS` is inherited automatically by the engine's CPU
  thread budget.

- **1.1.6 Docker images.** `integral2u/sharpmind-server:1.1.6` (CPU),
  `integral2u/sharpmind-server:1.1.6-gpu` (also moved to `:gpu`; GPU plugin
  built from SharpMind 1.1.6) and `integral2u/sharpmind-compute:1.1.6` /
  `:latest` carry Studio 1.1.6 against the published SharpMind 1.1.6 packages.
  Images label Studio revision `1441f24` and engine revision `fdccb97`;
  `/health` smoke tests passed on the CPU, GPU and Compute images.

- **Reusable eval suites for training and any packaged model.** Training now has
  an **Evals** tab and every finished run has an **Eval** action. Suites are
  generic JSON/JSONL manifests supporting generation tasks (contains, exact,
  regex and numeric scoring with required/forbidden clauses), multiple-choice
  log-likelihood tasks, and perplexity/bits-per-byte tasks, with configurable
  chat or completion formatting and bootstrap confidence intervals. Results are
  saved as JSON and Markdown reports under `SharpMind\Evals\Results`. The bundled
  `starter-core` suite covers instruction following, arithmetic, coding,
  knowledge, safety choices and prose language modelling. Headless commands:
  `studio eval list|init|validate|<suite> <model> [options]`; `--run` evaluates
  a saved training run's export. See `docs/evals.md`.

## [1.1.5.0] - 2026-12-24

### Fixed

- **Training → Chat opens the trained model.** The Chat buttons on the Training
  page and training run panel now create a fresh local chat with the chosen
  `.smm` model instead of navigating to `/chat` and restoring the previous
  remote or local session.

- **Attached remote training metrics.** ComputeHost job snapshots now include
  learning rate, gradient norm, tokens/s and elapsed seconds from job start.
  Studio populates Learning rate / Tokens/s for attached jobs and shows the
  actual remote elapsed time instead of the attach-clock time; older hosts
  without the fields fall back gracefully.

- **Permission gates for SSH and agent delegation.** `ssh_run`, `ssh_probe`,
  `delegate` and `spawn_agent` now consult the Work permission gate, so `Ask`
  prompts, `Never`/`Off` refuse, and `Always` runs; `ssh_profiles` remains an
  ungated read-only listing. `PollProcess`, `SendProcessInput` and `StopProcess`
  still need no prompt for their own session-owned jobs, but now refuse when set
  to `Off` or `Never`. The capabilities snapshot reflects the updated gating.

- **Remote training monitor recovers from transient connection issues.** Poll
  status/log requests now have a 10-second per-request timeout and retry for up to
  two minutes, showing a retrying status instead of immediately declaring the run
  failed while the host job is still running. Artifact downloads retry four times,
  and lost contact or a failed final download is reported distinctly from a
  training failure.

- **Remote training uploads file globs and cached tokenizers.** Compute jobs now
  upload every file matched by a source glob and rewrite the source pattern to
  the host path, upload a cached tokenizer (plus prompt, skills and plugin
  inputs), and keep directory and resume uploads on absolute host paths.
  Reflection-wrapped training failures now surface the underlying error instead
  of the generic "Exception has been thrown by the target of an invocation."

### Added

- **Live capabilities and `/capabilities` refresh.** Work adds a `ListTools`
  tool that reports the tools registered for the current agent, their live
  effective permissions and source layers, whether each gated tool will prompt,
  hidden/off tool names with group/source/gating metadata, command access
  mode/allowed commands, agent-delegation behavior, and a RunShell always-allow
  wrapper-prompt warning. The new `/capabilities` chat command (alias `/tools`)
  sends a deterministic live snapshot as a user prompt
  so the agent can update its plan when permissions or tools changed after the
  initial system prompt.

- **Managed background processes and orphan cleanup.** Work adds `StartProcess`,
  `PollProcess`, `SendProcessInput` and `StopProcess`. Start uses the same
  command allowlist, path jail, permission gate and secret redaction as
  `RunProcess`. Stop accepts only a job ID owned by the calling session and uses
  the process Job Object/handle with identity verification, never a raw PID.
  Live jobs persist identity metadata in `Studio/work-processes.json`; on startup
  Studio lists processes left running by an earlier session and offers **Stop
  process** or **Leave running** per entry. Orphan stop re-verifies PID, creation
  timestamp and executable path, refuses mismatches without killing, and does not
  expose history jobs to new chats or agent tools.

- **More actionable Work tool results.** Shell and CLI wrappers now report the
  command, working directory, elapsed time, explicit timeout/truncation flags
  and truncation counts. `dotnet_build` and `dotnet_test` return parsed
  diagnostics, test counts, durations and failure messages/stack traces instead
  of raw console logs alone, and `dotnet_build` lists reported artifacts with
  on-disk existence, byte size and UTC modified time. `ReadFile` accepts numbered line ranges,
  `SearchFiles` supports offset paging with clear continuation hints, and
  `EditFile` returns success diffs or ambiguous/miss line hints.

- **Recover and follow host training jobs in Studio.** The Training page now
  lists active queued/running jobs found on configured Compute hosts, including
  jobs left running after Studio exits or started from another client. Opening
  one follows its progress, logs and loss curve in the live run panel and
  downloads the finished export; closing the view stops following without
  cancelling the job on the host. Studio still tracks one run at a time.

- **GPU Docker image 1.1.4.1 patch** - `integral2u/sharpmind-server:1.1.4.1-gpu`
  (also moved to the floating `:gpu` tag) keeps the Studio 1.1.4 host and
  SharpMind 1.1.4 packages but publishes `SharpMind.GPU` from the 1.1.5 cycle,
  adding full from-scratch GPU pretraining (#92). The CPU `:1.1.4` image and the
  original `:1.1.4-gpu` tag are unchanged; no Studio binaries were republished.
  Docker image labels record Studio revision `366049b` (`v1.1.4.0`) and engine
  revision `066d7e7` (`release/1.1.5`).

- **1.1.5 Docker images.** `integral2u/sharpmind-server:1.1.5` (CPU),
  `:1.1.5-gpu` / `:gpu` (GPU with `SharpMind.GPU` from 1.1.5) and
  `integral2u/sharpmind-compute:1.1.5` / `:latest` carry Studio 1.1.5 against
  the published SharpMind 1.1.5 packages. The 1.1.4.1-gpu patch remains
  available for hosts still on Studio 1.1.4.

## [1.1.4.0] - 2026-12-19

### Added

- **1.1.4 engine handoff support.** Studio shows canonical `Q1_0`, `Q2_0` and
  `PTQ1_0` plus the other 1-bit/ternary read formats and mixed-quant summaries.
  Ouro and Nanbeige looped models report physical/logical layers, budget KV cache
  by logical layers, and gate unsupported actions: CPU-only inference, Full load
  (Streaming disabled), no training/fine-tuning/LoRA or MTP draft, and looped
  GGUF-to-SMM conversion is refused as unverified. Speech routes through
  `SpeechModel.Inspect`/`Open` with structured `TranscriptionResult`, model
  capability-driven audio/TTS support, voices, language/context/VAD options and
  a missing-VAD diagnostic. Plugin `[ToolSecret]` parameters are discovered,
  surfaced with invalid-declaration warnings, mapped to Vault entries in Settings
  and supplied only at call time through `IAgentBuilder.ToolSecretResolver`.

- **Updated 1.1.4 handoff: SenseNova-Loop, on-device 1-bit GPU and practical IQ
  targets.** `sensenova_loop` models show the **SenseNova Loop** family, the
  partial-loop badge (`32 stored layers, interval [4,28) x2 (56 logical
  executions), 2-stream mHC`) and layer details, and inherit the looped gates
  (CPU-only, Full load, no training/LoRA/MTP). Tune estimates count only the
  full-attention logical slots as KV cache and add the fixed DeltaNet state for
  the other slots (SenseNova-Loop: 14 KV slots + 42 DeltaNet state slots).
  GGUF-to-SMM conversion is enabled for every looped model (Ouro, Nanbeige and
  SenseNova-Loop); SMM-to-GGUF export works for whole-stack Ouro/Nanbeige and
  is refused for partial-loop/mHC SenseNova-Loop. The
  Quantize target list adds the practical `IQ4_NL`, `IQ4_XS`, `IQ3_S` and
  `IQ3_XXS` encoders. The seven 1-bit/ternary formats now stay on the GPU for
  non-looped models, so no CPU-fallback notice is shown for them.

- **Studio cleanup for local models and the composer.** Local model names no
  longer fall back to GUID hashes, `models` folder names or short unusable
  metadata: unhelpful names are replaced with the clean file stem minus the
  quantization suffix. Architecture templates and training jobs now have a
  settable **Loops** parameter (physical layers x loops) with the explicit
  looped-training refusal; templates seeded from Ouro/Nanbeige keep their real
  loop count. Chat's attach and mic buttons use icons, and the working spinner
  sits at the end of the composer instead of between buttons.

- **Paid Studio plans, session counts and Work chat limits.** Studio reads the
  account plan summary (active sessions, Work chats, concurrent requests and
  guest seats) and enforces the Work chat limit per plan before creating a Work
  chat or promoting a Chat to Work: Local 3, Free 3, Studio Remote 5, Starter 10,
  Standard 25, Pro 50, Internal unlimited. Existing Work chats stay readable
  after a downgrade. Plan actions open the web account page with the Studio
  Remote / Starter / Standard / Pro labels, and the hosted inference catalog,
  balance and top-up panels appear when the server enables the `inference`
  feature.

- **Company mode.** A third workspace beside Chat and Work, with its own mission,
  org chart and agent roster. Units nest to arbitrary depth, roles reference
  existing agents, and each company has its own handbook, decisions, artifacts
  and runs. Managers prepare plan drafts, the Executive Assistant consolidates,
  and the CEO approves the first plan before execution. Work runs sequentially;
  reports and escalations are the default timeline, with a per-company **Show all
  activity** toggle. External access is off by default and HTML artifacts open in
  a sandboxed preview. Offline gets one company;
  a signed-in free account gets three and can use samples; Studio Remote gets ten
  and personal templates; internal accounts are unlimited.

- **Company templates.** A company can be saved as a local JSON template and used
  again later. Personal templates keep the owner's model choices, include the
  editable handbook, and remap every unit, role and agent id on import. The
  Entertainment sample defaults every agent to Inherit and is available to
  signed-in free accounts. No runs, decisions, artifacts or model binaries are
  stored in a template. The wiki has a new Company guide and a playable game
  example from the first Entertainment run.

- **Company git repositories.** A company can be connected to a git repository
  and publish its deliverables. The working copy lives in the company workspace
  at `Repository`, so agents can write into it with relative paths. Connect
  clones or pulls. When a run finishes, the CEO gets a **publish decision**;
  approving it commits and pushes, and the Executive Assistant can decide when
  autonomy allows. Each cycle gets its own folder and appends a line to the
  repository README, so the repository becomes a catalogue. The branch is
  optional and blank uses the repository default. The repository structure is
  left to the company and its mission; if the units write nothing, the app stages
  the prototype and executive report under `deliverables/<name>/`. Authentication
  uses the machine's git credentials or SSH agent; no token is stored. The
  Entertainment sample is now **Entertainment — Retro Arcade**, starting as
  **SharpMind Entertainment**, with a Release unit that publishes free games.
  Every company has its own **Use example** directive, and companies can be
  renamed in the editor. SharpMind's own games publish to
  [SharpMindEntertainment](https://github.com/Integral2u/SharpMindEntertainment).

- **Company showcase page.** SharpMind Entertainment's GitHub Pages home is an
  80s-style arcade with one cabinet per published game, a play link and a report
  link, plus a link back to the SharpMind Studio wiki. A new **Showcase Curator**
  role in the company owns the page; the CEO's publish decision commits it with
  the game, so the showcase grows without replacing earlier entries. The Company
  wiki now links to the live arcade.

- **Post updates for a completed cycle.** The Final product panel now has a
  **Post update to this cycle** box. It creates a focused update run with
  Engineering, QA and the Showcase Curator, reuses the existing
  `deliverables/<game>` folder, replaces the game and report, keeps a single
  README entry and updates the existing showcase card in place. It does not
  create a new game folder.

- **Company console layout.** The company page now has a pinned CEO and Executive
  office strip with a horizontal team carousel. Clicking a team opens its task,
  artifacts and a team-specific guidance box; the Executive office box sends
  guidance to the remaining units or opens the company editor. Pending decisions
  sit directly under the run status. Timeline and artifacts are collapsible. The
  Welcome page mode cards fit on one row and are taller. A role call that times
  out becomes a CEO retry/skip/stop decision instead of failing the whole run.
  The Executive office also has a **standing instruction** box that appends a
  permanent rule to the handbook; the Executive Assistant and every unit apply it
  on every task. Next-cycle planning automatically includes the previous QA
  report. Each team detail has a collapsible activity feed and a live line for the
  role currently working.

- **Company autonomy and alignment.** Every run now starts at a CEO gate by
  default, and a company can opt into Executive Assistant autonomy for run starts
  and failed units. Autonomy only applies when the Executive Assistant's authority
  is **Decide**; external access and spend still go to the CEO. Any unit can pause
  for a CEO checkpoint; approving it locks the concept for later units. Later
  units receive earlier summaries, artifact paths, short excerpts, the locked
  concept and CEO guidance, and are told not to invent a divergent concept. Empty
  answers are failures. A failed unit produces a decision: retry once, skip, stop,
  or ask the CEO. The CEO can interrupt after the current unit, send guidance,
  edit the company while paused, and resume. Units carry free-text acceptance
  criteria plus an optional checklist, and the timeline and unit cards show
  delivered, retried, skipped and failed quality states.

- **The assistant knows the date and time.** Every Chat and Work turn now carries
  the current local date, time and time zone, plus UTC, in the system prompt.
  `GetCurrentDateTime` is available in Chat as well as Work for an exact time
  later in a long conversation, and is allowed by default because it is
  read-only.

- **Company agent chat.** Each team detail now has an **Agent chat** log beside the
  activity feed. It shows the task, each finished assistant turn, the provider's
  reasoning when it streams separately, every tool call with its arguments, and
  every tool result. While a role is still streaming, a **Live** card shows the
  text and reasoning being written. The log is stored per run and unit under
  `Artifacts`, so it survives a reload; the raw system prompt is never stored.
  The Executive office shows the same log for the Executive Assistant.

- **SharpMind Arcade desktop app.** A new WPF + WebView2 shell in the solution
  opens the live Retro Arcade showcase and shows the cabinet selection, with a
  permanent header (back to cabinets, controller mapping, Support, Open on web).
  On the cabinet selection the D-pad/left stick moves a lime highlight and A or
  Start launches the selected game; Back/View returns to the cabinet selection
  from any game. **Controls** maps standard controller buttons to keyboard keys
  (Space, Enter, R, P, Esc or None), while the clickable **PAD / NO PAD** status
  opens the separate **Pad** mapping window that assigns physical XInput
  buttons (A, B, X, Y, Start/Menu, Back/Select, LB or RB) to the logical A, B,
  X, Y, Start and Back actions. Directions stay fixed as D-pad/left stick to
  arrow keys. Both mappings are remembered in
  `%LOCALAPPDATA%\SharpMind\Arcade\controls.json`. Keyboard and pad stay usable together:
  header buttons do not take keyboard focus and focus returns to the game after
  navigation, closing the mapping window and window activation. App-mode styling
  is injected before the home page's first paint and the loading overlay waits
  until the cabinet script has run, so the full showcase never flashes; a slim
  one-line `THE ARCADE THAT BUILDS ITSELF.` banner heads the cabinet view. The
  app has its own neon joystick icon (`SharpMind.Arcade.ico`, generated by
  `scripts\ArcadeMark.ps1`) for the executable and Store tiles. Includes a Store
  MSIX build script (`scripts\build-arcade-msix.ps1`).

- **Native in-app plan picker.** Studio now shows the four paid plans
  (Studio Remote, Starter, Standard and Pro) with prices, limits and current
  plan state directly in Settings → Account, with the web account page kept as
  the fallback. Free accounts can start checkout, paid accounts can switch
  plans, and cancel/resume and the Stripe billing portal are available without
  leaving Studio. Hosted inference catalog, balance, top-up and usage panels
  appear automatically when the server enables the `inference` feature.

- **Retain compute checkpoints locally.** Training settings add **Retain
  compute checkpoints locally** for saved jobs and Checkpoints & splits. A
  Compute host keeps step checkpoints and Studio mirrors them into the local
  training folder; when a local checkpoint is available, remote resume uploads
  it automatically. ComputeHost gains checkpoint list/download endpoints, so
  remote checkpoint retention requires the updated host image.

- **Company Builder chat.** The company editor includes a collapsed **Builder**
  group with its own prompt, history, stop/status line and the same compact
  provider and model selects as Chat. The Builder returns a structured draft
  that updates the company name, mission, example directive, handbook, units,
  agents and roles as an unsaved draft until **Save company** is clicked. The
  selected model runs the Builder chat and becomes the default model chain for
  newly created agents when the company had no agents yet.

- **Resume from checkpoints by default.** New and fine-tune training jobs now
  start with resume enabled (fine-tune **Start fresh** is off by default), so a
  retained or local checkpoint is picked up without changing the job first.

### Changed

- **The unenforced spend limit is hidden.** The company header no longer shows a
  spend limit. The budget fields stay in the company data for a later release,
  when enforcement lands.
- **The untested Software team sample was removed.** The Entertainment sample now
  ends at QA and the CEO publish decision, and it no longer carries a
  repository-specific Release Manager. A sample has no repository, and a
  showcase/release agent cannot work without one; connect a repository and add a
  showcase agent if you want automated updates. The sample now uses the same
  40-call review budget as the default.
- **Account and shell polish.** Subscription cancellation and account deletion
  are handled in-app with warning dialogs (deletion requires the account
  password), the non-refundable plan wording is shown in Studio, and Settings →
  Account holds the collapsible monthly/recent usage and credit panel. Account
  details use a compact multi-row layout. The top bar is sticky, the sidebar
  scrolls, the Wiki link moved to the top bar, the unused footer/account links
  were removed and the WPF window maximise size is clamped to the current
  monitor. Hosted inference that is disabled or not yet enabled is shown as a
  state rather than an error.
- **Company console polish.** The mission now uses the full header width with
  the action buttons on their own bottom row, empty missions omit the heading,
  new blank companies open with the editor visible, and the company header
  buttons are ordered All companies → Edit → Save as template → Delete company.
  Delete confirmation requires a deliberate choice.
- **Artifact discovery and preview.** Files written by company role tools under
  a run's `Artifacts` folder are discovered recursively and included in the
  run's product and artifact panels even when an agent did not report their
  path. Any HTML artifact is previewable when the template `prototype/index.html`
  is absent.
- **Build and images.** The main solution keeps the SharpMind Arcade projects,
  and the Docker image definitions carry the updated 1.1.4 labels and Compute
  host checkpoint support. The installer solution now includes the Registry and
  Contracts projects so an MSI build compiles against the current client tree.

### Fixed

- **Company role runs no longer fail while another part of the run is saving.**
  Status snapshots and the run loop could write the same JSON file at once, and
  both used one `run.json.tmp` path, so the slower move raised `Access to the
  path is denied`. Writes now use a unique temp file, hold a process lock, retry
  a transient lock, and a failed activity snapshot no longer aborts the agent
  turn. Each role also honours a tool-call budget, then finishes as text instead
  of looping until the timeout.
- **Large company builds are no longer cut off at ten minutes.** A single-file game
  can stream for longer than the old cap, and the Engineering role was killed
  while it was still writing. A role now gets 25 minutes, every timeout is written
  to the company error log, and the live chat shows what the role was doing before
  the timeout.
- **Review roles no longer run out of tool calls before writing.** QA spent its
  twenty calls reading the build and then could not save the report. The default
  per-role cap and new seeded company agents now allow forty calls; an existing
  agent's **Max tool calls** can be raised in the company editor.
- **A locked unit concept starts at the recommendation.** An ideation report often
  opens with a note about a missing artifact or a prior-work conflict, and the
  old extraction locked that note as the concept. It now starts at the
  recommendation or selected-concept section, so every later unit sees the
  chosen game first.
- **Delete needs a deliberate yes.** Deleting a company or a run now opens a red
  confirmation with **Yes, delete** and **No, keep it**. Enter does not confirm a
  destructive dialog, and **No, keep it** is focused first.
- **The company console stays live during a run.** Approving a plan or a
  checkpoint no longer blocks the page, so guidance, pause and stop remain usable
  while the units work.
- **Builder drafts always include a company name.** Builder replies require a
  full replacement name instead of treating it as optional, so accepting a
  draft no longer leaves the placeholder **New company** behind.
- **Existing runs show tool-written deliverables without re-running.** The run
  panel reads the artifacts folder as well as the stored artifact path list, so
  files such as a generated calculator HTML page and its README appear with
  Preview/Open immediately.

## [1.1.3.0] - 2026-12-05

### Added

- **Akamai Cloud (Linode) Compute hosts.** Settings > Providers > Compute adds an
  **Akamai Cloud (Linode)** host type. With a Linode API token, Studio reads the
  account, regions, types, images and profile SSH keys, creates a cloud firewall
  for TCP 22/8080/5117, deploys a Linode with an existing SSH key, attaches the
  firewall, waits for the public IPv4 address, and runs the normal Docker/NVIDIA
  SSH setup. The host card can refresh or destroy the instance, and the idle
  teardown countdown now covers Akamai as well as Vultr. Akamai instances appear
  on the Compute page and in the left menu beside Vultr instances, with hourly
  and spent totals. GPU types are shown only in regions that advertise GPU
  Linodes. The wiki has a new Akamai guide and the provider comparison lists the
  new host type.

- **Native Work search and opt-in SSH tools.** The built-in `SearchFiles` tool now
  supports regular expressions, case-sensitive matching and an `include` glob,
  respects `.gitignore`, skips build folders and binary files, streams lines and
  limits each expression in time. It needs no `rg` executable. A new
  **Remote · SSH** tool group adds `ssh_profiles`, `ssh_run` and `ssh_probe` for
  Compute hosts that already have an SSH address and saved credentials. The tools
  run in-process through SSH.NET, never accept a host or key from the model, cap
  output and command time, and start **Off**; enable the group in
  Settings > System > Tools or per project. No Compute deployment path changed.

- **Publish trained models to HuggingFace.** Training has a new **Publish** tab.
  It converts an `.smm` export to GGUF, quantizes it (F16, Q8_0, Q6_K, Q5_K,
  Q4_K, Q4_0 or Q2_K), and uploads it under a configurable name such as
  `model_Q8_0.gguf`. The commit also contains a generated model card, a
  `sharp-mind.json` metadata sidecar and a `.gitattributes` with LFS rules.
  Repositories are private by default with public as an option. The optional
  source `.smm` upload is off by default and requires an explicit confirmation
  when it contains plugins, skills or a system prompt. Publishing a second
  quantization to the same repository adds the new GGUF, keeps the previous
  files, and lists them in the refreshed model card. A token that cannot create
  repositories can still publish to an existing repository; the error otherwise
  explains the missing Write/create permission. Publish buttons on finished
  runs and model rows open the tab with the export preselected. Successful
  publishes are recorded in `Training/publish-history.json`, so the last
  repository and commit links remain visible after a restart; **Check** reports
  whether a repository exists and whether it is public or private, with a direct
  visibility-settings link.

- **Voice selection in Chat and Work.** A local speech model now shows a voice selector
  beside the model picker, with the full voice list from the projector, and the
  Session options keep the language, frame cap, temperature, top-k and seed.
  The Home landing page and the Chat/Work welcome composer show the same picker
  before the first message, so a new ZONOS3 chat starts with its named voices and
  an LFM3 chat starts with female/male; the chosen voice is stored in the new
  session. Projectors must match the backbone architecture, so an LFM3 chat no
  longer lists ZONOS3 voices (or the reverse), and a non-speech model such as
  TinyLlama no longer shows a voice picker at all. Provider, model, voice (or
  reasoning) and session stay on one row at desktop widths.
  Speech models synthesize automatically in Work as well as Chat. ZONOS3 loads the
  float-resident backbone path used by the engine TTS probe instead of the quantized
  resident path, which could collapse speech into a low tonal output. Interrupt
  stops a speech run promptly, even during a long frame or codec pass, and a new
  speech run waits for any abandoned pass to finish.

- **Reasoning effort for remote models.** Remote chats now offer a **Reasoning**
  picker with only the efforts the selected model advertises (for example
  Default / None / Medium / High, or Default / Low / High / Max). The selector is
  on the Home landing page, the Chat/Work welcome composer and the chat header.
  Both catalog shapes are read: OpenRouter's `reasoning.supported_efforts` and
  OpenCode's `capabilities.reasoning.effort`. The catalog is cached per app
  session and fetched without a key first, so a stale key cannot hide the menu.
  Requests send `reasoning: { effort }` on OpenRouter and
  `reasoning_effort` on OpenCode. Switching to a model that does not support the
  saved effort clears it instead of sending an invalid value.

- **Per-agent voice.** An agent with a local speech model in its chain now has a
  **Voice for spoken replies** picker directly under the model-chain rows in
  Labs > Agents. When that same speech model is the loaded chat model, a
  delegated turn also attaches a WAV copy of the agent's answer to the chat.
  Agents with no speech model keep the previous text-only behaviour.

- **CPU repack controls and faster first token.** Full local loads now prebuild the
  wide kernel repacks before the first token and show `Repacking weights x%` in the
  load progress; Streaming loads skip the prebuild. The inference editor adds
  **Prebuild wide repacks** (on by default), **Evict raw after repack** (off; full
  loads only, one transformer per weights), and on the System profile the
  process-wide **Byte Q4_K kernel** (off) and **Repack budget** (4 GiB default,
  shared by cached models). The model cache key includes the new layout options.
  The engine also moved top-p threshold selection to quickselect and releases
  repack budget when a transformer is disposed.

- **A2UI interfaces.** Google's declarative agent-to-UI protocol is on by default
  in Chat and Work. A model can emit a fenced `a2ui` block; Studio validates it,
  keeps the JSON in a chat artifact and renders native Text, Column, Row, Card,
  Divider, List, Button, TextField, CheckBox and ChoicePicker components. Fields
  bind with JSON Pointer, buttons produce events rather than executing tools, and
  reopening a chat restores the surface. MCP tools can also return
  `application/a2ui+json` resources with `_meta.ui.resourceUri`; Studio caches the
  template, applies `updateDataModel` and routes button events to the server's
  `a2ui_action` tool. Payload size, nesting, component count and data model size
  are capped. Custom catalogs, scripts, HTML, external media and direct
  `callMcpTool` actions are not accepted. Settings > UI & Appearance has an
  **Agent interfaces** switch; the old Labs playground remains in the source for
  development but is not linked.

- **Microsoft Store availability.** SharpMind Studio is now listed in the
  Microsoft Store. The site, wiki and README point there for the primary
  download; the MSI and ZIP remain on GitHub Releases for direct and offline
  installs, and the in-app version link opens the Store listing.

- **Settings layout for the new harness.** Window behaviour now lives under
  **UI & Appearance**; the appearance and MCP panels are collapsible. System
  tools uses the same four-state controls and badges as the project editor, and
  the System command line is inside the System tools group.

- **Canary runs are steerable, and the Tests list can be pruned.** While a
  canary run is going, **Skip current** stops the active model, marks it skipped
  and leaves the rest for **Continue**; **Clear results** empties the current
  canary table without deleting saved runs. The Tests page has a cleanup policy,
  **Keep fastest (per model)** or **Keep last (per model)**, and every family has
  its own **Clean up** button so one family is pruned without touching the
  others. Linked tool-probe runs are removed with their benchmark.

- **Chat commands.** Typing `/` in the composer opens the command list.
  `/new`, `/model`, `/system`, `/rename`, `/delete` and `/stop` run locally and
  are never sent to the model; an unknown command is refused instead of becoming
  a prompt. Partial commands accept the highlighted item, while a fully typed
  command runs as written. The landing composer and a new Chat/Work conversation
  support `/chat`, `/work`, `/model`, `/new` and `/clear`. `/help` and `/options`
  were removed: `/` shows the list, and the Options button opens the panel where
  it exists.

- **Context references in chat.** Typing `@` adds a readable file, and in Work a
  folder, the project memory or an enabled skill, as a composer chip. Work paths
  go through the same context read permission as its file tools; folder context is
  capped by file count and size, and a remote chat says that the context will
  leave the machine. Context can be removed before sending, and a context-only
  turn sends a short default prompt. The landing page and the new-conversation
  composer use the same `@` choices, swap them when Chat/Work changes, and drop
  context that no longer belongs to the selected mode. `@skill` is always visible
  in Work; with no configured skills it opens a markdown file picker and attaches
  the chosen file as skill context, while a configured skill can be picked from
  the list or added from a file. The separate **@ Context** button was removed.

- **Compact file controls in chat.** Every message bubble has a copy button that
  appears on hover. Created files and generated artifacts appear as 24 px themed
  icons at the top left of the bubble; the first four are shown and a `▼` opens
  the rest. Each file has a menu for **Preview**, **Save as**, **Open** and
  **Open folder**, with a native save picker for the chosen path.

- **Model fallback chains for specialist agents.** A custom agent's model is now
  an ordered chain of **Inherit**, **Local**, **Remote** and **Compute** targets.
  New agents start with Inherit; missing local files fall through to the next
  target instead of making the agent unavailable. The Labs → Agents editor can
  add, remove and reorder targets, and the table shows the effective chain. Each
  agent also chooses whether it is available in Chat, Work or both, and its tool
  permissions use the same Inherit/Off/Never/Ask/Always editor as Settings →
  Family and Settings → Model. The Project tools panel uses that same editor for
  the project layer, so a tool can be inherited, hidden, refused, prompted or
  allowed without the old enable/disable checkboxes. The page now frames the work
  agent as the delegate between you and the specialists.

- **Archive and recover Work projects.** Work projects stay in the sidebar even
  with no sessions. The project actions dialog offers Archive and Delete
  permanently; Archive moves the whole folder to Settings → System → Archived
  projects, where it can be recovered or deleted. A session's move arrow sends it
  to another Work project; Chat sessions are promoted to Work, Work sessions
  cannot move to Chat, and an existing target session id is refused rather than
  overwritten. Creating a project with the same name as an archive offers
  recovery, or a fresh project that removes the archive.

- **Multi-step tool work is no longer cut off at ten calls.** The main session
  and remote turns keep going until the model finishes. A saved agent has a
  **Max tool calls** setting (0 = unrestricted), and `spawn_agent` accepts an
  optional `max_tool_calls` budget, so a session can still restrict a specialist
  it creates.

- **Medusa head calibration and persistence.** Selecting the Medusa generator
  can now load a calibrated head sidecar: chat sessions pass the head count,
  path and model fingerprint through to the builder. `studio medusacal <model>`
  trains heads as a cancellable run with per-epoch progress and writes the
  sidecar where chat looks for it, so a session does not recalibrate.

- **OAuth for HTTP MCP servers.** An HTTP server can sign in with OAuth 2.1:
  protected-resource and authorization-server discovery, dynamic client
  registration, authorization code with PKCE in the system browser, a loopback
  redirect, encrypted token storage and refresh. A pre-registered client can
  supply its ID and use the displayed redirect URI.
- **MCP runtime check.** **Check runtime** resolves the command through PATH and
  PATHEXT and reads a known runtime's version, so a missing Node or uv is a clear
  message. It never installs a runtime and never executes an arbitrary server
  just to probe it.
- **HTTP MCP servers, and a transport layer that can grow.** MCP servers can now
  be a local stdio process or a Streamable HTTP endpoint. The client, JSON-RPC
  session and transport are separate, so a server is no longer tied to a child
  process. HTTP headers accept `%vault:NAME%`, and the project's Run permission
  is still the connection gate for both types.
- **MCP presets.** The add form can start from Filesystem (Node), Git (uv),
  Remote HTTP or Custom. The preset fills the command, arguments and headers and
  says which runtime it needs; Studio never installs it or connects on its own.
- **Softshell and a project command allowlist.** Work can now run CLI tools from a
  familiar shell command line. Studio parses the command itself, supports pipes,
  `> >> < 2> 2>&1`, `&& || ;`, `cd`, `pwd`, `echo`, `mkdir`, `rmdir`,
  `rename`, inline `NAME=value` and
  `%vault:NAME%`, and starts each program directly. It never launches PowerShell,
  cmd or bash; command substitution, backticks, here-docs, background jobs and
  globbing are refused. Commands and redirection targets stay inside the project
  contexts, pipes are buffered, and one timeout bounds the whole command. A layer
  allowlist adds or removes executables and aliases with fixed arguments; shells
  are never allowed and interpreters need an explicit flag. Typed wrappers
  (`git_status`, `git_diff`, `git_log`, `dotnet_build`, `dotnet_test`,
  `rg_search`) are registered ahead of the generic shell when the matching
  executable is allowed. `cd` persists across calls in a Work session; a new
  session or project starts at the root. Wrappers and `RunProcess` start in that
  directory unless the call overrides it. Command access is **Restricted** by
  default at System: an empty effective allowlist refuses every external command,
  and `RunProcess` must resolve through the policy. **Unrestricted** is an
  explicit layer choice that ignores the allowlist for `RunProcess`; the
  softshell stays off, while installed wrappers remain available and can be
  disabled individually under Enabled tools.
- **Layered command access.** Command mode and the allowlist now follow
  System → Project → Family → Model → Session. Each layer can inherit, restrict
  or widen; commands flow down, lower layers can add local commands or disable
  inherited ones, and the nearest definition wins. A command disabled above
  cannot be re-enabled below.
- **Vault for named secrets.** Settings → Vault keeps API keys, host tokens,
  SSH passwords, passphrases and Docker Hub tokens under a name. Values are
  encrypted on this PC for your Windows account and are write-only after saving.
  A provider or compute field can use a secret from the Vault instead of an
  inline value, and the Vault lists what references each name before you delete
  it.
- **Commands can use a secret without seeing it.** A RunProcess command, an MCP
  server command/argument/environment value, or an MCP tool argument can contain
  `%vault:NAME%`. Studio expands it once, just before the process or request
  starts, and removes the value from captured output and tool results. A missing
  name refuses to run instead of passing the literal reference.
- **MCP servers stop when idle.** Each server has a **Stop when idle** choice
  (5, 15, 30 or 60 minutes, or **Never**), both when adding it and in its row
  in Settings. A background sweep stops the process once the timeout passes;
  **Never** keeps it running until Studio exits.
- **Training parameters explain themselves.** Hovering a field in Training now
  says what it does: FFN width, KV heads, grad accumulation, LoRA alpha, the
  validation and exam splits, checkpoint retention, and the rest of the model,
  data, optimisation, precision and output fields.

### Fixed

- **Artifact popovers close on an outside click.** The per-message artifact menu
  now closes when the prompt input, header or any other control is clicked, and
  the click still reaches that control, so the composer focuses on the first try.
- **OpenRouter chats are no longer mistaken for Compute chats.** The computed
  provider id is exposed only for Compute sessions; an existing remote chat now
  keeps its provider model picker, welcome composer and reasoning options.
- **Provider switches bind to state.** Home and the Chat/Work welcome composer
  now render the provider picker from one value instead of per-option
  `selected` attributes, so choosing Local, a remote router or a Compute host
  updates the model list instead of snapping back to the previous source.
- **An open chat can change source.** Chat and Work now have a source picker in
  the header beside the model. Switching Local, a remote router or a Compute
  host keeps the transcript, system prompt and session settings; speech voice
  overrides survive the round trip.
- **A missing Vault reference in a shell builtin is refused.** `echo
  %vault:NAME%` now reports the missing secret instead of printing the literal
  placeholder; the same check already guarded external commands.
- **Process warnings stop following a finished process.** A process that starts
  under Studio while a tool runs no longer leaves a permanent banner: the
  warning closes itself when the process exits. It now offers
  **Disable / Ask / Allow / Allow always**, and Allow always keeps the originating
  tool quiet for the rest of the app session.
- **Command rows have the same permission choices.** An inherited or local
  command can be set to **Inherit / Disable / Ask / Allow / Allow always**.
  Inherit follows the parent definition, Ask prompts, Allow skips prompts for
  the app session, Allow always persists, and Disable removes the command.
- **Stray folders under `runs` no longer break Home, Test or startup.** The run
  catalog now lists only directories that contain `events.jsonl`; a folder made
  by a shell test or by hand is ignored instead of throwing a missing event
  stream. This was why the desktop shell could report that Studio did not become
  ready while the server log showed a `/test` exception.
- **New Work projects prompt for Run instead of silently refusing.** The default
  context starts with Execute = Ask, so the first command shows the normal
  Deny/Allow/Allow always prompt. Existing projects keep their saved Run setting,
  and the Command line panel offers a one-click Ask setup when a tool or the
  context is still blocked.
- **Image attachments use a maintained decoder.** SixLabors.ImageSharp 3.1.7
  carried several high-severity decoder advisories, and the patched 3.x release
  requires a build-time Six Labors licence key. Image decoding and resizing now
  use SkiaSharp, which is MIT-licensed and keeps WebP, JPEG, PNG, GIF and BMP
  support. The native library adds about 12 MB to the package.
- **Bench throughput was reported per streamed fragment.** A generator can emit
  two tokens from one forward, so the next fragment arrived with ~0 ms and the
  chart spiked past 1000 tok/s while the real rate was under 1. Steps now report
  the cumulative rate since the measurement window opened. A bench also warms
  the decode loop before the measured window, so tier-0 JIT is not counted.

- **Performance presets preferred the slower int8 cache.** Cache selection now
  prefers float KV whenever it fits, falls back to int8 only when that keeps the
  requested context, and switches to Streaming when the weights themselves
  exceed the budget. Existing system defaults of Speculative + Int8 are migrated
  once to Standard + float KV; a later explicit choice is left alone.

- **The Speculative option forced greedy decoding.** It now uses the engine's
  Standard path, so temperature, top-p, MTP and prompt-lookup drafting behave
  like the standard generator.

- **Windows `.cmd` and `.bat` MCP launchers could not start.** `npx`, `dnx` and
  other command-script shims need `cmd.exe`; launching them directly with
  redirected stdio failed. Studio now resolves the shim and wraps it correctly,
  including paths with spaces.
- **Stopping an MCP server left its tools in the list.** An idle stop disposed
  the process or session but did not remove the registered tools, so the model
  could call a tool belonging to a server that was no longer running. A stop now
  clears that server's tools.
- **MCP tools ignored Never and Ask.** Only Off was honoured; a tool set to
  Never still ran and one set to Ask never prompted. MCP calls now go through
  the same permission gate as built-in tools, using the project's Run
  permission.
- **MCP was buried and its tools were hard to allow.** The server panel sat at the
  bottom of Settings, under Inference and System defaults, and connecting a server
  did not refresh the tool list until a reload. MCP now has its own Settings panel:
  add a server, Connect, then set each tool to Off, Never, Ask or Always right
  there. Connecting still needs the project's Run permission, and the same
  permissions are visible in Work under Tool permissions.
- **Delegated agents did not receive MCP tools.** A specialist got the file,
  web, process and plugin tools but not the MCP tools its parent had. Agents
  now inherit the ones you enabled, subject to the agent's own allow list; an
  agent still cannot grant itself a server tool.
- **An enabled MCP tool could fail on the second turn.** The tool schema cached
  from the server was registered with the model builder directly, and a JSON
  node can only have one parent, so registering the same tool again threw. The
  schema is now cloned for each builder.
- **The model pickers in Training and conversion were unordered and truncated.**
  They listed the 50 most recently written files, newest first, and only the top
  level of `Models`, so an older model — or one inside a subfolder — could not be
  found at all. They now list every `.smm`, `.gguf` and `.smlora`: `Models` is
  scanned recursively, the training folder at the top level only, and the result
  is sorted by name. The list refreshes after a download, a conversion or a
  finished run writes a file.
- **Vultr showed only the first page of plans.** `per_page=500` is also the API
  maximum and the plans catalogue is larger than that, so the tail — where the
  GPU shapes people go looking for sit — was never listed. Every list endpoint
  now follows `meta.links.next`, and the plan picker has a search box and a count
  of plans hidden because the selected region does not offer them.

## [1.1.2.0] - 2026-11-15

### Added

- **Tune from Tests** - every run row on the Tests page has a **Tune** button,
  and each family or model group has **Tune all**. A run with a tool
  probe tunes Work; the rest tune Chat. Progress and cancellation are shown in
  the filter panel.
- **Sortable Tests tables** - each group on the Tests page has the same
  sortable column headers as the dashboard: run, subject, status, tool,
  tok/s, steps and when.
- **Model actions** - the Settings model panel and a run detail now offer
  **Tune**, **Chat** and **Work** for the model in view. Tune runs the measured
  presets and saves them; Chat and Work start a session with the tuned
  Balanced profile.
- **Checkpoints and exports in Chat** - the run panel lists the finished model
  and the newest checkpoints. **Add to Models** copies a `.smm` into the Models
  folder, **Chat** opens a chat with it, and **Send to host** uploads it to a
  Compute host and activates it there. The Models tab offers the same for files
  in the Training folder. Fine-tune checkpoints are adapters only, so the panel
  says to export a merged model instead.
- **Training form follows the run** - coming back to Training restores the
  active run's inputs, or the last Improve draft, instead of showing defaults.
  The run panel also explains a missing validation line: either no split was
  set or the split produced no held-out documents, and the run log says which.
- **Random seed** - the job editor has a **Randomize** button next to **Seed**
  for a fresh split, batching order and weight initialisation.
- **Remote provider profiles** - OpenRouter and EuroRouter keep separate API
  keys, base URLs and model lists. The existing `openrouter.json` layout is
  migrated into the OpenRouter profile on load, and each chat document records
  which remote profile it uses.
- **EuroRouter (beta)** - a second integrated router with
  `https://api.eurouter.ai`, an `eur_...` key and its own model picker. Fetch
  models works before a key is saved; **Test key** validates the saved key with
  `GET /api/v1/key` without spending credit and reports the remaining balance.
  Responses carry EUR cost, and a 402 shows a clear balance message.
- **OpenCode Go** - the third integrated router, using the OpenAI-compatible
  endpoint at `https://opencode.ai/inference/go/openai/v1` and a Console API
  key. Fetch models reads the Go catalogue, including free models, and
  **Test key** checks the catalogue because Go has no balance endpoint. Studio
  sends `x-opencode-session` per chat for routing and prompt cache, and the
  model list understands the gateway's `limit.context`, `capabilities.tools`
  and per-million `cost` shape.
- **Agent names follow the CUI** - the assistant is named from the sampling
  temperature using the same Greek tiers as the old CUI: `Alpha` through
  `Epsilon`, with `Delta` when no temperature is set. The name is shown above
  each reply instead of the generic "Model", and temporary sub-agents keep the
  `{Deity}-{Tier}` form such as `Athena-Alpha`.
- **New chat starts clean** - **New chat** now closes the open document and
  returns to `/chat` or `/work`, so the session links in the sidebar work
  immediately. Work moves the button next to **New project**, and the sidebar
  shows the open project above its chat and work lists. A new session keeps the
  provider and model used last instead of falling back to OpenRouter's default.
- **Composer layout** - **Attach** sits beside **Send** on the new-chat screen
  instead of below a full-height send button. Agent-question choices are a
  vertical list, so long options no longer wrap into an uneven row.
- **Tool permissions** - every Work tool has four states: **Off** hides it from
  the model, **Never** keeps it visible but refuses every call, **Ask** prompts,
  and **Always** permits. The project panel shows a segmented control per tool
  and one per group that applies to every tool in it. Overrides chain from the
  agent through session, model, family and project to the Studio defaults, and a
  context folder set to **Never** refuses whatever the tool says. A tool set to
  **Always** is not downgraded by a folder that only asks. An agent that asks for
  more than the session allows raises a prompt that is never remembered.
- **MCP servers** - Settings > System > MCP adds stdio servers with a command,
  arguments and environment. **Connect** starts the process and needs the project's
  **Run** permission; the tools it advertises join the normal tool list under an
  `MCP` group and stay **off** until you enable them. Names are namespaced per
  server, and Studio gates the call, not what the server does with it.
- **Attachments on remote providers** - images, documents and generic files are
  sent as OpenAI content parts built from the artifact's bytes and media type:
  `image_url` for images, `file` for PDFs and anything else, inlined text for text
  and code. No local path is ever sent. Audio still needs a local audio model to
  transcribe first.
- **MTP drafting** - a model with a multi-token prediction head uses it by default.
  The profile editor has **MTP draft** (On, Off or inherit) and the draft chain
  length (1-8, blank means the engine default of 4). Tuned presets set 6, 4 and 2
  for Performance, Balanced and Accuracy, and a session can override either value.
  A model without an MTP head ignores the setting.
- **Providers grouped by setup** - the provider pickers on the landing page, in Chat
  and in Settings separate routers that already have a key from the ones still to
  set up, and list Compute hosts in their own group.
- **Light appearance** - Settings > Appearance has **Dark** and **Light**. The palette
  is tokenised, so panels, chat, tables and badges follow the appearance instead of
  assuming a dark background. Accent presets have a light variant, and a custom
  accent stays inside the range that remains readable: near-white is refused on a
  light surface and near-black on a dark one, and an existing colour outside the
  range is moved once to the nearest allowed value.
- **Run a program behind the Run permission** - Work has a **RunProcess** tool
  that starts an executable in an allowed context folder, passes arguments
  individually (no shell), captures stdout and stderr, and kills the process
  tree on timeout. Each folder has **Run: Never / Ask / Always**, Never by
  default. It runs real code with your account permissions: Studio gates the
  command, not everything the program touches.
- **Model-scoped embedded tool permissions** - tools that live inside an `.smm`
  are listed in the session options with an embedded badge and start **off**.
  Enabling one is remembered per model, keyed by the container's checksum when it
  has one and by name, size and creation time otherwise, so a different model
  never inherits another model's choices. A new model's tools appear with their
  own entries, and an unknown assembly loads nothing.
- **Model container report** - the Models tab says what an `.smm` carries besides
  weights: embedded plugin assemblies, skills and a system prompt. Training warns
  that a fine-tune inherits the skills and the prompt. Studio never loads an
  embedded plugin by itself; session options list them with an **embedded** badge,
  off by default, and ticking one loads its tools for that session only.
- **Edit a section without rewriting the file** - Work has an **EditFile** tool that
  replaces one exact piece of text, so inserting, changing or removing a section no
  longer means writing the whole file back. It refuses text that appears more than
  once instead of guessing, tolerates LF snippets in a CRLF file, and takes an empty
  replacement to delete a section.
- **Project settings save themselves** - the Work project panel saves on change
  and on blur instead of behind a Save button, and sending a prompt collapses
  the panel. A brand-new project starts with its default context, so file tools
  work before the settings have ever been opened.
- **Sessions grouped by project** - Chat is global and always reads and writes the
  default project, so switching to a work project never moves your conversations.
  Work lists every project that has work sessions, each as a collapsible group with
  a count. Opening a session from another group switches to that project first. The
  landing page asks which project a Work session belongs to, including
  **New project**, instead of using whichever project was open last.
- **Switch models in an open chat** - the chat header has a **Model** dropdown
  that switches to another local model, another model on the same remote
  provider, or another model on the same Compute host. The transcript stays;
  a local switch loads the target weights on the next turn and applies that
  model's tuned profile for Chat or Work.
- **Currency on costs** - chat costs and key balances now show the ISO currency
  returned by the provider (USD, EUR, ...) instead of a bare symbol.
- **Promotion bootstrap** - the exam scores each held-out document and stores
  its loss, token and byte counts. A promotion verdict now uses a paired 95%
  bootstrap over at least 100 shared documents and 10,000 tokens; a change is
  called better or worse only when the interval clears zero and the 0.5%
  practical threshold. Aggregate-only older runs keep the previous threshold and
  the report says the result was not bootstrapped.
- **Group-aware text splits** - Data Factory text JSONL uses its `source` and
  `id` fields as the split key, so every variant of one document stays in
  train, validation or exam. Splits are applied at the source before cleaning;
  text runs with held-out splits skip the packed-data cache so the group key is
  not lost. Plain text sources keep the content hash, and incremental runs keep
  the text-hash fallback because their sources are already reduced to deltas.
- **Vultr deploy and teardown from the API** - save a Vultr personal access
  token in Settings → Providers → Vultr, pick a region, plan, Ubuntu 24.04 and
  an SSH key that already exists on the account, then press **Deploy instance**.
  Studio creates a firewall with TCP 22, 5117 and 8080, labels and tags the
  instance `sharpmind-<short-id>`, waits for the public IP, and runs the same SSH
  setup as a manual host. It never uploads an SSH key.
- **Compute page** - a new left-menu item with a running count, the instance
  list, IP, uptime, hourly rate and estimated spend, per-row **Destroy**, and
  **Destroy all running**. It also hosts the Vultr deploy form. **Create
  compute** on Training jumps there with a GPU plan preselected.
- **Compute in the sidebar** - the Compute menu item expands like Chat and Work
  and lists every Vultr instance with its state and hourly rate, plus a
  **Destroy** button per row. Instances in active use show a pulsing dot next to
  the menu item, an "in use" note in the list and on the Compute table; use
  means training, rehearsal or exam on that host, or a chat/work turn loading or
  streaming from it. Destroying an in-use instance asks for a second,
  explicit confirmation. A stopped instance stays listed because Vultr bills it
  until it is destroyed.
- **Exit guard** - closing Studio with instances still running shows a prompt
  with **Keep running** as the default, **Cancel**, and **Destroy and exit**.
  Tagged instances that Studio is not tracking are detected at startup, listed
  on Compute, and included in the teardown.
- **Validated end to end** - the Vultr API deploy, SSH setup, training path and
  the new checkpoint/model-list flow were exercised on a live instance, and the
  walkthrough was recorded.
- **Local GPU accelerator** - the source build copies the optional
  `SharpMind.GPU` plugin into `plugins/ilgpu` with ILGPU, so the training
  Accelerator list and local chat can use CUDA/OpenCL. CPU stays the fallback,
  and a packaged install needs the plugin folder shipped beside the app.
- **Context compaction** - the inference profile has a **Context compactor**
  option. **Summarize** is the default: at 70% of the context the active model
  summarizes older turns, marks them ignored and pins the summary. Repeated
  compactions fold into one rolling summary. **Truncate**, **None** and plugin
  compactors by name are also listed. System prompts, pinned messages and the
  current turn are never summarized.
- **Idle teardown** - each Vultr host chooses **15**, **30** or **60** minutes,
  or **Never**. Training, rehearsal, exam, a busy chat/Work turn and a deploy,
  SSH setup or model upload reset the timer. The host's job list is also checked
  every 30 seconds, so a job that outlived a Studio restart keeps the instance
  alive. After the window a 10-minute **Keep** countdown runs, then the instance
  and its disk are destroyed. Only instances this Studio created are eligible:
  tagged untracked instances are shown but never destroyed, including by
  **Destroy all tracked** and the exit prompt.

### Changed

- **Tests page** - family and model groups collapse, the redundant Type column
  and per-row kind label are gone, and the separate Run type filter and grouping
  are gone. A tool probe folds into its benchmark, so the Tool column carries
  Yes/No/N/A. The group Tune/Re-run buttons no longer wrap, and tuning shows the
  loading ring while it runs.
- **One row per run** - a tool probe that a benchmark links to is folded into
  its model-bench row in TESTS and the dashboard list. The Tool column already
  reports Yes/No/N/A, so the probe no longer appears as a second line; its
  detail page stays reachable from that column.
- **Sidebar** - removed the non-interactive local-first pill.
- **Chat model switcher** - the header's **Model** control is a dropdown that
  switches immediately, and the composer no longer names LFM3-VL in its
  attachment hint, so other vision models read the same way.
- **CPU tier options** - the inference profile reads its choices from the
  `HardwareTier` enum, so Arm64 and future tiers appear without a UI change.
- **Agent prompts** - the parent prompt now explains `delegate`/`spawn_agent`,
  lists the saved agents and says the specialist cannot see the chat and must be
  given the full task. A delegated agent is told to return a self-contained
  answer and not ask the user questions.
- **Agent tool calls** - a test now drives `delegate` and `spawn_agent` through
  the parent builder to the Studio executor and checks the returned result. If a
  model prints a tool call instead of running it, the chat says so and points at
  Tool-call recovery; on a Compute host it says the host is inference-only.
- **Containers run unprivileged** - the images create a `sharpmind` user
  (UID 10001); the entrypoint fixes data and plugin folder ownership, then
  drops root before starting Studio or the Compute host. Port exposure and
  token behaviour are unchanged.
- Version bumped to **1.1.2.0** for the next development cycle.
- Source development continues to use the sibling SharpMind project
  references. The package solution keeps the published **1.1.1** packages as
  its compatibility baseline until the 1.1.2 engine packages are published.

### Fixed

- **Vultr settings panel did not load plans** - Settings passed the literal
  text `provider.Id` instead of the host id, so the panel never found the host
  and **Load plans** could not save the key. The Compute page's deploy panel
  had the same mistake, which also defeated the Training plan preselection.
  The panel now also reads the key as it is typed, uses the pasted key for the
  account, plan, region, OS and SSH-key calls, and only stores it after Vultr
  accepts it; a rejected key stays in the field with the Vultr error shown.
- **Deploy no longer fails while SSH is starting** - a fresh Vultr instance can
  report `active running` before `sshd` accepts connections, and the first
  refused connection used to fail the whole deploy. Deploy now waits up to five
  minutes for TCP 22, reports each attempt, then runs the setup. The SSH error
  text also notes that a new instance can refuse connections for a minute.
- **SSH setup on Windows** - remote scripts kept the source file's CRLF line
  endings, so bash read the carriage return as part of each command and the
  probe failed with `set: -` or a syntax error before setup could start. Scripts
  are now sent to the host with LF endings.
- **JSONL sources kept a blank text source** - a new job starts with one empty
  text source as a convenience; adding a JSONL or other source now replaces it,
  so the "A text source has no path" warning does not stick.
- **Compute count without opening the page** - the sidebar and billing banner
  refresh every 30 seconds, so an instance created in the Vultr console is
  noticed without visiting the Compute page.
- **JSONL files were read as raw text** - adding a `.jsonl` through the text
  corpus box created a text source, so the model learned the JSON wrapper and
  `\u0022` escapes. The quick add now uses the JSONL source for `.jsonl` paths,
  and an older job with that mistake shows a warning.
- **Model lists refresh when opened** - Chat and the labs rescan the Models
  folder on entry, so a model added from Training or the run panel appears
  without restarting Studio.
- **Model list pauses and missing `.smm` files** - the catalog is built once at
  startup and reused, scans are serialised, and Chat and the labs no longer
  rescan on every open. Adding a model from Training, a HuggingFace download,
  a conversion or a run that exports into Models updates the cache. Settings
  → System has a **Refresh list** button for changes made outside Studio.
  The Model visualizer and Latent space now list `.smm` models; Quantization
  remains GGUF-only and says so.
- **Compute sidebar spinner** - the 30-second background refresh no longer
  flashes the loading ring next to Compute; the count badge updates in place.

## [1.1.1.0] - 2026-11-08

### Added

- **Published package build** - the Studio package solution now restores the
  published SharpMind 1.1.1 packages from nuget.org and compiles the same
  audio/labs code as the source solution. CI builds the package solution
  directly; no sibling checkout or local package feed is required. Source
  development keeps project references to the sibling engine checkout.
- **Provider copy** - Chat now says "local, OpenRouter or Compute"; Work still
  says local or OpenRouter because Compute hosts are inference-only. The wiki
  provider table compares all three.
- **Remote hosts and routers** - Vast.ai, MaxCloudOn and Novita appear as manual
  remote-host presets in Providers > Compute, OpenRouter is listed as integrated,
  and the Vast.ai, EuroRouter and Novita sign-up links are available. MaxCloudOn
  code **SharpMindStudio** takes 20% off. The provider page groups hosts and
  routers with their integration status; EuroRouter still needs a generic
  OpenAI-compatible provider integration.
- **Wiki navigation** - Labs is back in the deployed wiki navigation and the
  in-app link now uses the real `wiki/labs.html` path. A new Settings guide joins
  the wiki index, and Chat, Work, Training, Labs and Settings each link to their
  guide. The site sidebar links to the wiki index everywhere.
- **Plugin component host** - Settings > System now lists and reloads every plugin
  type Studio can host, not just tool classes: context compactors, prompt
  pre/post-processors, generator/cache builders and accelerator plugins. A plugin
  pre/post-processor is composed with Studio's artifact extraction, and a selected
  plugin compactor applies to new chat and agent sessions.
- **Remembered model** - the Labs model choosers (Layer importance, Quantization,
  Model visualizer and Latent space) open on the last model used anywhere in
  Studio instead of resetting to the first catalog entry.
- **Agent definitions** - the Agents tab defines specialists (name, purpose, rules,
  inherit current or named model, temperature, seed, TTL, enabled, max delegation
  depth, allowed tools and file/web Ask/Allow/Deny permissions). Enabled agents are
  exposed to chat and work as the `delegate` tool; the model can also call
  `spawn_agent` to create a temporary specialist from task-supplied name, rules,
  model and tools. Studio runs both through the agent runner, so a same-model agent
  borrows the current weights and a named model is loaded for one task and cached
  until its TTL. Agent file/web permissions default to Ask and never change the
  project policy.
- **Chat history search** - the Chat and Work lists in the sidebar have a search
  box that matches a session name or any message body, and the preview shows the
  matching line. Results stay split by chat/work.
- **Chat artifacts** - attach images, audio, text and other files from the
  composer; render returned images, audio, text/code and download links.
  Generated data-URL media and fenced code blocks are captured as artifacts.
- **Audio-only turns** - attaching a WAV now enables Send without typed text.
  The first turn loads the audio backbone on demand, transcribes it, and keeps
  the attachment on the user message. The attachment control is also available
  on the new Chat/Work composer, not only inside an open chat. Remote chats
  still reject attachments.
- **Local microphone dictation** - when an LFM3-Audio model and its `mmproj`
  are present, the composer shows a Mic button. Recording returns a WAV that
  the native encoder transcribes into the composer; attached audio files are
  transcribed before the turn. Recordings longer than four seconds are chunked.
- **Prompt lookup drafting** - the inference settings expose
  `PromptLookupDraft` (0 = off) for faster copy-heavy replies with unchanged
  output.
- **Speech models** - an LFM3-Audio model treats a text prompt as a TTS
  request: the words are synthesized into the assistant's 24 kHz WAV artifact
  automatically, with no Speak button and no text reply; an attached audio file
  is transcribed and the transcript becomes the assistant reply. The chat's
  session options expose the voice
  (female/male), language, maximum frames, temperature, top-k and seed, so the
  same prompt can be re-synthesized with different prosody. The audio card shows
  its duration, and the WAV is saved with the chat. A punctuation-only model
  reply (the LFM3-Audio backbone's bare ":") is treated as no speech: the turn
  is hidden from the transcript.
- **Wiki and in-app guide** - `docs/wiki/labs.html` explains each lab, the layer
  delta colours, manual surgery, the same-model quantization check and agent
  definitions; the Labs page links to it. The providers page lists remote hosts
  and model routers.
- **Labs menu** - a top-level Labs page with tabs for Layer importance,
  Quantization, Model visualizer, Latent space and Agents, so more
  model-analysis labs can be added without new navigation items. The Layer
  importance tab ablates each transformer block of any loaded model, shows the
  attention/feed-forward activation RMS and the next-token loss delta, and
  highlights the least important layer as a surgery candidate. The same run
  produces a surgery preview: skip the least important layers in rank order and
  show the loss after each prefix, with the low-risk rows highlighted. Each row
  can export a pruned GGUF with those blocks removed and reports the output path
  and size. The table has a legend for the teal/yellow delta bars, and a Manual
  surgery input exports any removable layers in the 1..N-2 range (the first and
  last blocks stay). The
  Quantization tab compares a reference GGUF with a candidate tensor by tensor
  (relative L2, cosine, max abs) without a forward pass, flags whether the two
  files are the same model (same architecture, tensor names and shapes) before
  the forward-loss comparison, and can write a smaller GGUF itself: a fixed
  Q2_K–Q8_K/Q8_0/Q4_0/F16 target, a per-role blend, or a byte budget that picks
  the coarsest fitting K-quant; K-quant rows are row-padded, so 896-wide models
  such as Qwen2-0.5B run the full quantization. Then optionally loads both models
  in turn and measures the calibration cross-entropy and perplexity.
  The Model visualizer tab
  captures one prompt through the activation hook and draws attention/FFN RMS
  heatmaps over layers and tokens on a log scale; a right-hand column labels
  each layer as full/sliding attention, linear or recurrent. An architecture-template
  editor beside it builds a model shape without a capture: hidden/FFN width, depth,
  heads, KV heads, context and a per-layer full/sliding plan with add, insert and
  remove. It can be seeded from the selected model and sent to Training > New model;
  the same plan can be edited there and trains with per-layer sliding windows. The
  visualizer and latent tabs show loading status and an Interrupt button for both
  weight loading and the forward pass. Architecture templates can be opened and
  saved as JSON, and the New model editor has the same Open template action beside
  Tiny/Small/Medium. Seeded Gemma-3 models resolve their stored sliding pattern,
  and the layer plan can show Full, Sliding, Linear or Recurrent. The latent
  space tab can import a prompt list (TXT, JSON or JSONL) and export projected
  tokens as JSONL. The Latent space tab projects
  the prompt's final hidden states to two dimensions with classical MDS, labels
  each point with its decoded token and draws a hoverable scatter with the
  explained variance; an Aggregate option keeps earlier prompts in the plot
  instead of clearing it, with one colour per prompt. The Agents tab defines
  specialist agents and lists the work agent's tools and skills with their
  enabled state and the current transcript as a turn-by-turn trace of agents,
  tool results and artifacts; it needs no model load. Source builds until the
  1.1.1 packages publish.
- **LFM3-VL image attachments** - when a vision projector is present next to
  the model, attached images are decoded and described natively. An image-only
  send uses "Describe this image."; the answer joins the transcript and the next
  text turn rebuilds the session so the vision turn stays in context. The chat
  session options set the image's longest side (default 512 px) and the answer
  token cap (default 128).
- **Artifact cards** - images open or download, audio plays and downloads,
  text/code downloads, with the artifact type and size in the header.
- **Larger sponsor pill** in the top bar.
- **LFM3 text support** - tri-hybrid layer metadata (13 short-conv, 5
  sliding-window, 6 global layers) and the per-head `attn_gate` path.
- **Training experiment controls** - configurable seed across splits,
  batching and weight init; bits-per-byte exam and promotion metric;
  tokens-per-parameter advisory.
- **Data Factory durability** - retry/backoff, `.partial` output with
  checkpoint/resume, variant identity, provider/model provenance and a
  terms notice.

### Changed

- Extracted OpenRouter and Compute chat turns behind `IChatBackend`.
- Split `Settings.razor` / `Training.razor` markup and code, and extracted
  the appearance, OpenRouter, HuggingFace, registry and saved-jobs panels.
- Split `TrainingRunner.RunAsync` into input, tokenizer, data, resume,
  model, train-loop and export stages.
- Version bumped to **1.1.1.0**. The Studio source still references the
  published **SharpMind 1.1.0** packages for clean-clone builds. The microphone
  and native ASR UI compile only in source-tree mode until the 1.1.1 packages
  are published.

### Fixed

- LFM3 per-head `attn_gate` loads in streaming and quantized-resident modes,
  so LFM3-Audio chats no longer fail with "RawQuantizedData is null".
- An `asr` encoder-decoder model (Nemotron ASR) or a `mmproj` file selected as a
  chat model now reports what it is instead of a generic load failure.
- `FetchUrl` SSRF hardening, DPAPI-wrapped secret keys and the cross-site
  Fetch Metadata guard.
- Data Factory variants now share a split group through `GroupId`.
- Remaining mojibake in comments, logs and UI strings.

### Known limitations

- Chat attachments are local-only; OpenRouter and Compute turns still receive
  text only.
- LFM3 text chat is validated with templated smoke runs; broader quality
  evaluation is still pending.
- LFM3-VL image input and LFM3-Audio ASR/TTS require the matching `mmproj`
  projector next to the backbone. Nemotron `asr` uses a different
  encoder-decoder frontend and is not supported.
- LFM3-VL understands images; it does not generate them. Studio has no
  text-to-image/diffusion runtime.
- Agent model selection is one model or inherit-current. Prioritized fallback
  model lists and delegation from a remote parent chat are not implemented.
- GPU training is LoRA-only; from-scratch pretraining and MoE training are CPU
  paths.

## [1.1.0.0]

First public repository release.

### Added

- **Training lab** — the UI-free corpus-to-export engine: job editor, model
  presets, tokenizer and formatter handling, QAT, incremental data sources,
  checkpoints and `.smm` export.
- **Format conversion** — `.smm` ↔ GGUF both ways, with read-back verification.
- **Live curves and validation** — deterministic train/validation split, fixed
  evaluation batches and a train/validation loss chart.
- **Run history** — per-project run records with comparison, delete and re-run.
- **Held-out exam and promotion** — a deterministic test slice, exam scoring,
  and promotion reports.
- **LoRA fine-tuning** — merged `.smm` and adapter-only `.smlora` output,
  adapter/checkpoint resume, and a real-model smoke on SmolLM2-135M.
- **Supervised fine-tuning (SFT)** — chat JSONL in `messages`, `conversations`,
  `prompt/response` or `instruction/output` shape, assistant-only loss masks,
  the base model's chat template (or a formatter override), and the same
  validation/exam/recipe-cache path as the other training modes.
- **Planner** — six-question intake, three plans (Fast/Balanced/Ambitious),
  heuristic estimates, and a ~30-step rehearsal.
- **Versioned rules** — planner rules as versioned JSON under `Training/rules`.
- **Content-addressed recipe cache** — data, tokenizer and full-train hashes
  under `Training/recipes`.
- **Fork from run** — clone a finished job and continue from its checkpoint.
- **Work mode** — per-project tools grouped by category, context locations with
  read/write/delete permissions, skills with filter/preview and project
  overrides, web permission, and send gating when the tool probe failed.
- **Phone pairing** — in-process LAN listener, QR/PIN pairing with hashed
  device and pairing tokens, salted slow PINs, AES-GCM secrets, trusted devices,
  one-time login QR, and a server-enforced mobile scope.
- **Layered inference settings** — System → Family → Model → Session, with each
  value showing the layer that supplied it.
- **OpenRouter** — remote Chat and Work models alongside local weights, with an
  encrypted API key under Settings, fixed app attribution, an active-model list
  with free-model helpers, streaming chat completions, OpenAI-style tool calls,
  and the local project tools/permissions still enforced for Work. Remote models
  are inference-only; local tuning is unavailable for them.
- **Data Factory** — a saved pipeline under **Training > Data**: source files or
  JSONL, cleaning and filters, a local or OpenRouter provider transform, preview
  and sample review, then chat or text JSONL export ready for SFT or pretraining.
- **HuggingFace model browser** — search the Hub for GGUF repositories, inspect
  license/gated status/files/quantisation/size, download to `Models` with resume,
  and store an encrypted token for gated repositories.
- **Compute hosts** — one model per process behind an OpenAI-style API, with
  Local Docker start/stop, Runpod pod deploy/terminate, and SSH setup for Vultr
  or custom Linux hosts (Docker and NVIDIA container toolkit install, image
  pull, container run, logs and stop). Chat and Training route to the host;
  models and datasets upload with progress; the GPU plugin accelerates
  inference and LoRA fine-tuning and falls back to the CPU with a loud log.

### Changed

- References the published **SharpMind 1.1.0** NuGet packages by default.
  The local project-reference block is kept but commented out and can be
  re-enabled with `-p:SharpMindSource=project`.
- **Tool-call recovery** (`Strict` / `Lenient` / `Loose`) is a layered inference
  option and part of tuning. Chat defaults to `Strict`; Work defaults to
  `Lenient`, or `Loose` for the Accuracy preset. Work tool probes run with the
  tuned mode.

### Notes

- Gateway proxy mode is intentionally left as built.
- Finer-grained per-phase Recipe nodes and a full-scale training run remain
  future work.
