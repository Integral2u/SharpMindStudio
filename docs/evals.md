# Evaluation suites

SharpMind Studio's eval suites are a general, model-agnostic way to measure a
packaged `.smm` or `.gguf` model on reusable tasks. They are intentionally
separate from the training-held-out `Exam`: the exam scores the training split,
while an eval suite can be run against any checked-out or trained model at any
time.

You can run suites from **Training -> Evals**, from the **Eval** button on a
finished training run, or from the headless CLI.

## Where suites live

```text
%USERPROFILE%\SharpMind\Evals\
  Suites\starter-core\suite.json   one folder per suite
  Suites\starter-core\*.jsonl      task data, relative to suite.json
  Results\*.json                   full reports, including per-item results
  Results\*.md                     human-readable reports
```

Studio installs the small `starter-core` suite on first use when the Suites
folder is empty. Copy it to create a new suite. Existing files are never
overwritten by the automatic install; use **Install starter suite** or
`studio eval init --force` to rewrite the starter files explicitly.

## CLI

```powershell
studio eval list [--suites DIR]
studio eval init [--suites DIR] [--force]
studio eval validate <suite.json>

studio eval <suite.json> <model.smm|gguf>
  [--task ID] [--limit N] [--max-new-tokens N] [--temperature T]
  [--out DIR] [--json PATH] [--markdown PATH] [--no-save]

studio eval <suite.json> --run <run-history.json> [options]
```

`--run` reads a saved `TrainingRunRecord` and uses its exported model.
Reports are written to `SharpMind\Evals\Results` unless `--out`, `--json` or
`--markdown` overrides the destination.

## Suite manifest

`suite.json` uses schema `sharpmind-eval-suite/1`.

```json
{
  "schema": "sharpmind-eval-suite/1",
  "id": "my-suite",
  "name": "My eval suite",
  "description": "What this suite measures.",
  "defaults": {
    "system": "You are a helpful, concise assistant.",
    "format": "chat",
    "maxNewTokens": 96,
    "temperature": 0,
    "repetitionPenalty": 1.0,
    "normalization": "loose",
    "numericTolerance": 0.0001,
    "choiceNormalization": "length",
    "maxTokensPerDocument": 512,
    "maxDocuments": 32,
    "seed": 1234,
    "bootstrapSamples": 1000
  },
  "tasks": [
    {
      "id": "instruction",
      "name": "Instruction following",
      "category": "instruction",
      "type": "generation",
      "data": "instruction.jsonl",
      "scorer": "contains",
      "maxNewTokens": 64
    }
  ]
}
```

Defaults are inherited by every task; task settings override them. Relative
`data` paths resolve from the folder containing `suite.json`.

### Common options

| Field | Meaning |
| --- | --- |
| `format` | `chat` renders the model's chat template; `completion` uses raw text. Use `completion` for base models with no chat template. |
| `maxNewTokens` | Upper bound for generated tokens per answer. |
| `temperature` | `0` is deterministic greedy decoding; positive values sample with the suite seed. |
| `repetitionPenalty` | Generation repetition penalty (`1.0` = off). |
| `normalization` | `loose` folds case/whitespace and ignores trailing punctuation for exact matches; `strict` keeps exact text. |
| `numericTolerance` | Absolute/relative independence tolerance for the `numeric` scorer. |
| `choiceNormalization` | `length` compares per-token choice log-likelihood; `sum` compares raw totals. |
| `maxTokensPerDocument` / `maxDocuments` | Perplexity task bounds (the document list is also bounded by the model context length). |
| `stop` | Extra stop strings merged with the chat template's defaults. |

### Task types and JSONL rows

**`generation`** - prompts scored with substring, exact, regex, or numeric
matching.

```json
{"id":"q1","prompt":"What is 17 * 23?","expected":"391","scorer":"numeric"}
```

- `prompt` or `messages` (`[{"role":"user","content":"..."}]`) supplies the input.
- `system` overrides the suite/task system prompt for this row.
- `expected` can be a string or an array of acceptable answers.
- `scorer` is `contains`, `exact`, `regex`, or `numeric` (defaults to the task scorer or `contains`).
- `requireAll` lists literals that must all appear; `forbidden` lists literals that must not appear.
- `caseSensitive` overrides case folding; `maxNewTokens` overrides the limit per row.
- `category` overrides the task category for category roll-ups.

**`choice`** - multiple-choice accuracy from continuation log-likelihoods.

```json
{"id":"c1","prompt":"Which planet is the Red Planet?","choices":["Venus","Jupiter","Mars","Mercury"],"answer":2}
```

`answer` is the zero-based index of the correct choice. In `completion` format a
space is inserted between a prompt and a choice when neither already has
whitespace, so plain `prompt`/`choices` pairs tokenize naturally.

**`perplexity`** - token-weighted loss, perplexity, and bits per byte over text
documents. Bits per byte stays comparable across different tokenizers.

```json
{"id":"p1","text":"An original prose sample used for language modelling."}
```

## Output

Each result records suite/model hashes, the device, timing, per-task metrics,
per-category roll-ups, and per-item details. Classification tasks report
accuracy with a percentile bootstrap 95% confidence interval; perplexity tasks
report loss, perplexity, bits per byte, token/byte counts, and truncation counts.
JSON and Markdown reports are written side by side.
