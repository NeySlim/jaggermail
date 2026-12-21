# Local script environment

This reference lists environment variables for release packaging and translation maintenance.
Configure only the variables required for the task and platform. Translation dry runs do not require credentials.

| Platform | Sections | Where to set variables |
| --- | --- | --- |
| macOS | macOS notarization and App Store Connect | The shell profile, such as `~/.zprofile`, with `export KEY=value` |
| Linux | Release output | The shell profile (`~/.profile`) |
| Both | Translations | Either of the above, on the host that runs the script |

Restart the terminal and its parent application after changes. Existing processes keep their previous environment.
Secret values belong in the environment, never in this document or a script.

## Release output

| Optional key | Default | Purpose |
| --- | --- | --- |
| `WINO_RELEASES_ROOT` | `~/Wino Releases` | Where the release scripts write packages. Their `--output-root` parameter overrides it for one run. |

## macOS notarization and App Store Connect

`build-macos-release.sh` runs on a Mac and submits the DMG with `xcrun notarytool`.
Set these variables in the shell profile, such as `~/.zprofile`, with `export KEY=value`. Open a new Terminal window after changes.

| Key | Value | Purpose and source |
| --- | --- | --- |
| `WINO_NOTARY_KEY_PATH` | Full path to `AuthKey_<key id>.p8` | App Store Connect API key file. Users and Access → Integrations → App Store Connect API. The file downloads once; keep it outside the repository. |
| `WINO_NOTARY_KEY_ID` | Ten-character key ID | The same page → Key ID. Not a secret. |
| `WINO_NOTARY_ISSUER_ID` | Issuer GUID | The same page → Issuer ID. Not a secret. |
| `WINO_SPARKLE_KEY_FILE` | Full path to the exported Sparkle private key | Optional. `generate_keys --account com.winomail.macos -x <file>`, run once in Terminal; keep the file outside the repository with mode 600. Without it the DMG script reads the key from the keychain, which Sparkle's tools refuse over SSH. |

The key needs the **Developer** role or higher. The script passes the key to `notarytool` and never prints or copies it.
`build-macos-appstore.sh` uses the same variables to validate and upload the Mac App Store package with `xcrun altool`,
and `submit-macos-appstore.sh` uses them to sign App Store Connect API requests that submit the uploaded build for review.
That needs the **App Manager** role or higher.
`WINO_RELEASES_ROOT` also applies on the Mac. Its default there is `~/Wino Releases`.

## Publication to download.winomail.app (macOS DMG)

`publish-macos-release.sh` on the Mac uploads to the `wino-downloads` Cloudflare R2 bucket that serves
`https://download.winomail.app`. It uses R2's S3-compatible API, because packages exceed the 300 MB
single-request limit of the Cloudflare API. Set the three variables in the
shell profile with `export KEY=value`.

| Key | Value | Purpose and source |
| --- | --- | --- |
| `WINO_R2_ACCOUNT_ID` | Cloudflare account ID | Cloudflare dashboard → R2 Object Storage → Overview → Account details. Not a secret. |
| `WINO_R2_ACCESS_KEY_ID` | R2 API token access key ID | R2 Object Storage → Manage API tokens → Create API token. Permission **Object Read & Write**, applied to the `wino-downloads` bucket only. |
| `WINO_R2_SECRET_ACCESS_KEY` | R2 API token secret access key | Shown once when the token is created. Store it only in this environment variable. |

## Translations

`translate_resources.py` synchronizes locale keys and translates missing values.
`validate_resources.py` identifies values that still match English and can translate those values again.
Both scripts use the same API key. Dry runs need no key and make no API calls.

| Key | Value or default | Purpose and source |
| --- | --- | --- |
| `WINO_OPENAI_API_KEY` | OpenAI project API key | Required for translation requests. Create a key through [OpenAI API keys](https://platform.openai.com/api-keys). |
| `WINO_TRANSLATION_MODEL` | `gpt-5.6-luna` | Optional model for `translate_resources.py`. Select a model available to the configured OpenAI project. |
| `WINO_TRANSLATION_VALIDATION_MODEL` | `gpt-5-nano` | Optional repair model for `validate_resources.py`. Select a model available to the configured OpenAI project. |

`--model` overrides the corresponding environment variable for one run.
Both scripts read credentials only from `WINO_OPENAI_API_KEY`.

The release scripts on both platforms can run `translate_resources.py --apply` before building; that run requires `WINO_OPENAI_API_KEY`.
Run these commands from the repository root with Python 3.10 or later (`python3` on macOS):

```powershell
python .\scripts\localization\translate_resources.py --dry-run
python .\scripts\localization\validate_resources.py --dry-run
```

Use `--apply` instead of `--dry-run` to write changes. Translation requests use the configured OpenAI project.
Use `--locales`, such as `--locales de_DE pl_PL`, to limit the affected languages.
The shared rules in `.config/translation_allowlist.json` exclude legitimate English terms from the validation report.

See the [release index](releases.md) for the Windows and macOS build prerequisites, package outputs, and publication steps.
