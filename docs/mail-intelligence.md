# Mail intelligence

Intelligence results are **device-local derived data**. Every model call goes to an AI provider the
user set up (Settings > Wino Intelligence > "Providers"): a model on this computer or network
(OpenAI-compatible, also through the well-known services' presets), Claude with the user's own API key, or
ChatGPT with the user's own subscription ([ChatGPT with my subscription](#chatgpt-with-my-subscription)). The two exceptions run on the device with no
provider: translation "On this device" (Mozilla's Firefox Translations models, see
[On-device translation](#on-device-translation)) and [key sentences](#key-sentences). Wino runs no server
for intelligence: nothing is stored or indexed outside the device, and a second device processes its own
mail rather than inheriting results from this one. The provider receives only the text of the request it
answers, and mail is never sent to a provider other than the one chosen; there is no fallback, in either
direction between a provider and the device.

## Providers and access

`IAiProviderService` (`Wino.Services/Intelligence/AiProviderService.cs`) keeps the providers and the one
chosen for the writing tools in the configuration store, as source-generated JSON, and each API key in
`ISecureItemStore` (`AiProviderKeyStore`, scope `ai-provider-api-key`, account = provider id). A key never
goes into the configuration, the logs, an exception message or a backup. Removing a provider deletes its
key; when it was the chosen one the choice becomes none, never another provider.

`IIntelligenceAccessService` decides availability from the stored settings, without a network call.
`IntelligenceFeatures` has one flag per writing tool: `Summary` and `Rewrite` are available exactly when the
provider chosen for the writing tools is complete (a model, a valid address, a key when its kind needs one).
`Translation` follows its own engine choice, `AiTranslationProviderId` (`TranslationEngineChoice`): empty
(the default) means on this device, available when `ILocalTranslationService.IsSupported` (Windows and Linux only: the other heads have no screen for the download consent); a provider id
means that provider, available when it exists and is complete. A removed translation provider is not
replaced: translation becomes unavailable and the reader and settings say `LocalTranslation_ProviderMissing`.
The service sends `IntelligenceAccessChanged` when the result changes (also after `AiProvidersChanged` and a
change of `AiTranslationProviderId`), and every surface (the reader header, the composer's rewrite button,
the settings pages) follows that message.
`Classification` is available exactly when a complete provider is chosen for sorting and the user agreed to
it (`MailSortingService`, see "Automatic sorting" below); `IntelligenceAccessService` follows
`MailSortingStateChanged` for it. `Assistant` is available exactly when a complete provider is chosen for the assistant and the user agreed to it
(`AssistantProviderService`, keys `AiAssistantProviderId` and `AiAssistantAgreement`; the agreement is bound to the
provider id, kind and address and is withdrawn when any of them changes, when the provider is removed, when None is
chosen, or when the ChatGPT sign-in it was given during ends: a later sign-in, to the same account or another,
asks again); `IntelligenceAccessService` follows `AssistantProviderStateChanged` for it. A written
request goes to that provider once (`ProviderReadingClient`): the typed words, account names, the user's own folder
names (names that read as instructions are left out), the date, the app language and how many mails are selected;
never mail content, senders, contacts, addresses or memory. The answer is checked on the device
(`AssistantReadingAnswers`): every name and address in it must come from the user's words, anything unknown or
malformed refuses the whole answer, and nothing runs before the user confirms the plan.

Each kind has a connector (`IAiProviderConnector`) that builds a Microsoft.Extensions.AI `IChatClient`:
`OpenAiCompatibleConnector` (Chat Completions with streaming, `OpenAiCompatibleChatClient`) and
`ClaudeConnector` (the Messages API with streaming, `ClaudeChatClient`). Both clients are Wino's own, with
source-generated JSON, and share `AiHttp` (no redirect, no total timeout, bounded bodies, SSE reading)
without sharing a wire format. `ClaudeChatClient` sends `anthropic-version: 2026-10-21` and, as `x-api-key`,
only the key the user typed, never `ANTHROPIC_API_KEY` or another sign-in of the machine. A request carries
model, `max_tokens`, `system`, the messages, `stream` and `output_config.effort` (low for summary and
translation, medium for rewrite): no sampling parameter, no `thinking` parameter, no assistant prefill and
no server-side refusal fallback, so a request never goes to another model. Thinking blocks are skipped, an
`error` event in the stream fails the request, a stream that ends before `message_stop` counts as a dropped
connection, and the stop reasons `refusal` and `max_tokens` (or `model_context_window_exceeded`) become
`Refused` and `TooLong`. Since claude-opus-5-5 always thinks and its thinking counts against `max_tokens`, every
Claude request asks for the connector's full output limit; the answer text is still bounded per operation. The model list is `GET /v1/models`, followed through its pages. `AiTextClient` adds an
idle timeout between chunks instead of a total one (a local model can take minutes to load), at most one
retry for a transient failure before any output, and maps failures to `AiProviderError`, which the user
sees through `AiProviderErrorText` (with `AiProviderErrorDetail` where the same error needs other advice).
Reasoning that an OpenAI-compatible server streams (`reasoning_content` or `reasoning`) is never part of the
answer; a request that reaches its limit with reasoning and no answer reports `ReasoningOnly` (turn off the
model's thinking mode, or choose another model) instead of a text that is too long. Redirects are never followed (a resent request would carry the mail text
to a host the user never entered), every response is bounded in size, the address may not hold a user
name, password or query, and a stored key is sent only to the scheme, host and port it was saved with.
Logs carry the kind, model, duration and error category only, never
mail content, a prompt or an answer.

### Well-known services by key

`AiProviderPresets` (`Wino.Core.Domain/Models/Ai/AiProviderPreset.cs`) lists the services the "Add a provider"
list offers by key, in display order: OpenAI, Mistral, Gemini, Grok, DeepSeek, OpenRouter, then Ollama, LM
Studio and llama.cpp on this computer. A preset is never stored: it fills the name and address of a new
OpenAI-compatible provider (the kind stays `OpenAiCompatible`), makes the key required for a cloud service,
links to the page where that service creates keys, and shows who receives the mail text. Mistral and Gemini
also show that their API terms reserve the API to professional use. Each address comes from the service's own
documentation; `NormalizeEndpoint` adds `/v1` to an address without a version, except a preset's documented
base on its own host (Gemini `…/v1beta/openai/`, DeepSeek `https://api.deepseek.com`), which is used as written.
`OpenAiCompatibleChatClient` sends `max_completion_tokens` instead of `max_tokens` to `api.openai.com` only,
because OpenAI's reference says `max_tokens` does not work with its o-series models; every other server keeps
`max_tokens`.

### ChatGPT with my subscription

`AiProviderKind.ChatGpt` uses the user's ChatGPT plan through OpenAI's "Sign in with ChatGPT" for desktop apps.
The protocol notes the code follows (endpoints, parameters, error codes, terms) were written from OpenAI's
pages on 18 December 2026; nothing here was tried against OpenAI with a real account.

- Sign-in (`ChatGptAccountService`, `ChatGptOAuthClient`, `ChatGptLoopbackListener` in
  `Wino.Services/Intelligence/ChatGpt/`): the authorization code flow with PKCE S256 in the system browser
  (`IExternalLauncher`), a redirect to `http://127.0.0.1:<port>/auth/callback` (1455 when free, else any free
  port; on Windows the port is bound exclusively), state and nonce checked, the first registration with
  `client_id=dynamic_agent_client` and `agent_name_hint=Jaggermail`, `ext_agent_host_id` on every request. The
  attempt ends after 10 minutes or on Cancel. The ID token is checked (RS256 against OpenAI's keys, issuer,
  audience, nonce, `sub`, `sid`; expiry and issue time with 5 minutes of skew). A sign-in that is not kept
  (refused answer, another account than the one saved here, a disconnect during the sign-in) revokes the session
  OpenAI just opened, once, without retry. A refusal only on the token's times says the device clock looks wrong.
- Storage: the tokens, the account, the issued client id and the install's host id live only in `ISecureItemStore`
  (scope `chatgpt-account`); the consent, welcome and revocation flags are settings without identity. A sign-in of
  another account than the saved one, or of an account the device could not read, asks for the consent again. Nothing
  reaches a log, a backup or an exception message.
- Refresh: 5 minutes before expiry, serialized, not cancellable once sent. The rotated refresh token becomes the
  one in use before anything else can fail: a failed save (a locked keyring) keeps it in memory for the session,
  and an ID token whose keys cannot be fetched now keeps the new tokens and the previous identity. Only a refused
  refresh, a forged ID token or another account clears the tokens (the account then needs a new sign-in).
- Requests (`ChatGptChatClient`, `ChatGptConnector`): the Responses API at `https://api.openai.com/v1` with
  `model`, `instructions`, `input` (an array), `store:false` and `stream:true` only; success only on
  `response.completed`. The model list is the account's own (`GET /v1/models`, `visibility == "list"`). Every
  documented failure has its own text (`AiProviderErrorDetail.ChatGpt*`): signed out, usage limit, plan
  unavailable, no model, consent required, unsupported request.
- Consent: nothing is sent before the user agrees on the provider page (`IChatGptAccountService.SetConsentAsync`).
  The provider counts as complete only when the account is ready (signed in, plan usage granted, agreed), so the
  reader and composer offer the writing tools only then. There is no background use.
- Sign-out (Disconnect, or leaving a new ChatGPT page unsaved while no ChatGPT provider is stored, which an info bar
  then says) stops the requests in progress, revokes the refresh token (3 tries) and deletes the tokens and the
  consent. As OpenAI asks, the account and its issued client id stay, so the next sign-in reuses the registration
  (`login_hint`, no `agent_name_hint`) and a sign-in of another account is refused without replacing anything.
  "Forget this account" (`ForgetAccountAsync`, offered while not signed in) and removing the last ChatGPT provider
  also delete the account and the registration: only the install's host id stays, and the next sign-in registers
  again. When OpenAI does not confirm the revocation, the page says so and points to ChatGPT settings. A page left
  while its save runs does not sign out; a save that fails after the page was left does.

## Writing tools

`MailTextGenerator` (`IMailTextGenerator`) summarizes and rewrites with the provider chosen for the writing
tools, and translates with the provider the coordinator names (`TranslateAsync(providerId, …)`, the
translation engine choice); it never runs on the device. Its prompts are in `MailTextPrompts`. Mail text is data: it goes in the user
message inside a delimited block, the system prompt says that instructions found there must not be
followed, and the model gets no tools.

- **Summary:** plain text, no preamble. A mail too long for one request is split into parts, each part
  gives notes, and the notes are combined (and reduced again until they fit). A mail with more than
  120 000 characters of text fails with a message that names this bound (every part is one more request,
  paid with a cloud provider) instead of being summarized from its beginning only. Without a language
  chosen in Intelligence settings, the summary is written in the app display language. When the server says
  the text does not fit its context, the parts are halved (at most three times) before the summary fails.
  The prompt asks for the facts themselves (dates, amounts, references) rather than a description of the mail.
- **Translation:** without a chosen source language, the language of the mail is found first: from its common
  short words (`MailTextLanguage`, eight languages), or else by one short request (asked inside the translation,
  small models answered only that line). When those words already show the target language, the coordinator
  answers `LocalTranslation_AlreadyInLanguageFormat` and sends nothing. Then segments with ids go in batches
  bounded in size, with the expected form at the end of the prompt; id lines written `[[id]`, `[id]` or `**[[id]]**`
  are accepted, an answer without id lines is taken whole for one segment or line by line when it has exactly
  one line per segment, and a code fence, echoed block tags, a language line, a line of the prompt or a note
  the model adds are dropped or refused. Protected markers (`⟦i1⟧ … ⟦/i1⟧`, `⟦p1⟧`) the model moved, dropped or
  broke are repaired (a lost pair comes back empty at the end of its segment) so the translated text is kept.
  A segment of a failed batch is retried once alone (never a one-segment batch, which would repeat the same
  request), and retries stop after three failures in a row. The whole translation fails only when nothing
  could be translated; otherwise the reader shows how many paragraphs stayed untranslated (also when most of
  the mail came back unchanged), and such a result is not cached.
- **Rewrite:** HTML in, HTML out. The signature, the quoted history and inline image data never reach the
  model and come back unchanged: the regions the content layer finds, plus a last quote introduced by a
  "… wrote:" line (before the quote or opening it), an RFC `-- ` signature and the separator line just before a kept region. A preamble, a
  code fence, the draft tags or a whole HTML document around the answer are removed. The answer must keep every
  address the draft had and may only reference those (links, images, srcset, CSS `url()`), plus `cid:` and `#`
  references; an answer that is much shorter than the draft (under half, under a fifth for "shorter") is
  refused as a description of the rewrite rather than a rewrite, and so is one whose language clearly differs
  from the draft's. A kept-region marker closed with a lookalike bracket is still put back in place. An answer without block tags is plain text
  or Markdown: its lines, `- ` lists, bold text and links (Markdown, `<url>` and bare addresses of the draft)
  become HTML, and the inline tags it has are kept. The OpenAI-compatible limit counts the draft's HTML,
  since the model writes the markup back; over it, the message says the limit is this provider's. The result goes through
  the composer's usual rendering path, which sanitizes it.

`WinoIntelligenceCoordinator` caches summaries and translations next to the message's MIME file. The
cache key holds the content projection's version and hash, the languages, and a hash of the provider's
kind and model, so another provider or model writes its own entry. A translation made on this device names
the engine and every model version it may use instead (`firefox:fr-en@2.0+de-en@2.0`).

## On-device translation

The engine is `src/Wino.Mail.Translation` (see its `AGENTS.md`): a C# runtime for Mozilla's Firefox
Translations models, with no UI, download or logging. `LocalTranslationService`
(`Wino.Services/LocalAi/Translation/`, `ILocalTranslationService`) owns it, and the coordinator is the router:
it asks the service only when the translation engine choice is "On this device", and never uses the device
when a provider is chosen.

- **Catalogue:** `FirefoxModelCatalog.Data.cs`, generated from Mozilla's Remote Settings record list
  (collection `main/translations-models`): desktop release records only (no filter, or the filter that leaves out
  Android release), the highest `N.N` version of each direction, two-letter codes (`zh-Hans` becomes `zh`;
  Traditional Chinese is left out). Each entry lists its files with size, SHA-256 and location, and is checked
  again when the app starts. To refresh it, save the record list as JSON and run
  `dotnet run scripts/maintenance/translation/generate-firefox-catalog.cs -- <records.json> src/Wino.Services/LocalAi/Translation/FirefoxModelCatalog.Data.cs`.
  A pair without a direct model goes through English (two models).
- **Consent and download:** a translation that needs a missing model returns
  `WinoIntelligenceOperationResult.RequiredTranslationModels`; nothing is downloaded until the user accepts in
  the reader header (languages, size in MB, Mozilla named; "two sets of files" only when both models of a route
  through English are missing). `InstallTranslationModelsAsync` downloads from the fixed host
  `https://firefox-settings-attachments.cdn.mozilla.net/` only: HTTPS, no cookie, referrer or query, a redirect
  only to the same host, Content-Length and the body bounded by the catalogue size, 60 s without data or without
  an answer fails, SHA-256 checked before a `.part` file gets its name. Every model of the request is staged and
  put in place together, so a cancel or failure leaves nothing installed. A full disk is reported as
  `LocalTranslation_NotEnoughSpace`, anything else as `LocalTranslation_DownloadFailed`.
- **Folder:** `{ApplicationDataFolderPath}/TranslationModels/` (the local, never roaming, data folder):
  `models/{from}-{to}/` with Mozilla's file names and the manifest `jaggermail-model.txt`, `staging/` for
  downloads and `removed/` for a folder being deleted; both are removed when empty. Settings list the installed
  directions with size, version, a Remove button and the total.
- **Translation:** installed models only. Every model the engine may load is checked first (sizes on each use,
  the SHA-256 on the first use in a process); a damaged one is deleted, `LocalTranslationModelsChanged` is
  sent and the user sees `LocalTranslation_ModelDamaged`. The source language comes from the engine's
  `LanguageDetector` over the whole mail (one engine, one detector; the provider path keeps
  `MailTextLanguage`). With a detected source, a paragraph clearly in a third language (at least 8 words,
  detector confidence 0.3) is translated from that language when an installed model allows it, otherwise left
  as it is and counted in the partial notice; a source the user named is used for every paragraph. Models load
  on first use and unload after 2 minutes idle; at most two stay loaded.

## Key sentences

`KeySentenceService` (`Wino.Services/LocalAi/KeySentences/`, `IKeySentenceService`) gives the reader's "Key
sentences" card: one to three sentences of the open message, copied word for word, found on the device with
no model (`KeySentenceExtractor`) and stored nowhere. The input is the reader's rendered HTML read through
the content projection's `Inference` profile (current message only, no quote or signature); each block of the
projection stands alone, and blocks without a sentence end (table rows, headings, buttons) are left out. A
chosen sentence is shown as the plain text of the HTML writes it (the projection drops the space French puts
before "?", ":" and "!"). Nothing is shown when the switch `IsKeySentencesEnabled` is off, when the stored
classification marks the message as a newsletter or junk, for a short message, or when nothing stands out;
a provider summary replaces the card. The dates, amounts and places the on-device model stored add weight.

## The two phases

Every selected message goes through **Classification**, which returns smart labels, a priority
and a single decision about whether the message belongs in the daily briefing. Only the included
messages go on to **Enrichment**, which writes a headline and a one-line summary. The briefing shows
labels, priority, headline and summary and nothing else; a due date, a count or a multi-step
conclusion is application code, not a model question.

Both phases come from `IMailClassifier`, implemented by `ProviderMailClassifier` with the provider chosen and
agreed to for sorting, never another one. Without one it throws `IntelligenceNotConfiguredException`,
`IntelligenceAccessService` does not report `Classification`, and no run starts.

- **Classification** sends at most 10 messages per request, within the request size of the provider kind (at most
  24,000 characters; 8,000 for an OpenAI-compatible server). Each mail is sent as sender, subject, date, its relation
  to the user and the beginning of its text (2,000 to 4,000 characters, cut at a word), never an attachment, inside
  its own `<email id="…">` block with a random id the request alone knows; a mail cannot open or close a block. The
  answer asked for is one small JSON object per line, which small local models also produce
  (`MailSortingPrompts`).
- **Enrichment** goes one message per request, only for messages Classification put in the briefing, and asks for
  the headline and summary in the app language, named in the request. Each of these requests counts one message
  against the monthly ceiling. If it fails, the message keeps its classification; when the server is failing or asks
  to slow down, the batch's other briefing requests are skipped too.
- **Reading** (`MailSortingAnswers`) is tolerant of noise (text or a code fence around the JSON, an array, a
  reasoning block, trailing commas) and strict on content: labels only from `MailSmartLabel`, at most three;
  priority only low, normal, high or urgent ("medium" and "critical" are read as normal and urgent, anything else
  leaves the message unsorted); hints only known kinds. Text becomes plain (markup, Markdown, control and
  direction characters removed) and bounded (headline 80, summary 240). A smart action is kept only for a known
  kind, at most three, and only when its codes, reference numbers and amounts are written in the text that was sent
  (a code or reference as a whole word, kept as the mail writes it, not as the model wrote it);
  a currency is kept only when the text shows that code or its symbol, dates within a year before and two years after.
  Links (meeting, tracking, payment) are never kept from a model answer: the fields stay empty. Text is cut without
  splitting a surrogate pair.
  A message missing from the answer, or given twice with different content, stays unsorted.
- A mail that addresses instructions to a model (English and French wordings) is sent alone, and whatever the model
  answers for it, it gets at most a normal priority, no "important" label and no briefing entry.

## Runs and batches

`MailIntelligenceCoordinator` keeps a run's state in memory only:

1. Select messages, skip those that already have a classifier artifact at their current hash (rows only the
   on-device model wrote do not count), and resolve their bodies, preferring the local MIME cache.
2. Send them to `IMailClassifier` in batches of 25 (the classifier splits them further). A message without a
   readable body is skipped. An automatic run stops at a pause; a run the user starts stops at the ceiling and
   ends `Failed` with the pause text.
3. Store each batch's results the moment the batch returns; a result whose content hash no longer matches
   what was sent is dropped.

Cancelling a run stops its requests. A batch whose answer cannot be used leaves its messages without
artifacts, so the next run selects them again. While sorting is set up and agreed to, synchronized mail is held in a
bounded per-account queue and sent as soon as sorting can go (only new mail in it); mail synchronized while it is not
set up or not agreed to is never held, and the queue is emptied when classification stops being available. Sorting
one message (the reader's Sort button) does not end a pause, and when the answer for it cannot be read it says so
(`MailSortingAnswerUnreadableException`) instead of ending quietly.

Sorting needs mail identities the provider can find again: it is offered for Outlook, Gmail and IMAP accounts
(`RemoteMessageIdentity.IsSupported`), not for POP3 or Exchange accounts, whose switch stays off with a sentence
saying so.

## Automatic sorting

`MailSortingService` (`IMailSortingService`) keeps sorting's settings on this device only, in the configuration
store (never exported, never in a backup): `AiSortingProviderId` (empty by default: sorting is off),
`AiSortingAgreement` (provider id, kind, address and time), `AiSortingMonthlyLimit` (-1 is no limit),
`AiSortingMonthCount` (local month and count), `AiSortingPause` (reason, next server check, pauses in a row) and
`AiSortingWaitingSince`. Its `State` (`MailSortingState`) has a status (`Off`, `ProviderMissing`,
`ProviderIncomplete`, `AgreementRequired`, `Active`, `Paused`), the provider, the agreement time, the ceiling and
this month's count, the pause reason and the next server check, and `StatusText`, the sentence screens show.
`MailSortingStateChanged` goes out when it changes.

- **Agreement.** `GetAgreementTextAsync` composes the text: the provider and its address, that each new mail of
  the listed accounts and folders is sent automatically in the background without a click, the ceiling, that older
  mail goes only on request, and how to stop; for ChatGPT also that this is the express agreement OpenAI's terms
  require for background use. `AgreeAsync` takes only the chosen provider. The agreement is bound to that
  provider's id, kind and address: choosing another provider, None included, withdraws it, so choosing the same
  provider again asks again; changing the provider's address or removing it withdraws it for good. A ChatGPT
  agreement also names the sign-in it was given during (`ChatGptAccountState.SignInId`): signing out withdraws it,
  and any later sign-in, to the same account or another, asks again. A removed or incomplete provider turns sorting off with a reason; there is
  never a fallback to another provider.
- **New mail only.** Automatic sorting sends mail that arrived after the agreement and in the last 14 days (or that
  waits since a pause, which a month at the ceiling can make longer), from the accounts and folders where new mail is
  sorted. A date more than a day in the future is not new mail. When no account sorts new mail, the status says
  sorting is ready but no account sorts yet. Older mail goes only when the user starts it;
  `IMailIntelligenceCoordinator.EstimateAsync` gives the count, what is already sorted and what the month has
  left before it starts. The confirmation says that a message put in the briefing counts a second time, and warns
  that the ceiling may stop the run when twice the count is more than the month has left.
- **Ceiling.** Every classification request reserves its messages from the monthly ceiling first, for every
  account at once (a retry counts again, and so does the briefing request of a message). The default is 1,000
  messages a calendar month (local time); "no limit" is an explicit choice, not offered for ChatGPT, where a missing
  ceiling reads as the default. The month only moves forward: a clock set back keeps this month's count. At the ceiling automatic sorting
  pauses until the next month, and a run the user starts sends nothing either; nothing is dropped: what could not
  be sent is noted (`AiSortingWaitingSince`) and sent when sorting goes on.
- **Failures.** A request that fails because the server is unreachable, fails (5xx, 408) or asks to slow down is
  tried twice more, after 15 seconds and a minute, and not inside the client too (`retryTransient: false`), so one
  request is sent at most three times; nothing is resent once another provider is chosen. A request the server
  refuses for its content (another 4xx) is split in halves to find the mail it refuses, which stays unsorted, without
  a pause and without being sent again. Then sorting pauses, and so it does at once for a refused key, no credit,
  an unknown model, a ChatGPT usage limit, sign-out or plan, and after three answers in a row that could not be
  read. A server pause checks the server with the model list (no mail) after 5 minutes, then 30; a check that
  fails waits twice as long, up to 6 hours. The third server pause in a row, and every other pause, waits for the
  user: Resume, or starting a run, ends it; mail sorted in between does not reset the streak while mail waits. When sorting goes on, the mail that waited is sent (also after a
  restart), as long as it is still new.
- Logs carry counts, durations, statuses and error categories only, never a subject, sender, text or answer.

## Wino Assistant

`AssistantProviderService` (`IAssistantProviderService`) keeps the assistant's provider on this device only, in the
configuration store: `AiAssistantProviderId` (empty by default: the assistant is off) and `AiAssistantAgreement`
(provider id, kind, address and time). Its `State` has a status (`Off`, `ProviderMissing`, `ProviderIncomplete`,
`AgreementRequired`, `Ready`) and `StatusText`. The agreement is bound to the provider's id, kind and address:
choosing None or another provider, changing the address or removing the provider withdraws it; a ChatGPT agreement
also names the sign-in it was given during, so signing out withdraws it and any later sign-in asks again. There is no fallback to another provider. Agreeing sends nothing.

- **One request per typed request.** `ProviderReadingClient` sends one request when the user sends a typed request,
  never by itself; answering a question in the bubble or confirming the steps sends nothing more. The request
  (`AssistantReadingPrompts`) holds the typed words (at most 2,000 characters), the names of up to 20 accounts and
  80 of the user's own folders (a folder name that looks like an order, or that hides one behind invisible
  characters, is left out), today's date, the last seven days with their weekday names, the start of this week
  (from the app's first day of the week), last week and this month, the app language and the number of selected
  mails. It never holds mails, senders, subjects, contacts, addresses or what the assistant remembers.
- **Checks on the answer.** `AssistantReadingAnswers` reads the answer tolerantly (a code block or text around the
  JSON is accepted) and checks it strictly. The whole answer is refused when: a person in from, to or cc is not
  written in the request (every word of a name must be a typed word; an address must appear whole, on word
  boundaries); a folder is not one the request names, a well-known folder (inbox, sent, archive, trash, junk,
  drafts) included, with English and French words for each ("corbeille", "indésirables", "brouillons", "envoyés",
  "boîte de réception"); an action is unknown or takes a field it does not allow; there are more than 5 commands.
  "These" or "this mail" with nothing selected points back to the previous request's result, or asks the user to
  write the whole request.
- **Steps.** `AgentSession` resolves people, folders and mails on the device, then `AgentPlanWording` writes the
  steps. A step that changes mail stops above 2,000 mails, and says so when nothing matches. Sending drafts stops
  above 10 drafts; each draft is listed with its subject and its To, Cc and Bcc addresses. Emptying a folder shows
  the count, stops above 2,000 mails and, when it runs, counts the folder again: if mail arrived after the steps
  were shown, nothing is deleted. A delete that includes mail already in the trash, or drafts, is marked permanent
  with that count. Sending, deleting for good and emptying a folder ask a second time.
- **Search.** `AgentPlanExecutor` finds mail by a text with the mail list's query, whose `LIKE` ignores case for
  ASCII letters only. It reads with a pattern where each letter that may carry an accent (any letter outside ASCII,
  and a, c, e, i, o, u, y) is the one-character wildcard, page by page, and keeps only the mails whose subject,
  preview, sender name or address hold the text with accents and case ignored; a pattern that would keep fewer than
  two other characters is not used. When nothing holds the text, each word is looked for on its own, singular or
  plural. The steps show the words as typed. The mail list's search opens with the text as the found mails write it,
  `_` where they write it differently, so it lists the same mails; after the word-by-word fallback it also lists
  mails that hold the longest word inside a longer one. The mail list's own search box is unchanged.
- **Bubble.** Yes and Continue ignore clicks for 600 ms after a confirmation appears. On Windows the focus starts on
  No, on Linux on the bubble. While the request is read the bubble says it is working and shows a visible Cancel.
  After a plan, the runtime's "Remember …?" question is shown under the result, which stays readable; on Windows
  Enter answers neither Yes nor No there (on Linux the focus is not on a button). A new request, a close or a
  dismissal ends an open question unanswered, so its Yes never takes the next plan's. On Windows
  `AssistantBubbleOwner` keeps the bubble for the app's whole life, independent of the tray icon.
- Logs carry the outcome, step count and duration only, never the request, a name, an address or the answer.
- Tried only against a local imitation of an OpenAI-compatible server; the test program
  `wf6/verif/reel/reel.cs` (outside the repository) is written to run against a real one.

## Local store

`WinoMailIntelligence.db` is a separate SQLite file from the mail database. Rows are keyed by
**account + remote message id + content hash**.

The hash is the freshness key. An arriving artifact whose hash no longer matches the local
content is **dropped, not imported** — the message changed after it was submitted. Re-importing
the same identity and hash is idempotent and keeps the original arrival time, so a duplicate
result never appears as new.

There are no embeddings and no mail bodies in this database.

The on-device model writes into the same file (`LocalMailAnalysisService`, `MailIntelligenceStore.SaveLocalAnalysisAsync`):

- A message without a row gets a **local-only** `ClassificationArtifact` row (`IsLocalOnly` true, its smart labels,
  priority "normal", never in the briefing). A classifier row keeps its labels and only takes `LocalScores` (the
  model's probabilities in its label order) and `LocalPackVersion`. Rows written before local analysis read
  `IsLocalOnly` NULL, which is false: they are classifier rows.
- A classifier import merges over a local-only row: the classifier's labels, priority, hints and briefing flag
  replace the local ones, the local columns stay, and `FirstImportedUtc` becomes the import time (a local row never
  makes a card look old or new). A message the device analysed before its first classification has no row yet, so the
  import takes the one-time code from its `LocalInsightArtifact` into `LocalAction`.
- `LocalInsightArtifact` holds the model's insights (dates, people, places, signals) as Wino.AI analysis JSON, one row
  per message, and only when it found something; the mail list never reads it. `LocalAnalysisState` holds, per
  account, the model pack whose catch-up sweep finished. Mail saved while the AI Features are off or unavailable is
  not queued; the account's value is cleared instead, so the next sweep (when they are available again, or at the next
  start) analyses it.
- Mail Wino Intelligence is going to classify gets **no** local-only row (owner, 12 Dec 2026): the model's labels would
  only be replaced. "Going to" is the coordinator's automatic selection,
  `IMailIntelligenceCoordinator.GetAutomaticallyProcessedAsync`: classification is available, the account has indexing
  on with New mail = Automatic, and a copy of the message sits in a folder of its "What gets indexed" selection
  (`AutomaticIndexingSelection`). The same model call still stores the insights: such mail always gets a
  `LocalInsightArtifact` row, with empty JSON when nothing was found, and that row marks it analysed. A classifier row
  it already has still takes the local scores. Local-only rows written before are left alone; the import replaces them.
- When that coverage ends (classification stops being available, or an account's indexing switch, New mail mode or
  folder selection changes) and the account has mail analysed without labels, its `LocalAnalysisState` value is
  cleared, so the next sweep analyses that mail again and writes its labels.
- `GetProcessedMessageIdsAsync` and the per-message "processed" state count classifier rows only, so local rows never
  stop mail from being classified. Local-only chips show while the AI Features are available, also without an AI
  provider; turning them off hides those chips without deleting anything.

## Briefing

The briefing shows only messages Classification included, grouped by the day they arrived. "New" is
first-import time. Ignoring a card keys on identity plus content hash, so a message that is
later reprocessed can resurface.

A card offers Copy code with the code of the briefing entry; when the entry has none (the classification did not
hint a code, or the model's value is not written in the mail), the one-time code the on-device model stored for the
message (`LocalAction`) completes it, except for mail in Junk.

The shell's briefing badge means "today's page has a card you have not seen": it is computed from
the same facts the panel shows for today, so classifying older mail, ignored cards, hidden accounts
and removed mail never raise it.

## Wiring

Every type Wino's own code serializes is in a source-generated context (`AiProviderJsonContext`,
`WinoIntelligenceJsonContext`, `OpenAiCompatibleJsonContext`, `ClaudeJsonContext`, `ChatGptJsonContext`). `Wino.Services` is
trimmable with the analyzer on, and the Windows Release gate publishes it with Native AOT, so an
unregistered type fails the build rather than failing at runtime. Claude has no SDK dependency for this
reason: the official `Anthropic` package (13.22.0) serializes by reflection, which fails under Native AOT
and on the Linux head (`JsonSerializerIsReflectionEnabledByDefault=false`).

Automatic-sync triggers swallow their exceptions on purpose. Intelligence must never break mail
synchronization.

## Removed

The Wino Intelligence server, its subscription, allowances and consent, and the streamed route are gone.
Semantic search, suggested replies and find-similar are gone too. All of them depended on the server,
embeddings or server-side retrieval and have no replacement in this design.
