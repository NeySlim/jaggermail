# Wino Agent Runtime

The assistant's runtime. It reads a spoken or typed request through `IReadingClient` (`Ports/Ports.cs`), resolves it
against the device's accounts, folders and contacts (`Resolve/`, `Clarify/`), turns it into a plan (`Plan/`, `Policy/`)
and keeps its memory on the device (`Brain/`).

`IReadingClient` is the assistant provider seam. The app registers `ProviderReadingClient`
(`src/Wino.Services/Intelligence`): one request to the AI provider chosen for the assistant (`AssistantProviderService`),
answered with a small JSON of commands that `AssistantReadingAnswers` turns into an `AssistantReading` or refuses whole.
`SupportedActions` bounds what a plan may contain. A later on-device transcriber hands its text in the same way
(`AgentRequest` with `AgentInputKind.Spoken`). Every plan that changes, sends or deletes waits for `ConfirmAsync`;
`IAgentMailMatcher` freezes the mails a changing step acts on when the plan is made, and `IAgentPlanWording` writes
the line the user confirms.
