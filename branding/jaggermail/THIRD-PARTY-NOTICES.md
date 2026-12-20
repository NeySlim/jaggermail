# Third-party notices

Jaggermail is a fork of Wino Mail (GPL-3.0, see `LICENSE.md`). This list names the outside sources that Jaggermail's own code was written from. Icon sets are listed in `icons/THIRD-PARTY-NOTICES.md`.

## On-device translation (`src/Wino.Mail.Translation`)

The translation engine is an independent C# implementation written from the published file formats and descriptions of the projects below. No source code was copied from them. The models are not part of the application: they are downloaded from Mozilla only when the user agrees, and keep their own licence.

| Source | Used for | License |
| --- | --- | --- |
| [Firefox Translations models](https://github.com/mozilla/firefox-translations-models) (Mozilla) | The translation models the engine runs, and their file conventions | Mozilla Public License 2.0 |
| [mozilla/translations](https://github.com/mozilla/translations) and [bergamot-translator](https://github.com/browsermt/bergamot-translator) | How Firefox prepares text for these models (sentences, long sentences cut before translation) | Mozilla Public License 2.0 |
| [marian-dev](https://github.com/marian-nmt/marian-dev) (Marian NMT) | The binary model format, the lexical shortlist format, the transformer encoder and SSRU decoder, the position signal | MIT License |
| [intgemm](https://github.com/kpu/intgemm) | The int8 weight layout and quantization multipliers | MIT License |
| [SentencePiece](https://github.com/google/sentencepiece) (Google) | The vocabulary file format, the text normalizer and the unigram segmentation | Apache License 2.0 |
| [darts-clone](https://github.com/s-yata/darts-clone) | The double-array layout of the SentencePiece character map | BSD 2-Clause License |
