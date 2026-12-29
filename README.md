# SharpMind Studio

A local-first workbench for chatting with models, using them on real projects, and
building them: from scratch, from a base model, or by fine-tuning something you
already have.

SharpMind Studio is the front end for the [SharpMind](https://github.com/Integral2u/SharpMind)
libraries and shares their model, tokenizer and run formats. Models, datasets,
sessions and checkpoints stay on your machine until you explicitly send a job to a
compute host or a prompt to a remote provider.

- **Site and wiki:** <https://www.integral2u.com/>
- **Watch:** [SharpMind Studio in 60 seconds](https://www.youtube.com/watch?v=pfgUYzt8pVY&list=PLcjsJKYG3RwU) · [YouTube playlist](https://www.youtube.com/playlist?list=PLcjsJKYG3RwU)
- **Microsoft Store:** <https://apps.microsoft.com/detail/9n792cx03gtv>
- **Installer:** <https://github.com/Integral2u/SharpMindStudio/releases/latest/download/SharpMind.Studio.Setup.msi.zip>
- **Zip:** <https://github.com/Integral2u/SharpMindStudio/releases/latest/download/SharpMindStudio.zip>
- **Source:** <https://github.com/Integral2u/SharpMindStudio>

**In process** of using [SignPath](https://signpath.org) Foundation for code signing

![SharpMind Studio chat view](docs/chat-view.png)

## Install

Install from the Microsoft Store:
[SharpMind Studio](https://apps.microsoft.com/detail/9n792cx03gtv).

For an offline or direct install, use the
[MSI installer](https://github.com/Integral2u/SharpMindStudio/releases/latest/download/SharpMind.Studio.Setup.msi.zip)
or the [ZIP](https://github.com/Integral2u/SharpMindStudio/releases/latest/download/SharpMindStudio.zip).
The source path below needs the .NET 10 SDK; every package is built from the same release.

## Build from source

Requirements: Windows 10/11 and the [.NET 10 SDK](https://dotnet.microsoft.com/).

Source development uses the sibling engine checkout:

```powershell
git clone https://github.com/Integral2u/SharpMind
git clone https://github.com/Integral2u/SharpMindStudio
cd SharpMindStudio
dotnet build SharpMind.Studio.slnx -c Debug
dotnet test  SharpMind.Studio.slnx -c Debug
dotnet run --project SharpMind.Studio
```

In Visual Studio, open **`SharpMind.Studio.slnx`**. `main` builds against the
published SharpMind 1.1.6 packages, so a clean clone needs no engine checkout.

```powershell
dotnet build SharpMind.Studio.slnx -c Debug
```

To develop against a local engine tree instead, check it out beside this
repository and pass the switch:

```powershell
dotnet build SharpMind.Studio.slnx -c Debug -p:SharpMindSource=project
```

The `release/x.y.z` branches default to the local engine tree and bump the
version, because engine changes and Studio changes are exercised together there.

Open <http://127.0.0.1:5117>. Add a `.smm` or GGUF model in **Training → Models**,
or connect a remote provider or a SharpMind Compute host.

## What is in it

| Mode | What it does |
|---|---|
| **Chat** | Local models, a remote provider or a Compute host; saved sessions, system prompt, tools drawer. |
| **Work** | Project spaces with scoped file/web tools, skills, memory, explicit permissions, a shell-shaped command line, typed git/dotnet/rg wrappers and Vault-backed secrets. |
| **Training** | New model (pretrain), Improve (LoRA/SFT), Playbooks, Data, Runs, Evals and Models. |
| **Data Factory** | Source → clean/filter → provider transform → review → chat or text JSONL. |
| **Models** | HuggingFace GGUF browser, resume, `.gguf` → `.smm`, `.smlora` adapters. |
| **Phone pairing** | A phone on your LAN can use Chat and a small Work scope after pairing. |

Work is also a full code harness. The softshell parses familiar pipes, redirection,
`&&`/`||`, `cd` persistence, `mkdir`/`rmdir`/`rename`, inline environment variables
and `%vault:NAME%` references itself, then starts each allowed program directly. It
never hands the command line to PowerShell, cmd or bash. Commands come from a
layered allowlist (System → Project → Family → Model → Session), and the typed
wrappers `git_status`, `git_diff`, `git_log`, `dotnet_build`, `dotnet_test` and
`rg_search` sit ahead of the generic shell. The native `SearchFiles` tool adds
regex, glob and `.gitignore` support without an external program, and the
opt-in `ssh_run`/`ssh_probe` tools reach saved Compute hosts in-process. Project
archive/recovery, session moves and per-agent tool-call budgets are included.

GPU training with the `:gpu` Docker image - and Studio 1.1.6 builds - supports
**full from-scratch pretraining and LoRA fine-tuning** for LLaMA/Qwen-style
models (RMSNorm + RoPE/NoPE + gated FFN). The original `1.1.4-gpu` image and
Studio 1.1.4 desktop builds remain LoRA-only for GPU training; the
`1.1.4.1-gpu` patch added from-scratch training to the Studio 1.1.4 host. GPU
inference also covers LayerNorm and dense-GELU models, and falls back to the
CPU with a reason in `/health`.

## Compute hosts

A Compute host is the SharpMind server image: one model per process, OpenAI-style
chat on `8080`, the Studio UI on `5117`, and a shared `/data/SharpMind` folder.
Local Docker, Runpod (API deploy) and Vultr or any Linux box (SSH setup) are
supported. The Host card can install Docker and the NVIDIA container toolkit, pull
the image and start or stop the container.

Start here: [Providers](docs/wiki/providers.html) ·
[Local Docker](docs/wiki/local-docker.html) ·
[Runpod](docs/wiki/runpod.html) ·
[Vultr + SSH](docs/wiki/vultr.html).

## Documentation

The wiki is the reference; this README is the short version.

- [Wiki home](docs/wiki/index.html)
- [Models and local chat](docs/wiki/inference.html)
- [HuggingFace](docs/wiki/huggingface.html)
- [OpenRouter](docs/wiki/openrouter.html)
- [EuroRouter (beta)](docs/wiki/providers.html#partners)
- [Training](docs/wiki/training.html)
- [Evaluation suites](docs/evals.md)
- [Work](docs/wiki/work.html)
- [Softshell and command access](docs/wiki/work.html#command-line)
- [Project archive and recovery](docs/wiki/work.html#project)
- [Phone pairing](docs/wiki/pairing.html)
- [Troubleshooting](docs/wiki/troubleshooting.html)
- [Docker runbooks](docker/README.md)

The site is plain HTML under `docs/` and publishes to GitHub Pages; there is no
build step. Open `docs/index.html` directly or serve the folder.

## Security

See [SECURITY.md](SECURITY.md) for the threat model and private reporting.

Provider keys, host tokens and SSH passwords are encrypted with a local key box.
On Windows the key itself is wrapped with DPAPI (current user), so backups restore
only as the same user on the same machine; Linux/Docker keeps owner-only key
files. Pairing tokens are hashed, PINs are salted, and the mobile scope is enforced
by the server. Cross-site browser requests to the admin gateway and Blazor circuit
are rejected using Fetch Metadata. Pairing is a LAN feature; do not forward its
port to the internet.

## License

MIT. See [LICENSE.txt](LICENSE.txt).
