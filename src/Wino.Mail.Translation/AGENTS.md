# Wino.Mail.Translation agent guidance

On-device translation of mail text with Mozilla's Firefox Translations models (one folder of about 37 MB per direction, MPL 2.0, downloaded only when the user agrees). A pure C# runtime: it reads the Marian int8 model, the binary lexical shortlist and the SentencePiece vocabulary, and decodes on the CPU with int8 kernels for every instruction set .NET exposes (scalar, Vector128, SSSE3, AVX2, AVX-VNNI, AVX-512 VNNI, Neon, ARM dot product). It is a library for the Windows and Linux heads; the service that owns it, downloads models and chooses the engine lives in `Wino.Services`. This code ships in Release: keep it Native AOT and trim safe.

## Hard stops

- No UI, no dependency injection, no download or network code, no logging, no console output, no package references and no native library. The caller passes the models folder and owns the files in it.
- Results must not change silently. Every kernel computes the exact same int32 sums, so every kernel and every thread count gives byte-identical translations; a change to a kernel, to the float operations in `Kernels/FloatOps.cs` or to their order breaks that. After any change to `Marian`, `Kernels` or `Text`, translate the evaluation sentences on every kernel the machine has and compare them byte for byte with the previous build.
- Mail text never reaches an exception message: messages name files, languages and tensors only.
- A damaged, incomplete or unsupported model folder throws `InvalidDataException` (a missing file `FileNotFoundException`) from the `TranslateAsync` call that loads it; it never reads outside a file or crashes the process. The caller deletes and reports it. `TranslateAsync` also throws `NotSupportedException` when no installed model leads from the source to the target language and `InvalidOperationException` when no source is given and none is detected.
- The public API is `TranslationEngine`, `TranslationEngineOptions`, `TranslationOutput`, `LanguageDetector`, `DetectedLanguage`, `Kernels.KernelLevel` and `Kernels.Int8Kernels.Best` and `.Supported()`. Everything else is internal; keep it so.

## Layout

| Folder | Holds |
| --- | --- |
| (root) | `TranslationEngine` (thread-safe: model cache with idle unloading, routes through English, per-text source language, parallel sentences), `TranslationModel` (one direction: tokens, decoding with the shortlist, names, short answers, text in capitals, long sentences, markers), `LanguageDetector` (writing system, then function words and letters; no model) |
| `Kernels` | `Int8Kernels` (int8 products for each instruction set, quantization), `FloatOps` (layer norm, softmax, position signal: plain loops shared by every level) |
| `Marian` | `MarianFile` (checked reader of the Marian binary format), `ModelWeights` (one native aligned block), `TransformerModel` (encoder, SSRU decoder, tied output layer), `BeamSearch`, `Shortlist` |
| `Text` | `SentencePiece` (protobuf vocabulary, normalizer, Viterbi segmentation, decoding with spans), `SentenceSplitter`, `MarkedText` (the reader's protected markers, `⟦i1⟧…⟦/i1⟧` and `⟦p1⟧`), `MarkerPlacement` (markers put back through the decoder's alignment), `ProtectedSpans` (links, addresses, domains and runs of one character copied back exactly) |

## Sources and licences

The engine was written from the published formats and descriptions of these projects; no code was copied from them. They are listed in `branding/jaggermail/THIRD-PARTY-NOTICES.md`.

- marian-dev (MIT): the binary model format (`src/common/binary.cpp`, `types.h`), the shortlist format (`src/data/shortlist.cpp`), the transformer and SSRU decoder (`src/models/transformer.h`, `src/rnn/cells.h`) and the sinusoidal position signal (`node_initializers`).
- intgemm (MIT): the int8 weight layout with its quantization multiplier and precomputed activation multipliers ("alphas").
- google/sentencepiece (Apache 2.0): the model proto, the normalizer and the unigram model (`normalizer.cc`, `unigram_model.cc`, `sentencepiece_model.proto`); its character map is a darts-clone double array (BSD 2-Clause).
- Firefox Translations (mozilla/translations and bergamot-translator, MPL 2.0) and the models themselves (MPL 2.0): the model files and their conventions (shared or separate vocabularies, `lex.50.50` shortlists, cutting long sentences).

## Checking a change

There are no tests. Build the project alone with the repository build, then run a scratchpad program that references it: translate a fixed set of sentences and mails (both directions, a pivot through English, markers, links, addresses, empty and very long texts) with `TranslationEngineOptions.Level` set to each value of `Int8Kernels.Supported()` and compare the outputs byte for byte with the previous build. Publish that program with Native AOT and check that the publish reports no IL warning.
